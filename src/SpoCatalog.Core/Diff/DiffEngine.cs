using SpoCatalog.Core.Model;

namespace SpoCatalog.Core.Diff;

public enum ChangeType
{
    /// <summary>Learn に新しく載った。</summary>
    Added,

    /// <summary>中身が変わった。</summary>
    Changed,

    /// <summary>目次 (一覧) から消えた。</summary>
    Removed,

    /// <summary>消えたとしていたものが再び載った。</summary>
    Restored,

    /// <summary>更新日時など付随情報だけが変わった。一覧には出さず、反映のときに黙って書き換える。</summary>
    MetaOnly,

    /// <summary>目次にはあるがページを取れなかった。現在値を残す (反映の対象外)。</summary>
    FetchFailed,
}

/// <summary>1 つの欄の変化。Before / After は画面に出す文字列 (リストは 1 行 1 要素)。</summary>
public sealed class FieldChange
{
    public string Field { get; set; } = "";
    public string Label { get; set; } = "";
    public string Before { get; set; } = "";
    public string After { get; set; } = "";

    /// <summary>日本語訳・分類・目印など、機能そのものの変化ではない欄。</summary>
    public bool Minor { get; set; }

    /// <summary>行の差分を色分けして見せる欄 (本文・見出しなど)。</summary>
    public bool Multiline { get; set; }
}

/// <summary>1 項目の差分。BeforeJson / AfterJson は項目全体 (FeatureDef / CmdletDef) の JSON。</summary>
public sealed class ItemDiff
{
    public ItemKind Kind { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public ChangeType Type { get; set; }
    public List<FieldChange> Fields { get; set; } = [];
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }

    /// <summary>軽微な欄の変化だけ (英語の本文やタイトルは変わっていない)。</summary>
    public bool IsMinor => Type == ChangeType.Changed && Fields.Count > 0 && Fields.All(f => f.Minor);

    /// <summary>差分の確認画面で既定で反映の対象にするか。</summary>
    public bool DefaultSelected => Type is ChangeType.Added or ChangeType.Changed or ChangeType.Removed or ChangeType.Restored;

    public bool Applicable => Type is not ChangeType.FetchFailed;

    public string FieldSummary => string.Join("・", Fields.Select(f => f.Label).Distinct());
}

/// <summary>
/// DB の現在値と Learn からの取得結果を比べる。
/// ・取得元の目次まで取れていない項目は「消えた」と判定しない (一時的な失敗で大量に消さない)
/// ・ページが取れなかった項目は現在値を残す
/// ・日本語版を取らなかった / 取れなかったときは日本語の欄を比べず、現在値を引き継ぐ
/// ・管理者が手で直した欄 (ManualFields) は比べず、手の値を残す
/// </summary>
public static class DiffEngine
{
    private sealed record FieldSpec(string Field, string Label, bool Minor, Ja Japanese, bool Multiline, Func<FeatureDef, string> Get, Action<FeatureDef, FeatureDef> Copy);

