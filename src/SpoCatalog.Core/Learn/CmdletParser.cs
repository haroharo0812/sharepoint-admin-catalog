using System.Text.RegularExpressions;
using SpoCatalog.Core.Model;

namespace SpoCatalog.Core.Learn;

/// <summary>モジュールの入口ページの表の 1 行。</summary>
public sealed record ModuleRow(string Name, string Url, string Synopsis);

/// <summary>
/// SharePoint Online 管理シェルのリファレンスを読む。
/// 入口ページは「名前 | 概要」の表、各コマンドレットのページは Syntax の pre と、
/// Parameters の h3 (id="-名前") ごとの説明・型の表・必須かどうかの表でできている。
/// </summary>
public static partial class CmdletParser
{
    public const string ModuleUrl = "https://learn.microsoft.com/en-us/powershell/module/microsoft.online.sharepoint.powershell/";

    [GeneratedRegex(@"<tr>\s*<td[^>]*>\s*<a[^>]*href=""(?<href>[^""]+)""[^>]*>(?<name>[A-Za-z]+-[A-Za-z0-9]+)</a>\s*</td>\s*<td[^>]*>(?<syn>.*?)</td>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ModuleRowRegex();

    [GeneratedRegex(@"<pre><code class=""lang-Syntax"">(?<code>.*?)</code></pre>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SyntaxBlock();

    [GeneratedRegex(@"<h3\s+id=""-(?<id>[a-z0-9]+)""[^>]*>(?<name>.*?)</h3>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ParamHeading();

    [GeneratedRegex(@"<h2\b", RegexOptions.IgnoreCase)]
    private static partial Regex H2Open();

    [GeneratedRegex(@"<h4\b", RegexOptions.IgnoreCase)]
    private static partial Regex H4Open();

    [GeneratedRegex(@"<td>\s*Type:\s*</td>\s*<td>(?<t>.*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TypeCell();

    [GeneratedRegex(@"<td>\s*Mandatory:\s*</td>\s*<td>\s*True\s*</td>", RegexOptions.IgnoreCase)]
    private static partial Regex MandatoryTrue();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>入口ページの表からコマンドレット名・URL・概要を取る。SPO 以外の名前 (Connect-SPOService などは SPO を含む) も表にあれば拾う。</summary>
    public static IReadOnlyList<ModuleRow> ParseModule(string html, string moduleUrl = ModuleUrl)
    {
        var result = new List<ModuleRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseUri = new Uri(moduleUrl.EndsWith('/') ? moduleUrl : moduleUrl + "/");
        foreach (Match m in ModuleRowRegex().Matches(html))
        {
            var name = m.Groups["name"].Value;
            if (!seen.Add(name)) continue;
            var href = System.Net.WebUtility.HtmlDecode(m.Groups["href"].Value);
            var url = TocParser.Normalize(href, baseUri) ?? "";
            result.Add(new ModuleRow(name, url, LearnHtml.Clean(m.Groups["syn"].Value)));
        }

        return result;
    }

    /// <summary>コマンドレットのページを読む。名前と概要は入口ページの値を使う。</summary>
    public static CmdletDef ParsePage(string html, ModuleRow row)
    {
        var meta = LearnHtml.ReadMeta(html);
        var def = new CmdletDef
        {
            Name = row.Name,
            Url = row.Url,
            Synopsis = row.Synopsis,
            Description = LearnHtml.Clean(meta.GetValueOrDefault("description") ?? ""),
            UpdatedAt = LearnHtml.Date(meta.GetValueOrDefault("updated_at") ?? meta.GetValueOrDefault("ms.date")),
            GitCommit = meta.GetValueOrDefault("git_commit_id"),
        };

        var syntax = SyntaxBlock().Matches(html)
            .Select(m => System.Net.WebUtility.HtmlDecode(Regex.Replace(m.Groups["code"].Value, "<[^>]+>", "")).Replace("\r", "").Trim())
            .Where(s => s.Length > 0)
            .Distinct()
            .ToList();
        def.Syntax = string.Join("\n\n", syntax);
        def.Parameters = ParseParameters(html);
        return def;
    }

    public static List<ParamDef> ParseParameters(string html)
    {
        var start = html.IndexOf("id=\"parameters\"", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return [];
        var h2After = H2Open().Match(html, start);
        var end = h2After.Success ? h2After.Index : html.Length;
        var region = html[start..end];

        var heads = ParamHeading().Matches(region).ToList();
        var list = new List<ParamDef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < heads.Count; i++)
        {
            var h = heads[i];
            var blockEnd = i + 1 < heads.Count ? heads[i + 1].Index : region.Length;
            var block = region[(h.Index + h.Length)..blockEnd];
            var name = LearnHtml.Clean(h.Groups["name"].Value).TrimStart('-').Replace(" ", "");
            if (name.Length == 0 || !seen.Add(name)) continue;

            var h4 = H4Open().Match(block);
            var descHtml = h4.Success ? block[..h4.Index] : block;
            var description = string.Join("\n", LearnHtml.ToLines(descHtml));
            var type = TypeCell().Match(block) is { Success: true } t ? LearnHtml.Clean(t.Groups["t"].Value).Replace(" ", "") : "";

            list.Add(new ParamDef
            {
                Name = name,
                Type = type,
                Required = MandatoryTrue().IsMatch(block),
                Description = description,
            });
        }

        return list;
    }
}
