using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpoCatalog.Core.Learn;

/// <summary>目次の 1 項目 (ページへのリンクのあるものだけ)。Path は親の見出しを「 > 」でつないだもの。</summary>
public sealed record TocEntry(string Title, string Url, string Path, int Order);

/// <summary>
/// Learn の目次 (toc.json) を平らにする。href は相対・「/」始まり・絶対 URL が混ざるので、
/// https://learn.microsoft.com/en-us/... の形にそろえ、? と # 以降と .md を落とす。
/// learn.microsoft.com 以外 (support.microsoft.com など) は記事として取れないので外す。
/// </summary>
public static partial class TocParser
{
    public static IReadOnlyList<TocEntry> Parse(string json, string tocUrl) => Parse(json, tocUrl, out _);

    /// <param name="skipped">learn.microsoft.com 以外を指していて外した項目の数。</param>
    public static IReadOnlyList<TocEntry> Parse(string json, string tocUrl, out int skipped)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<TocEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseUri = new Uri(tocUrl);
        var skip = 0;
        if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            // 最上位が複数ある目次 (ドキュメント処理など) は、先頭の項目 (目次全体の入口) の名前を分類の根にそろえる
            var tops = items.EnumerateArray().ToList();
            var root = tops.Count > 1 ? TitleOf(tops[0]) : "";
            for (var i = 0; i < tops.Count; i++) Walk([tops[i]], i == 0 ? "" : root, baseUri, list, seen, ref skip);
        }

        // 最上位の記事 (目次の入口) は親が無いので、自分の名前を分類にする
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Path.Length == 0) list[i] = list[i] with { Path = list[i].Title };
        }

        skipped = skip;
        return list;
    }

    private static string TitleOf(JsonElement it) =>
        it.TryGetProperty("toc_title", out var t) ? (t.GetString() ?? "").Replace("​", "").Trim() : "";

    private static void Walk(IEnumerable<JsonElement> items, string parent, Uri baseUri, List<TocEntry> list, HashSet<string> seen, ref int skipped)
    {
        foreach (var it in items)
        {
            var title = TitleOf(it);
            var path = parent.Length == 0 ? title : parent + " > " + title;
            if (it.TryGetProperty("href", out var h) && h.GetString() is { Length: > 0 } href)
            {
                if (Normalize(href, baseUri) is { } url)
                {
                    if (seen.Add(url)) list.Add(new TocEntry(title, url, parent, list.Count));
                }
                else if (!href.StartsWith('#'))
                {
                    skipped++;
                }
            }

            if (it.TryGetProperty("children", out var ch) && ch.ValueKind == JsonValueKind.Array) Walk(ch.EnumerateArray(), path, baseUri, list, seen, ref skipped);
        }
    }

    /// <summary>目次の href を記事の URL にする。記事として取れないものは null。</summary>
    public static string? Normalize(string? href, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(href) || href.StartsWith('#')) return null;
        href = href.Split('#')[0].Split('?')[0];
        if (href.Length == 0) return null;
        Uri abs;
        if (href.StartsWith('/') && !href.StartsWith("//"))
        {
            abs = new Uri("https://learn.microsoft.com/en-us" + href);
        }
        else if (!Uri.TryCreate(href, UriKind.Absolute, out abs!))
        {
            abs = new Uri(baseUri, href);
        }

        if (!abs.Host.Equals("learn.microsoft.com", StringComparison.OrdinalIgnoreCase)) return null;
        var s = abs.GetLeftPart(UriPartial.Path);
        if (s.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) s = s[..^3];
        return Canonical(s);
    }

    /// <summary>比べるための正規形 (小文字・ロケールを en-us・末尾の / なし)。</summary>
    public static string Canonical(string url)
    {
        var s = url.Trim().Split('#')[0].Split('?')[0];
        s = LocaleRegex().Replace(s, "learn.microsoft.com/en-us/");
        if (!LocaleRegex().IsMatch(s)) s = NoLocaleRegex().Replace(s, "learn.microsoft.com/en-us/");
        s = s.ToLowerInvariant().Replace("http://", "https://");
        return s.TrimEnd('/');
    }

    /// <summary>en-us の URL を別の言語の URL にする。</summary>
    public static string ToLocale(string url, string locale) =>
        LocaleRegex().Replace(url, $"learn.microsoft.com/{locale}/");

    [GeneratedRegex(@"learn\.microsoft\.com/[a-z]{2}-[a-z]{2,4}/", RegexOptions.IgnoreCase)]
    private static partial Regex LocaleRegex();

    [GeneratedRegex(@"learn\.microsoft\.com/", RegexOptions.IgnoreCase)]
    private static partial Regex NoLocaleRegex();
}