    private static readonly FieldSpec[] FeatureFields =
    [
        new("TitleEn", "タイトル (英語)", false, Ja.None, false, f => f.TitleEn, (s, d) => d.TitleEn = s.TitleEn),
        new("DescriptionEn", "説明 (英語)", false, Ja.None, false, f => f.DescriptionEn, (s, d) => d.DescriptionEn = s.DescriptionEn),
        new("MsDate", "記事の日付 (ms.date)", false, Ja.None, false, f => f.MsDate ?? "", (s, d) => d.MsDate = s.MsDate),
        new("SectionsEn", "見出し (英語)", false, Ja.None, true, f => string.Join("\n", f.SectionsEn), (s, d) => d.SectionsEn = [.. s.SectionsEn]),
        new("Cmdlets", "出てくるコマンドレット", false, Ja.None, true, f => string.Join("\n", f.Cmdlets), (s, d) => d.Cmdlets = [.. s.Cmdlets]),
        new("BodyEn", "本文 (英語)", false, Ja.None, true, f => f.BodyEn, (s, d) => { d.BodyEn = s.BodyEn; d.BodyHash = s.BodyHash; }),
        new("TitleJa", "タイトル (日本語)", true, Ja.Page, false, f => f.TitleJa, (s, d) => d.TitleJa = s.TitleJa),
        new("DescriptionJa", "説明 (日本語)", true, Ja.Page, false, f => f.DescriptionJa, (s, d) => d.DescriptionJa = s.DescriptionJa),
        new("SectionsJa", "見出し (日本語)", true, Ja.Page, true, f => string.Join("\n", f.SectionsJa), (s, d) => d.SectionsJa = [.. s.SectionsJa]),
        new("BodyJa", "本文 (日本語)", true, Ja.Page, true, f => f.BodyJa, (s, d) => d.BodyJa = s.BodyJa),
        new("CategoryEn", "分類 (英語)", true, Ja.None, false, f => f.CategoryEn, (s, d) => d.CategoryEn = s.CategoryEn),
        new("CategoryJa", "分類 (日本語)", true, Ja.Toc, false, f => f.CategoryJa, (s, d) => d.CategoryJa = s.CategoryJa),
        new("Tags", "目印", true, Ja.None, false, f => string.Join("・", f.Tags), (s, d) => d.Tags = [.. s.Tags]),
        new("Topic", "記事の種類 (ms.topic)", true, Ja.None, false, f => f.Topic ?? "", (s, d) => d.Topic = s.Topic),
        new("SourceName", "取得元", true, Ja.None, false, f => f.SourceName, (s, d) => d.SourceName = s.SourceName),
    ];

    /// <summary>日本語の欄の出どころ。記事のページ (ja-jp) か、目次 (ja-jp の toc.json) か。</summary>
    private enum Ja
    {
        None,
        Page,
        Toc,
    }

    /// <summary>目次から取れる欄。ページが取れなかったときはこれだけ比べる。</summary>
    private static readonly HashSet<string> TocFields = ["TitleEn", "TitleJa", "CategoryEn", "CategoryJa", "SourceName"];

    /// <summary>手で直せる欄 (UI の編集画面と同じ)。</summary>
    public static readonly IReadOnlyList<(string Field, string Label)> EditableFeatureFields =
    [
        ("TitleJa", "タイトル (日本語)"),
        ("DescriptionJa", "説明 (日本語)"),
        ("CategoryJa", "分類 (日本語)"),
        ("Tags", "目印"),
    ];

    public static string FeatureFieldLabel(string field) =>
        FeatureFields.FirstOrDefault(f => f.Field == field)?.Label ?? field;

    /// <param name="current">DB の現在値 (消えた扱いの項目も IsRemoved=true で含める)。</param>
    /// <param name="fetched">Learn からの取得結果。</param>
    /// <param name="featuresFetched">今回の取得で機能を取ったか (取っていなければ機能は比べない)。</param>
    /// <param name="cmdletsFetched">今回の取得でコマンドレットを取ったか。</param>
    public static List<ItemDiff> Compute(Snapshot current, Snapshot fetched, bool featuresFetched = true, bool cmdletsFetched = true)
    {
        var diffs = new List<ItemDiff>();
        var failed = new HashSet<string>(fetched.FailedKeys, StringComparer.OrdinalIgnoreCase);
        var jaFailed = new HashSet<string>(fetched.JaFailedKeys.Concat(fetched.JaSkippedKeys), StringComparer.OrdinalIgnoreCase);
        var complete = new HashSet<string>(fetched.CompleteSources, StringComparer.OrdinalIgnoreCase);

        if (featuresFetched)
        {
            var cur = current.Features.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in fetched.Features)
            {
                seen.Add(f.Key);
                var useJa = fetched.IncludesJapanese && !jaFailed.Contains(f.Key);
                cur.TryGetValue(f.Key, out var old);
                var d = CompareFeature(old, f, useJa, fetched.IncludesJapanese, failed.Contains(f.Key) || f.TocOnly);
                if (d is not null) diffs.Add(d);
            }

            foreach (var old in current.Features.Where(f => !f.IsRemoved && !seen.Contains(f.Key) && complete.Contains(f.SourceName)))
            {
                diffs.Add(new ItemDiff
                {
                    Kind = ItemKind.Feature,
                    Key = old.Key,
                    Name = old.DisplayTitle,
                    Type = ChangeType.Removed,
                    Fields = [new FieldChange { Field = "Toc", Label = "目次から消えた", Before = old.DisplayCategory, After = "" }],
                    BeforeJson = Json.Serialize(old),
                });
            }
        }

