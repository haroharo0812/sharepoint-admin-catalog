using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using SpoCatalog.Core.Data;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;

namespace SpoCatalog.Tests;

/// <summary>通信しない Learn。URL ごとに返す中身を決めておく (登録の無い URL は 404)。</summary>
internal sealed class FakeLearn : ILearnClient
{
    public ConcurrentDictionary<string, string> Pages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentDictionary<string, int> Errors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentBag<string> Requested { get; } = [];

    public Task<LearnResponse> GetAsync(string url, CancellationToken cancel)
    {
        Requested.Add(url);
        var key = url.TrimEnd('/');
        if (Errors.TryGetValue(key, out var status)) return Task.FromResult(LearnResponse.Failure($"HTTP {status}", status));
        return Task.FromResult(Pages.TryGetValue(key, out var html)
            ? new LearnResponse(200, html, null, url)
            : LearnResponse.Failure("HTTP 404 Not Found", 404));
    }

    public void Set(string url, string content) => Pages[url.TrimEnd('/')] = content;

    public void Remove(string url) => Pages.TryRemove(url.TrimEnd('/'), out _);
}

/// <summary>試験用の Learn のページを作る。形は実際の Learn に合わせてある (meta・h1・2 つ目の div.content・フィードバック欄)。</summary>
internal static class LearnPages
{
    public const string TocUrl = "https://learn.microsoft.com/en-us/sharepoint/toc.json";
    public const string TocUrlJa = "https://learn.microsoft.com/ja-jp/sharepoint/toc.json";
    public const string Base = "https://learn.microsoft.com/en-us/sharepoint/";
    public const string BaseJa = "https://learn.microsoft.com/ja-jp/sharepoint/";
    public const string ModuleUrl = CmdletParser.ModuleUrl;

    public sealed record TocItem(string Title, string? Href, params TocItem[] Children);

    public static string Toc(params TocItem[] items)
    {
        object Map(TocItem i) => i.Href is null
            ? new { toc_title = i.Title, children = i.Children.Select(Map).ToArray() }
            : i.Children.Length == 0
                ? new { toc_title = i.Title, href = i.Href }
                : new { toc_title = i.Title, href = i.Href, children = i.Children.Select(Map).ToArray() };

        return JsonSerializer.Serialize(new { items = items.Select(Map).ToArray() });
    }

    public static string Article(string title, string description, string msDate, params (string Heading, string Paragraph)[] sections) =>
        Article(title, description, msDate, "en-us", "Intro paragraph of " + title + ".", sections);

    public static string Article(string title, string description, string msDate, string locale, string intro, params (string Heading, string Paragraph)[] sections)
    {
        var sb = new StringBuilder();
        sb.Append($"""
            <!DOCTYPE html><html lang="{locale}"><head>
            <meta name="description" content="{WebUtility.HtmlEncode(description)}" />
            <meta name="ms.date" content="{msDate}T00:00:00Z" />
            <meta name="updated_at" content="{msDate}T08:00:00Z" />
            <meta name="git_commit_id" content="abc123" />
            <meta name="ms.topic" content="how-to" />
            <meta name="ms.service" content="sharepoint-online" />
            <title>{WebUtility.HtmlEncode(title)} | Microsoft Learn</title>
            <script>var x = "<h2>not a heading</h2>";</script>
            </head><body>
            <nav>site navigation</nav>
            <main id="main">
            <div class="content"><h1 id="t">{WebUtility.HtmlEncode(title)}</h1></div>
            <div id="article-metadata"><span>Last updated on 2026-10-01</span><span>Contributors</span></div>
            <nav id="center-doc-outline"><h2 id="ms--in-this-article">In this article</h2></nav>
            <div class="content">
            <p>{WebUtility.HtmlEncode(intro)}</p>
            """);
        foreach (var (h, p) in sections)
        {
            sb.Append($"<h2 id=\"{h.ToLowerInvariant().Replace(' ', '-')}\">{WebUtility.HtmlEncode(h)}</h2>\n<p>{WebUtility.HtmlEncode(p)}</p>\n");
        }

        sb.Append("""
            </div>
            <div id="assertive-live-region" role="alert"></div>
            <section id="site-user-feedback-footer"><h2 id="ms--feedback">Feedback</h2><p>Was this page helpful?</p></section>
            <div id="ms--additional-resources-mobile"><h2>Additional resources</h2></div>
            </main></body></html>
            """);
        return sb.ToString();
    }

    public static string Module(params (string Name, string Synopsis)[] rows)
    {
        var sb = new StringBuilder("<html><head></head><body><main><table><tbody>");
        foreach (var (name, syn) in rows)
            sb.Append($"<tr>\n\t<td>\n\t\t<a href=\"{name.ToLowerInvariant()}?view=sharepoint-ps\" data-linktype=\"relative-path\">{name}</a>\n\t</td>\n\t<td>\n\t\t<p>{WebUtility.HtmlEncode(syn)}</p>\n\t</td>\n</tr>\n");
        sb.Append("</tbody></table></main></body></html>");
        return sb.ToString();
    }

    public static string CmdletUrl(string name) => ModuleUrl + name.ToLowerInvariant();

