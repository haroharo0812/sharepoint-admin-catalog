using System.Collections.Concurrent;
using System.Diagnostics;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;

namespace SpoCatalog.Core.Sync;

/// <summary>取得する範囲。</summary>
public sealed class FetchOptions
{
    public bool Features { get; set; } = true;
    public bool Cmdlets { get; set; } = true;

    /// <summary>ja-jp の目次と記事も取って日本語の欄を埋める (取得ページ数がほぼ倍になる)。</summary>
    public bool Japanese { get; set; } = true;

    /// <summary>
    /// 日本語版は「英語版の本文が前回と変わった記事」と「新しい記事」だけ取る。取得ページ数がおよそ 4 割減る。
    /// 英語版が変わらないまま日本語訳だけが直った場合は拾えないので、ときどき外して全部取り直す。
    /// </summary>
    public bool JapaneseOnlyChanged { get; set; } = true;

    /// <summary>同時に取りに行く数。Learn に負荷をかけすぎないよう 1〜12 に収める。</summary>
    public int Parallel { get; set; } = 4;

    /// <summary>試験用: 取るページ数の上限 (0 は無制限)。</summary>
    public int MaxPages { get; set; }

    public string Describe() =>
        string.Join("・", new[]
        {
            Features ? "機能" : null,
            Cmdlets ? "コマンドレット" : null,
            Japanese ? (JapaneseOnlyChanged ? "日本語版は変わった記事だけ" : "日本語版もすべて取得") : "英語版のみ",
            $"同時 {Parallel}",
        }.Where(s => s is not null));
}

public sealed record FetchProgress(string Stage, int Done, int Total, string? Last = null);

public sealed record FetchLogEntry(string Url, int Status, string? Error, int ElapsedMs);

public sealed class FetchResult
{
    public Snapshot Snapshot { get; init; } = new();
    public List<FetchLogEntry> Log { get; } = [];
    public List<string> SourceErrors { get; } = [];
    public int Tried => Log.Count;
    public int Succeeded => Log.Count(l => l.Error is null);
    public int Failed => Log.Count(l => l.Error is not null);

    /// <summary>目次にあったが learn.microsoft.com 以外を指していたため取らなかった項目の数。</summary>
    public int SkippedExternal { get; set; }
}

/// <summary>
/// 取得元 (目次・モジュール一覧) をたどって MS Learn から定義一式を取る。
/// DB には触らない。取得結果は差分の計算と反映 (<see cref="SyncService"/>) に回す。
/// </summary>
public sealed class LearnFetcher(ILearnClient client)
{
    public async Task<FetchResult> FetchAsync(
        IReadOnlyList<SourceDef> sources,
        FetchOptions options,
        IProgress<FetchProgress>? progress,
        CancellationToken cancel,
        Snapshot? current = null)
    {
        // 日本語のタイトルが空のもの (前回日本語版が取れなかったものなど) は取り直す
        var known = (current?.Features ?? []).Where(f => !f.TocOnly && f.TitleJa.Length > 0)
            .ToDictionary(f => f.Key, f => f.BodyHash, StringComparer.OrdinalIgnoreCase);
        var result = new FetchResult { Snapshot = { TakenAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), IncludesJapanese = options.Japanese } };
        var log = new ConcurrentQueue<FetchLogEntry>();
        var parallel = Math.Clamp(options.Parallel, 1, 12);