        if (cmdletsFetched)
        {
            var cur = current.Cmdlets.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in fetched.Cmdlets)
            {
                seen.Add(c.Name);
                cur.TryGetValue(c.Name, out var old);
                var d = CompareCmdlet(old, c, failed.Contains(c.Name) || c.TocOnly);
                if (d is not null) diffs.Add(d);
            }

            // 一覧まで取れたときだけ「消えた」と判定する
            foreach (var old in current.Cmdlets.Where(c => !c.IsRemoved && !seen.Contains(c.Name) && complete.Contains(SourceDef.ModuleSourceName)))
            {
                diffs.Add(new ItemDiff
                {
                    Kind = ItemKind.Cmdlet,
                    Key = old.Name,
                    Name = old.Name,
                    Type = ChangeType.Removed,
                    Fields = [new FieldChange { Field = "Module", Label = "モジュールの一覧から消えた", Before = old.Synopsis, After = "" }],
                    BeforeJson = Json.Serialize(old),
                });
            }
        }

        return diffs;
    }

    private static ItemDiff? CompareFeature(FeatureDef? old, FeatureDef fetched, bool useJa, bool useJaToc, bool pageFailed)
    {
        if (old is null)
        {
            return new ItemDiff
            {
                Kind = ItemKind.Feature,
                Key = fetched.Key,
                Name = fetched.DisplayTitle,
                Type = ChangeType.Added,
                Fields = [new FieldChange { Field = "Toc", Label = pageFailed ? "目次に追加 (ページは取得できず)" : "目次に追加", After = fetched.DisplayCategory }],
                AfterJson = Json.Serialize(fetched),
            };
        }

        if (pageFailed && !old.TocOnly)
        {
            return new ItemDiff
            {
                Kind = ItemKind.Feature,
                Key = old.Key,
                Name = old.DisplayTitle,
                Type = ChangeType.FetchFailed,
                Fields = [new FieldChange { Field = "Fetch", Label = "ページを取得できず (現在値を残す)", Before = old.Key }],
            };
        }

        // 反映後の姿: 取得結果を基に、比べない欄は現在値を引き継ぐ
        var after = fetched.Clone();
        after.AdminSummary = old.AdminSummary;
        after.ManualFields = [.. old.ManualFields];
        var manual = new HashSet<string>(old.ManualFields, StringComparer.Ordinal);
        var changes = new List<FieldChange>();
        foreach (var spec in FeatureFields)
        {
            var keepOld = manual.Contains(spec.Field)
                          || (spec.Japanese == Ja.Page && !useJa)
                          || (spec.Japanese == Ja.Toc && (!useJaToc || after.CategoryJa.Length == 0))
                          || (pageFailed && !TocFields.Contains(spec.Field));
            if (keepOld)
            {
                spec.Copy(old, after);
                continue;
            }

            var b = spec.Get(old);
            var a = spec.Get(after);
            if (spec.Field == "BodyEn" ? old.BodyHash == after.BodyHash && b == a : b == a) continue;
            changes.Add(new FieldChange { Field = spec.Field, Label = spec.Label, Before = b, After = a, Minor = spec.Minor, Multiline = spec.Multiline });
        }

        // 付随情報 (比べないが反映のときに書き換える)
        if (pageFailed)
        {
            after.UpdatedAt = old.UpdatedAt;
            after.GitCommit = old.GitCommit;
            after.FinalUrl = old.FinalUrl;
            after.Service = old.Service;
            after.Subservice = old.Subservice;
            after.TocOnly = old.TocOnly;
        }

        var meta = old.SortOrder != after.SortOrder || old.UpdatedAt != after.UpdatedAt || old.GitCommit != after.GitCommit
                   || old.FinalUrl != after.FinalUrl || old.Service != after.Service || old.Subservice != after.Subservice
                   || old.TocOnly != after.TocOnly;

        var type = old.IsRemoved ? ChangeType.Restored : changes.Count > 0 ? ChangeType.Changed : meta ? ChangeType.MetaOnly : (ChangeType?)null;
        if (type is null) return null;
        if (type == ChangeType.Restored) changes.Insert(0, new FieldChange { Field = "Toc", Label = "目次に再び載った", After = after.DisplayCategory });

        return new ItemDiff
        {
            Kind = ItemKind.Feature,
            Key = old.Key,
            Name = after.DisplayTitle,
            Type = type.Value,
            Fields = changes,
            BeforeJson = Json.Serialize(old),
            AfterJson = Json.Serialize(after),
        };
    }

    private static ItemDiff? CompareCmdlet(CmdletDef? old, CmdletDef fetched, bool pageFailed)
    {
        if (old is null)
        {
            return new ItemDiff
            {
                Kind = ItemKind.Cmdlet,
                Key = fetched.Name,
                Name = fetched.Name,
                Type = ChangeType.Added,
                Fields = [new FieldChange { Field = "Module", Label = pageFailed ? "一覧に追加 (ページは取得できず)" : "一覧に追加", After = fetched.Synopsis }],
                AfterJson = Json.Serialize(fetched),
            };
        }

        if (pageFailed && !old.TocOnly)
        {
            return new ItemDiff
            {
                Kind = ItemKind.Cmdlet,
                Key = old.Name,
                Name = old.Name,
                Type = ChangeType.FetchFailed,
                Fields = [new FieldChange { Field = "Fetch", Label = "ページを取得できず (現在値を残す)", Before = old.Url }],
            };
        }

        var after = fetched.Clone();
        after.AdminSummary = old.AdminSummary;
        var changes = new List<FieldChange>();
        void Field(string field, string label, string b, string a, bool minor = false, bool multi = false)
        {
            if (b != a) changes.Add(new FieldChange { Field = field, Label = label, Before = b, After = a, Minor = minor, Multiline = multi });
        }

        Field("Synopsis", "概要", old.Synopsis, after.Synopsis);
        Field("Description", "説明", old.Description, after.Description);
        Field("Syntax", "構文", old.Syntax, after.Syntax, multi: true);
        Field("Url", "URL", old.Url, after.Url, minor: true);

        var before = old.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var now = after.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var p in after.Parameters.Where(p => !before.ContainsKey(p.Name)))
            changes.Add(new FieldChange { Field = "param+" + p.Name, Label = "パラメーター追加", After = ParamText(p), Multiline = true });
        foreach (var p in old.Parameters.Where(p => !now.ContainsKey(p.Name)))
            changes.Add(new FieldChange { Field = "param-" + p.Name, Label = "パラメーター削除", Before = ParamText(p), Multiline = true });
        foreach (var p in after.Parameters.Where(p => before.ContainsKey(p.Name)))
        {
            var b = ParamText(before[p.Name]);
            var a = ParamText(p);
            if (b != a) changes.Add(new FieldChange { Field = "param~" + p.Name, Label = "パラメーター変更", Before = b, After = a, Multiline = true });
        }

        var meta = old.UpdatedAt != after.UpdatedAt || old.GitCommit != after.GitCommit || old.TocOnly != after.TocOnly;
        var type = old.IsRemoved ? ChangeType.Restored : changes.Count > 0 ? ChangeType.Changed : meta ? ChangeType.MetaOnly : (ChangeType?)null;
        if (type is null) return null;
        if (type == ChangeType.Restored) changes.Insert(0, new FieldChange { Field = "Module", Label = "一覧に再び載った", After = after.Synopsis });

        return new ItemDiff
        {
            Kind = ItemKind.Cmdlet,
            Key = old.Name,
            Name = old.Name,
            Type = type.Value,
            Fields = changes,
            BeforeJson = Json.Serialize(old),
            AfterJson = Json.Serialize(after),
        };
    }

    /// <summary>パラメーター 1 個を比べるための文字列 (名前・型・必須・説明)。</summary>
    public static string ParamText(ParamDef p) =>
        $"-{p.Name} [{(string.IsNullOrEmpty(p.Type) ? "型なし" : p.Type)}]{(p.Required ? " 必須" : "")}\n{p.Description}";
}