    public static string Cmdlet(string name, string description, params (string Name, string Type, bool Required, string Description)[] parameters)
    {
        var sb = new StringBuilder($"""
            <html><head>
            <meta name="description" content="{WebUtility.HtmlEncode(description)}" />
            <meta name="updated_at" content="2026-10-20T08:00:00Z" />
            <meta name="git_commit_id" content="def456" />
            </head><body><main>
            <h1>{name}</h1>
            <h2 id="syntax" data-chunk-ids="default">Syntax</h2>
            <h3 id="default">Default</h3>
            <div><pre><code class="lang-Syntax">{name}
                {string.Join("\n    ", parameters.Select(p => $"[-{p.Name} &lt;{p.Type}&gt;]"))}
                [&lt;CommonParameters&gt;]
            </code></pre></div>
            <h2 id="parameters" data-chunk-ids="x">Parameters</h2>
            """);
        foreach (var p in parameters)
        {
            var wbr = string.Join("<wbr>", SplitCamel(p.Name));
            sb.Append($"""
                <h3 id="-{p.Name.ToLowerInvariant()}" data-chunk-ids="{p.Name.ToLowerInvariant()}" class="font-family-monospace">-{wbr}</h3>
                <p>{WebUtility.HtmlEncode(p.Description)}</p>
                <h4 id="{p.Name.ToLowerInvariant()}-properties">Parameter properties</h4>
                <table class="table"><tbody><tr><td>Type:</td><td><p><span class="no-loc xref">{p.Type}</span></p>
                </td></tr><tr><td>Default value:</td><td>None</td></tr></tbody></table>
                <h4 id="{p.Name.ToLowerInvariant()}-sets">Parameter sets</h4>
                <details><summary>Default</summary><table class="table"><tbody>
                <tr><td>Position:</td><td>Named</td></tr>
                <tr><td>Mandatory:</td><td>{(p.Required ? "True" : "False")}</td></tr>
                </tbody></table></details>
                """);
        }

        sb.Append("<h2 id=\"inputs\">Inputs</h2><p>None</p></main></body></html>");
        return sb.ToString();
    }

    private static IEnumerable<string> SplitCamel(string s)
    {
        var start = 0;
        for (var i = 1; i < s.Length; i++)
        {
            if (char.IsUpper(s[i]))
            {
                yield return s[start..i];
                start = i;
            }
        }

        yield return s[start..];
    }

    public static IReadOnlyList<SourceDef> Sources(bool withModule = true)
    {
        var list = new List<SourceDef> { new() { Id = 1, Name = "SharePoint", Kind = SourceKind.Toc, Url = TocUrl, SortOrder = 1 } };
        if (withModule) list.Add(new SourceDef { Id = 2, Name = SourceDef.ModuleSourceName, Kind = SourceKind.Module, Url = ModuleUrl, SortOrder = 9 });
        return list;
    }

    /// <summary>機能 3 件 (うち 1 件は日本語版あり)・コマンドレット 2 個の小さな Learn。</summary>
    public static FakeLearn Small()
    {
        var learn = new FakeLearn();
        learn.Set(TocUrl, Toc(new TocItem("SharePoint", "introduction",
            new TocItem("Sharing", null,
                new TocItem("External sharing", "turn-external-sharing-on-or-off"),
                new TocItem("Anyone links", "anyone-links")),
            new TocItem("Support article", "https://support.microsoft.com/office/xyz"))));
        learn.Set(TocUrlJa, Toc(new TocItem("SharePoint (日本語)", "introduction",
            new TocItem("共有", null,
                new TocItem("外部共有", "turn-external-sharing-on-or-off"),
                new TocItem("Anyone リンク", "anyone-links")),
            new TocItem("サポート記事", "https://support.microsoft.com/office/xyz"))));
        learn.Set(Base + "introduction", Article("Introduction", "Intro to SharePoint.", "2026-01-10", ("Overview", "SharePoint admin center basics.")));
        learn.Set(Base + "turn-external-sharing-on-or-off", Article("Manage sharing settings", "Learn how to change sharing.", "2026-09-01",
            ("Change the organization-level settings", "Run Set-SPOTenant -SharingCapability ExternalUserSharingOnly in PowerShell."),
            ("Guests", "Guests must sign in. Anyone links can expire.")));
        learn.Set(BaseJa + "turn-external-sharing-on-or-off", Article("共有設定を管理する", "共有の変え方を説明します。", "2026-09-01", "ja-jp", "日本語の導入。",
            ("組織レベルの設定を変更する", "PowerShell で Set-SPOTenant を実行します。"), ("ゲスト", "ゲストはサインインが必要です。")));
        learn.Set(Base + "anyone-links", Article("Anyone links", "Best practices for Anyone links.", "2026-08-15", ("Set an expiration date", "Expiration can be 0 to 730 days. This feature is in preview.")));
        learn.Set(ModuleUrl, Module(("Get-SPOTenant", "Returns SharePoint Online organization properties."), ("Set-SPOTenant", "Sets properties on the SharePoint Online organization.")));
        learn.Set(CmdletUrl("Get-SPOTenant"), Cmdlet("Get-SPOTenant", "Gets tenant settings."));
        learn.Set(CmdletUrl("Set-SPOTenant"), Cmdlet("Set-SPOTenant", "Sets tenant settings.",
            ("SharingCapability", "SharingCapabilities", false, "Determines what level of sharing is available."),
            ("RequireAnonymousLinksExpireInDays", "Int32", false, "Specifies all anonymous links expire after the number of days.")));
        return learn;
    }
}
