using System.Text;
using System.Text.RegularExpressions;

namespace SpoCatalog.Core.Learn;

/// <summary>記事 1 本から読み取った中身。Lines は見出しを「## 」「### 」、箇条を「・」で始めた本文の行。</summary>
public sealed record ArticlePage(
    string? Title,
    string Description,
    string? MsDate,
    string? UpdatedAt,
    string? GitCommit,
    string? Topic,
    string? Service,
    string? Subservice,
    IReadOnlyList<string> Lines)
{
    public IReadOnlyList<string> Sections =>
        Lines.Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l[3..].Trim()).ToList();

    public string Body => string.Join("\n", Lines);
}

/// <summary>
/// Learn のページ HTML から本文と更新日を取り出す。
/// 記事の本文は h1 の後の 2 つ目の div.content (1 つ目は h1 と作成者欄) にあり、
/// 「フィードバック」と「その他の資料」の欄より前で終わる。
/// </summary>
public static partial class LearnHtml
{
    [GeneratedRegex(@"<(script|style|nav|svg|noscript|template|button|form)\b[^>]*>.*?</\1\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DropBlocks();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex DropComments();

    [GeneratedRegex(@"<pre\b[^>]*>.*?</pre\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PreBlock();

    [GeneratedRegex(@"<h([1-4])\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingOpen();

    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItemOpen();

    [GeneratedRegex(@"</(p|h[1-6]|li|tr|pre|div|table|blockquote|ul|ol|dt|dd|summary|details)\s*>|<br\s*/?>|<(p|div|table|tr|pre|blockquote|dt|dd)\b[^>]*>",
        RegexOptions.IgnoreCase)]
    private static partial Regex BlockBreak();

    [GeneratedRegex(@"</t[dh]\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex CellEnd();

    [GeneratedRegex(@"<wbr\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex Wbr();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex DropTags();

    [GeneratedRegex(@"[^\S\n]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"<meta\s+[^>]*name\s*=\s*""(?<name>[^""]+)""[^>]*content\s*=\s*""(?<value>[^""]*)""",
        RegexOptions.IgnoreCase)]
    private static partial Regex MetaNameFirst();

    [GeneratedRegex(@"<meta\s+[^>]*content\s*=\s*""(?<value>[^""]*)""[^>]*name\s*=\s*""(?<name>[^""]+)""",
        RegexOptions.IgnoreCase)]
    private static partial Regex MetaContentFirst();

    [GeneratedRegex(@"<h1\b[^>]*>(?<t>.*?)</h1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex H1();

    [GeneratedRegex(@"<h2\b(?![^>]*\bid=""ms--)", RegexOptions.IgnoreCase)]
    private static partial Regex ArticleH2();

    [GeneratedRegex(@"<title[^>]*>(?<t>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleTag();

    /// <summary>本文の終わりの目印。先に見つかったところで切る。</summary>
    private static readonly string[] EndMarkers =
    [
        "id=\"assertive-live-region\"",
        "id=\"site-user-feedback-footer\"",
        "id=\"ms--feedback\"",
        "id=\"ms--additional-resources",
        "</main",
    ];

    public static ArticlePage Parse(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return new ArticlePage(null, "", null, null, null, null, null, null, []);
        var meta = ReadMeta(html);
        return new ArticlePage(
            ReadTitle(html, meta),
            Clean(meta.GetValueOrDefault("description") ?? ""),
            Date(meta.GetValueOrDefault("ms.date")),
            Date(meta.GetValueOrDefault("updated_at")),
            meta.GetValueOrDefault("git_commit_id"),
            meta.GetValueOrDefault("ms.topic"),
            meta.GetValueOrDefault("ms.service"),
            meta.GetValueOrDefault("ms.subservice"),
            ToLines(ArticleRegion(html)));
    }

    /// <summary>記事の本文の HTML (h1 より後・フィードバック欄より前)。</summary>
    public static string ArticleRegion(string html)
    {
        var start = html.IndexOf("<main", StringComparison.OrdinalIgnoreCase);
        if (start < 0) start = 0;
        var h1 = H1().Match(html, start);
        if (h1.Success)
        {
            start = h1.Index + h1.Length;
            var content = html.IndexOf("<div class=\"content\">", start, StringComparison.OrdinalIgnoreCase);
            // 「この記事の内容」(id="ms--in-this-article") などページの部品の h2 は本文の見出しに数えない
            var h2 = ArticleH2().Match(html, start);
            var firstH2 = h2.Success ? h2.Index : -1;
            if (content >= 0 && (firstH2 < 0 || content < firstH2)) start = content;
        }

        var end = html.Length;
        foreach (var marker in EndMarkers)
        {
            var i = html.IndexOf(marker, start, StringComparison.OrdinalIgnoreCase);
            if (i >= 0 && i < end) end = i;
        }

        // 目印は要素の途中 (属性) にあるので、その要素の「<」まで戻す
        var lt = html.LastIndexOf('<', Math.Max(start, end - 1));
        if (end < html.Length && lt > start) end = lt;
        return html[start..end];
    }

    /// <summary>HTML の断片を本文の行にする。pre の中だけは改行を残す。</summary>
    public static IReadOnlyList<string> ToLines(string fragment)
    {
        fragment = DropComments().Replace(fragment, " ");
        fragment = DropBlocks().Replace(fragment, " ");
        fragment = Wbr().Replace(fragment, "");

        var sb = new StringBuilder(fragment.Length);
        var last = 0;
        foreach (Match pre in PreBlock().Matches(fragment))
        {
            sb.Append(fragment, last, pre.Index - last).Replace('\n', ' ', sb.Length - (pre.Index - last), pre.Index - last);
            sb.Append('\n').Append(pre.Value).Append('\n');
            last = pre.Index + pre.Length;
        }

        var tail = fragment[last..].Replace('\r', ' ').Replace('\n', ' ');
        sb.Append(tail);
        var text = sb.ToString().Replace("\r", "");

        text = HeadingOpen().Replace(text, m => "\n" + m.Groups[1].Value switch
        {
            "1" => "# ",
            "2" => "## ",
            "3" => "### ",
            _ => "#### ",
        });
        text = ListItemOpen().Replace(text, "\n・");
        text = CellEnd().Replace(text, " | ");
        text = BlockBreak().Replace(text, "\n");
        text = DropTags().Replace(text, "");
        text = Decode(text);

        var lines = new List<string>();
        var bullet = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = Spaces().Replace(raw, " ").Trim();
            if (line.EndsWith(" |", StringComparison.Ordinal)) line = line[..^2].TrimEnd();
            if (line == "・")
            {
                // <li><p>…</p></li> の形では箇条の印と中身が別の行になるので、次の行に付ける
                bullet = true;
                continue;
            }

            if (line.Length == 0 || line is "#" or "##" or "###" or "####") continue;
            if (bullet && !line.StartsWith('・') && !line.StartsWith('#')) line = "・" + line;
            bullet = false;
            lines.Add(line);
        }

        return lines;
    }

    /// <summary>meta の name と content を拾う（属性の順序はページによって違う）。同じ name は最初のものを使う。</summary>
    public static IReadOnlyDictionary<string, string> ReadMeta(string html)
    {
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var head = html.IndexOf("</head", StringComparison.OrdinalIgnoreCase) is var i and > 0 ? html[..i] : html;
        foreach (var regex in new[] { MetaNameFirst(), MetaContentFirst() })
        {
            foreach (Match m in regex.Matches(head))
            {
                var name = m.Groups["name"].Value.Trim();
                if (!meta.ContainsKey(name)) meta[name] = System.Net.WebUtility.HtmlDecode(m.Groups["value"].Value.Trim());
            }
        }

        return meta;
    }

    /// <summary>ISO 形式でも m/d/yyyy でも yyyy-MM-dd に揃える。</summary>
    public static string? Date(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var head = raw.Trim();
        if (head.Length >= 10 && head[4] == '-' && head[7] == '-') return head[..10];
        if (DateTime.TryParse(head, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return parsed.ToString("yyyy-MM-dd");
        }

        return head;
    }

    /// <summary>タグを除き、実体参照を戻し、空白を 1 つにまとめる。</summary>
    public static string Clean(string html) =>
        Spaces().Replace(Decode(DropTags().Replace(Wbr().Replace(html, ""), " ")).Replace('\n', ' '), " ").Trim();

    private static string? ReadTitle(string html, IReadOnlyDictionary<string, string> meta)
    {
        var h1 = H1().Match(html);
        if (h1.Success && Clean(h1.Groups["t"].Value) is { Length: > 0 } fromH1) return fromH1;
        if (meta.TryGetValue("title", out var fromMeta) && !string.IsNullOrWhiteSpace(fromMeta)) return fromMeta;
        var m = TitleTag().Match(html);
        if (!m.Success) return null;
        var text = Clean(m.Groups["t"].Value);
        var cut = text.IndexOf(" | Microsoft Learn", StringComparison.OrdinalIgnoreCase);
        return cut > 0 ? text[..cut].Trim() : text;
    }

    /// <summary>実体参照を戻す。&amp;nbsp; とゼロ幅空白は普通の空白にする。</summary>
    private static string Decode(string text)
    {
        var decoded = System.Net.WebUtility.HtmlDecode(text);
        var sb = new StringBuilder(decoded.Length);
        foreach (var c in decoded)
        {
            sb.Append(c switch
            {
                ' ' or ' ' or ' ' or ' ' => ' ',
                '​' or '﻿' => '\0',
                _ => c,
            });
        }

        return sb.Replace("\0", "").ToString();
    }
}
