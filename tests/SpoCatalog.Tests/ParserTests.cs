using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Learn;
using static SpoCatalog.Tests.LearnPages;

namespace SpoCatalog.Tests;

public class TocParserTests
{
    [Fact]
    public void 相対と絶対と外部のリンクを正規化し外部は数える()
    {
        var json = Toc(new TocItem("Root", "introduction",
            new TocItem("Group", null,
                new TocItem("Relative", "sub/page.md"),
                new TocItem("Absolute path", "/microsoft-365/compliance/info?bc=%2FSharePoint%2Ftoc.json"),
                new TocItem("Full", "https://learn.microsoft.com/ja-jp/purview/labels#anchor"),
                new TocItem("Support", "https://support.microsoft.com/a"),
                new TocItem("Anchor", "#top"))));
        var list = TocParser.Parse(json, TocUrl, out var skipped);
        Assert.Equal(
            [
                "https://learn.microsoft.com/en-us/sharepoint/introduction",
                "https://learn.microsoft.com/en-us/sharepoint/sub/page",
                "https://learn.microsoft.com/en-us/microsoft-365/compliance/info",
                "https://learn.microsoft.com/en-us/purview/labels",
            ], list.Select(e => e.Url));
        Assert.Equal(1, skipped);
        Assert.Equal("Root > Group", list[1].Path);
    }

    [Fact]
    public void 最上位の記事は自分の名前を分類にする()
    {
        var list = TocParser.Parse(Toc(new TocItem("SharePoint and OneDrive", "introduction", new TocItem("Child", "child"))), TocUrl);
        Assert.Equal("SharePoint and OneDrive", list[0].Path);
        Assert.Equal("SharePoint and OneDrive", list[1].Path);
    }

    [Fact]
    public void 最上位が複数ある目次は先頭の名前を根にそろえる()
    {
        var url = "https://learn.microsoft.com/en-us/microsoft-365/documentprocessing/toc.json";
        var json = Toc(new TocItem("Document processing services", "./"),
            new TocItem("Get started", null, new TocItem("Overview", "syntex-overview")),
            new TocItem("Autofill columns", null, new TocItem("Overview", "autofill-overview")));
        var list = TocParser.Parse(json, url);
        Assert.Equal("https://learn.microsoft.com/en-us/microsoft-365/documentprocessing", list[0].Url);
        Assert.Equal("Document processing services", list[0].Path);
        Assert.Equal("Document processing services > Get started", list[1].Path);
        Assert.Equal("Document processing services > Autofill columns", list[2].Path);
    }

    [Fact]
    public void 同じ記事が二度出ても一度だけ数える()
    {
        var list = TocParser.Parse(Toc(new TocItem("A", "page"), new TocItem("B", "page")), TocUrl);
        Assert.Single(list);
    }

    [Theory]
    [InlineData("https://learn.microsoft.com/ja-jp/SharePoint/Intro/", "https://learn.microsoft.com/en-us/sharepoint/intro")]
    [InlineData("https://learn.microsoft.com/sharepoint/intro?view=o365", "https://learn.microsoft.com/en-us/sharepoint/intro")]
    [InlineData("http://learn.microsoft.com/en-us/a#b", "https://learn.microsoft.com/en-us/a")]
    public void 正規形(string input, string expected) => Assert.Equal(expected, TocParser.Canonical(input));

    [Fact]
    public void 言語を差し替える() =>
        Assert.Equal(TocUrlJa, TocParser.ToLocale(TocUrl, "ja-jp"));
}

public class LearnHtmlTests
{
    [Fact]
    public void メタ情報と本文と見出しを取る()
    {
        var page = LearnHtml.Parse(Article("Manage sharing", "Learn &amp; share.", "2026-09-01", ("First", "Para one."), ("Second", "Para two.")));
        Assert.Equal("Manage sharing", page.Title);
        Assert.Equal("Learn & share.", page.Description);
        Assert.Equal("2026-09-01", page.MsDate);
        Assert.Equal("2026-09-01", page.UpdatedAt);
        Assert.Equal("abc123", page.GitCommit);
        Assert.Equal("how-to", page.Topic);
        Assert.Equal(["First", "Second"], page.Sections);
        Assert.Equal("Intro paragraph of Manage sharing.", page.Lines[0]);
        Assert.Contains("## First", page.Lines);
    }

    [Fact]
    public void 本文に作成者欄_目次_フィードバック_スクリプトを含めない()
    {
        var page = LearnHtml.Parse(Article("T", "D", "2026-01-01", ("Only", "Body.")));
        var body = page.Body;
        Assert.DoesNotContain("Last updated", body);
        Assert.DoesNotContain("In this article", body);
        Assert.DoesNotContain("Feedback", body);
        Assert.DoesNotContain("Was this page helpful", body);
        Assert.DoesNotContain("not a heading", body);
        Assert.DoesNotContain("Additional resources", body);
    }

    [Fact]
    public void 箇条書きと表とpreを行にする()
    {
        var lines = LearnHtml.ToLines("<ul><li>One</li><li><p>Two</p></li></ul><table><tr><td>A</td><td>B</td></tr></table><pre><code>line1\nline2</code></pre><p>a\nb</p>");
        Assert.Equal(["・One", "・Two", "A | B", "line1", "line2", "a b"], lines);
    }

    [Fact]
    public void wbrは空白にしない()
    {
        Assert.Equal(["-AddInformationSegment"], LearnHtml.ToLines("<h3>-Add<wbr>Information<wbr>Segment</h3>").Select(l => l.TrimStart('#', ' ')).ToList());
    }