        // 1) 目次
        var tocEntries = new List<(SourceDef Source, TocEntry En, TocEntry? Ja)>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enabled = sources.Where(s => s.Enabled).OrderBy(s => s.SortOrder).ToList();
        if (options.Features)
        {
            var tocs = enabled.Where(s => s.Kind == SourceKind.Toc).ToList();
            var n = 0;
            foreach (var source in tocs)
            {
                progress?.Report(new FetchProgress("目次を取得", n++, tocs.Count, source.Name));
                var en = await GetAsync(source.Url, log, cancel);
                if (!en.Ok)
                {
                    result.SourceErrors.Add($"{source.Name}: 目次を取れませんでした ({en.Error})");
                    continue;
                }

                IReadOnlyList<TocEntry> enList;
                try
                {
                    enList = TocParser.Parse(en.Html!, source.Url, out var skipped);
                    result.SkippedExternal += skipped;
                }
                catch (Exception ex)
                {
                    result.SourceErrors.Add($"{source.Name}: 目次を読めませんでした ({ex.Message})");
                    continue;
                }

                Dictionary<string, TocEntry>? jaMap = null;
                if (options.Japanese)
                {
                    var jaUrl = TocParser.ToLocale(source.Url, "ja-jp");
                    var ja = await GetAsync(jaUrl, log, cancel);
                    if (ja.Ok)
                    {
                        try
                        {
                            jaMap = TocParser.Parse(ja.Html!, jaUrl).GroupBy(e => e.Url).ToDictionary(g => g.Key, g => g.First());
                        }
                        catch (Exception ex)
                        {
                            result.SourceErrors.Add($"{source.Name}: 日本語の目次を読めませんでした ({ex.Message})");
                        }
                    }
                }

                foreach (var e in enList)
                {
                    if (keys.Add(e.Url)) tocEntries.Add((source, e, jaMap?.GetValueOrDefault(e.Url)));
                }

                result.Snapshot.CompleteSources.Add(source.Name);
            }
        }

        if (options.MaxPages > 0 && tocEntries.Count > options.MaxPages) tocEntries = tocEntries.Take(options.MaxPages).ToList();