    [Theory]
    [InlineData("2026-07-30T00:00:00Z", "2026-07-30")]
    [InlineData("07/30/2026", "2026-07-30")]
    [InlineData("", null)]
    public void 日付をそろえる(string raw, string? expected) => Assert.Equal(expected, LearnHtml.Date(raw));

    [Fact]
    public void ゼロ幅空白とノーブレークスペースを処理する() =>
        Assert.Equal("a b c", LearnHtml.Clean("a&nbsp;b​ c"));
}

public class CmdletParserTests
{
    [Fact]
    public void モジュールの表から名前と概要を取る()
    {
        var rows = CmdletParser.ParseModule(Module(("Set-SPOTenant", "Sets properties."), ("Get-SPOSite", "Returns sites.")));
        Assert.Equal(2, rows.Count);
        Assert.Equal("Set-SPOTenant", rows[0].Name);
        Assert.Equal(CmdletUrl("Set-SPOTenant"), rows[0].Url);
        Assert.Equal("Sets properties.", rows[0].Synopsis);
    }

    [Fact]
    public void パラメーターの名前_型_必須_説明を取る()
    {
        var html = Cmdlet("Set-SPOSite", "Sets site.", ("AddInformationSegment", "System.Guid[]", false, "Adds a segment."), ("Identity", "SpoSitePipeBind", true, "The site."));
        var def = CmdletParser.ParsePage(html, new ModuleRow("Set-SPOSite", CmdletUrl("Set-SPOSite"), "Sets."));
        Assert.Equal("Sets site.", def.Description);
        Assert.Equal("2026-10-20", def.UpdatedAt);
        Assert.Equal(2, def.Parameters.Count);
        var p = def.Parameters[0];
        Assert.Equal("AddInformationSegment", p.Name);
        Assert.Equal("System.Guid[]", p.Type);
        Assert.False(p.Required);
        Assert.Equal("Adds a segment.", p.Description);
        Assert.True(def.Parameters[1].Required);
        Assert.StartsWith("Set-SPOSite", def.Syntax);
        Assert.Contains("[-Identity <SpoSitePipeBind>]", def.Syntax);
    }

    [Fact]
    public void パラメーターの節が無ければ空() =>
        Assert.Empty(CmdletParser.ParseParameters("<html><h2 id=\"syntax\">Syntax</h2></html>"));
}

public class FeatureAnalyzerTests
{
    [Fact]
    public void 目印は語があるときだけ付く()
    {
        var tags = FeatureAnalyzer.Tags("Restrict access", "Use SharePoint Advanced Management.", "This feature is in preview. Run Set-SPOTenant.");
        Assert.Contains("SharePoint Advanced Management", tags);
        Assert.Contains("プレビュー", tags);
        Assert.Contains("PowerShell", tags);
        Assert.DoesNotContain("廃止・提供終了", tags);
        Assert.DoesNotContain("プレビュー", FeatureAnalyzer.Tags("Print preview", "", "Use the print preview pane."));
    }

    [Fact]
    public void コマンドレットは出てきた順に重複なく()
    {
        Assert.Equal(["Set-SPOTenant", "Get-SPOSite"], FeatureAnalyzer.Cmdlets("Set-SPOTenant -X; Get-SPOSite | Set-SPOTenant"));
    }

    [Fact]
    public void 日付のある行を拾う()
    {
        var lines = FeatureAnalyzer.DatedLines(["## April 2, 2026", "Retired on April 2, 2026.", "No date here.", "Starting mid 2027 this changes.", "Updated 2026-05-01."]);
        Assert.Equal(["Retired on April 2, 2026.", "Starting mid 2027 this changes.", "Updated 2026-05-01."], lines);
    }
}

public class LineDiffTests
{
    [Fact]
    public void 追加と削除と同じ行()
    {
        var d = LineDiff.Compute(["a", "b", "c", "d"], ["a", "x", "c", "d", "e"]);
        Assert.Equal("a", d[0].Text);
        Assert.Equal(LineOp.Same, d[0].Op);
        Assert.Contains(d, l => l is { Op: LineOp.Deleted, Text: "b" });
        Assert.Contains(d, l => l is { Op: LineOp.Added, Text: "x" });
        Assert.Contains(d, l => l is { Op: LineOp.Added, Text: "e" });
        Assert.Equal(3, d.Count(l => l.Op == LineOp.Same));
        Assert.Equal("+2 行 / -1 行", LineDiff.Summary(d));
    }

    [Fact]
    public void 空からと空へ()
    {
        Assert.All(LineDiff.Compute("", "a\nb"), l => Assert.Equal(LineOp.Added, l.Op));
        Assert.All(LineDiff.Compute("a\nb", ""), l => Assert.Equal(LineOp.Deleted, l.Op));
        Assert.Empty(LineDiff.Compute("", ""));
    }

    [Fact]
    public void 大きくても順序を保つ()
    {
        var before = Enumerable.Range(0, 3000).Select(i => "L" + i).ToList();
        var after = before.Select((l, i) => i % 100 == 0 ? l + "!" : l).ToList();
        var d = LineDiff.Compute(before, after);
        Assert.Equal(after, d.Where(l => l.Op != LineOp.Deleted).Select(l => l.Text));
        Assert.Equal(before, d.Where(l => l.Op != LineOp.Added).Select(l => l.Text));
    }
}