        // 2) 記事
        var features = new ConcurrentDictionary<string, FeatureDef>(StringComparer.OrdinalIgnoreCase);
        var failed = new ConcurrentBag<string>();
        var jaFailed = new ConcurrentBag<string>();
        var jaSkipped = new ConcurrentBag<string>();
        var done = 0;
        await Parallel.ForEachAsync(
            tocEntries.Select((t, i) => (t, i)),
            new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = cancel },
            async (item, ct) =>
            {
                var (t, order) = item;
                var f = new FeatureDef
                {
                    Key = t.En.Url,
                    SourceName = t.Source.Name,
                    SortOrder = t.Source.SortOrder * 10000 + order,
                    CategoryEn = t.En.Path,
                    CategoryJa = t.Ja?.Path ?? "",
                    TitleEn = t.En.Title,
                    TitleJa = t.Ja?.Title ?? "",
                };

                var en = await GetAsync(t.En.Url, log, ct);
                if (en.Ok)
                {
                    var page = LearnHtml.Parse(en.Html);
                    f.TitleEn = page.Title ?? f.TitleEn;
                    f.DescriptionEn = page.Description;
                    f.MsDate = page.MsDate;
                    f.UpdatedAt = page.UpdatedAt;
                    f.GitCommit = page.GitCommit;
                    f.Topic = page.Topic;
                    f.Service = page.Service;
                    f.Subservice = page.Subservice;
                    f.SectionsEn = page.Sections.ToList();
                    f.BodyEn = page.Body;
                    f.BodyHash = FeatureAnalyzer.Hash(page.Body);
                    f.Cmdlets = FeatureAnalyzer.Cmdlets(page.Body);
                    f.Tags = FeatureAnalyzer.Tags(f.TitleEn, f.DescriptionEn, page.Body);
                    if (en.FinalUrl is { } final && !TocParser.Canonical(final).Equals(f.Key, StringComparison.OrdinalIgnoreCase))
                        f.FinalUrl = TocParser.Canonical(final);
                }
                else
                {
                    f.TocOnly = true;
                    failed.Add(f.Key);
                }

                if (options.Japanese && en.Ok && options.JapaneseOnlyChanged
                    && known.TryGetValue(f.Key, out var knownHash) && knownHash == f.BodyHash)
                {
                    jaSkipped.Add(f.Key);
                }
                else if (options.Japanese && en.Ok)
                {
                    var ja = await GetAsync(f.UrlJa, log, ct);
                    if (ja.Ok)
                    {
                        var page = LearnHtml.Parse(ja.Html);
                        f.TitleJa = page.Title ?? f.TitleJa;
                        f.DescriptionJa = page.Description;
                        f.SectionsJa = page.Sections.ToList();
                        f.BodyJa = page.Body;
                    }
                    else
                    {
                        jaFailed.Add(f.Key);
                    }
                }

                features[f.Key] = f;
                var d = Interlocked.Increment(ref done);
                progress?.Report(new FetchProgress("機能の記事を取得", d, tocEntries.Count, f.TitleEn));
            });

        result.Snapshot.Features = features.Values.OrderBy(f => f.SortOrder).ToList();

        // 日本語の目次で見つからなかった項目は、同じ英語の分類を持つ項目の日本語の分類を借りる
        var jaCategory = result.Snapshot.Features.Where(f => f.CategoryJa.Length > 0)
            .GroupBy(f => f.CategoryEn).ToDictionary(g => g.Key, g => g.First().CategoryJa);
        foreach (var f in result.Snapshot.Features.Where(f => f.CategoryJa.Length == 0 && options.Japanese))
        {
            if (jaCategory.TryGetValue(f.CategoryEn, out var ja)) f.CategoryJa = ja;
        }
        result.Snapshot.FailedKeys.AddRange(failed);
        result.Snapshot.JaFailedKeys.AddRange(jaFailed);
        result.Snapshot.JaSkippedKeys.AddRange(jaSkipped);

        // 3) コマンドレット
        if (options.Cmdlets && enabled.FirstOrDefault(s => s.Kind == SourceKind.Module) is { } module)
        {
            progress?.Report(new FetchProgress("コマンドレットの一覧を取得", 0, 1, module.Url));
            var page = await GetAsync(module.Url, log, cancel);
            var rows = page.Ok ? CmdletParser.ParseModule(page.Html!, module.Url) : [];
            if (!page.Ok)
            {
                result.SourceErrors.Add($"{module.Name}: 一覧を取れませんでした ({page.Error})");
            }
            else if (rows.Count == 0)
            {
                result.SourceErrors.Add($"{module.Name}: 一覧の表を読めませんでした (ページの形が変わった可能性があります)");
            }
            else
            {
                if (options.MaxPages > 0 && rows.Count > options.MaxPages) rows = rows.Take(options.MaxPages).ToList();
                var cmdlets = new ConcurrentDictionary<string, CmdletDef>(StringComparer.OrdinalIgnoreCase);
                var cmdFailed = new ConcurrentBag<string>();
                done = 0;
                await Parallel.ForEachAsync(rows,
                    new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = cancel },
                    async (row, ct) =>
                    {
                        var r = await GetAsync(row.Url, log, ct);
                        CmdletDef def;
                        if (r.Ok)
                        {
                            def = CmdletParser.ParsePage(r.Html!, row);
                        }
                        else
                        {
                            def = new CmdletDef { Name = row.Name, Url = row.Url, Synopsis = row.Synopsis, TocOnly = true };
                            cmdFailed.Add(row.Name);
                        }

                        cmdlets[def.Name] = def;
                        var d = Interlocked.Increment(ref done);
                        progress?.Report(new FetchProgress("コマンドレットのページを取得", d, rows.Count, row.Name));
                    });

                result.Snapshot.Cmdlets = cmdlets.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
                result.Snapshot.FailedKeys.AddRange(cmdFailed);
                result.Snapshot.CompleteSources.Add(SourceDef.ModuleSourceName);
            }
        }

        result.Log.AddRange(log);
        return result;
    }

    private async Task<LearnResponse> GetAsync(string url, ConcurrentQueue<FetchLogEntry> log, CancellationToken cancel)
    {
        var sw = Stopwatch.StartNew();
        var r = await client.GetAsync(url, cancel).ConfigureAwait(false);
        log.Enqueue(new FetchLogEntry(url, r.Status, r.Ok ? null : r.Error ?? "取得できませんでした", (int)sw.ElapsedMilliseconds));
        return r;
    }
}
