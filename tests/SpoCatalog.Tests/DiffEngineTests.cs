using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;

namespace SpoCatalog.Tests;

public class DiffEngineTests
{
    internal static FeatureDef F(string key, string body = "Body", string source = "SharePoint") => new()
    {
        Key = "https://learn.microsoft.com/en-us/sharepoint/" + key,
        SourceName = source,
        TitleEn = "Title " + key,
        TitleJa = "タイトル " + key,
        DescriptionEn = "Desc",
        DescriptionJa = "説明",
        CategoryEn = "SharePoint > Sharing",
        CategoryJa = "SharePoint > 共有",
        MsDate = "2026-01-01",
        BodyEn = body,
        BodyHash = FeatureAnalyzer.Hash(body),
        SectionsEn = ["A"],
        SectionsJa = ["あ"],
    };

    internal static CmdletDef C(string name, params string[] parameters) => new()
    {
        Name = name,
        Url = "u/" + name,
        Synopsis = "Syn " + name,
        Parameters = parameters.Select(p => new ParamDef { Name = p, Type = "String", Description = "D " + p }).ToList(),
    };

    private static Snapshot Snap(IEnumerable<FeatureDef> f, IEnumerable<CmdletDef>? c = null, bool complete = true) => new()
    {
        Features = f.ToList(),
        Cmdlets = (c ?? []).ToList(),
        CompleteSources = complete ? ["SharePoint", SourceDef.ModuleSourceName] : [],
    };

    [Fact]
    public void 同じなら差分なし()
    {
        var cur = Snap([F("a")], [C("Get-SPOSite", "Identity")]);
        Assert.Empty(DiffEngine.Compute(cur, Snap([F("a")], [C("Get-SPOSite", "Identity")])));
    }

    [Fact]
    public void 追加_変更_削除()
    {
        var cur = Snap([F("a"), F("b")]);
        var next = Snap([F("a", "Body changed"), F("c")]);
        var d = DiffEngine.Compute(cur, next, cmdletsFetched: false);
        Assert.Equal(ChangeType.Changed, d.Single(x => x.Key.EndsWith("/a")).Type);
        Assert.Equal(ChangeType.Removed, d.Single(x => x.Key.EndsWith("/b")).Type);
        Assert.Equal(ChangeType.Added, d.Single(x => x.Key.EndsWith("/c")).Type);
        var changed = d.Single(x => x.Key.EndsWith("/a"));
        Assert.Equal("BodyEn", Assert.Single(changed.Fields).Field);
        Assert.False(changed.IsMinor);
        Assert.True(changed.DefaultSelected);
    }

    [Fact]
    public void 目次が取れなかった取得元の項目は削除と判定しない()
    {
        var cur = Snap([F("a"), F("b", source: "Archive")]);
        var next = Snap([F("a")]);
        next.CompleteSources = ["SharePoint"];
        var d = DiffEngine.Compute(cur, next, cmdletsFetched: false);
        Assert.Empty(d);
    }

    [Fact]
    public void ページが取れなければ現在値を残す()
    {
        var cur = Snap([F("a")]);
        var failed = F("a", "");
        failed.TocOnly = true;
        var next = Snap([failed]);
        next.FailedKeys = [failed.Key];
        var d = Assert.Single(DiffEngine.Compute(cur, next, cmdletsFetched: false));
        Assert.Equal(ChangeType.FetchFailed, d.Type);
        Assert.False(d.Applicable);
        Assert.Null(d.AfterJson);
    }

    [Fact]
    public void 日本語を取らなかったときは日本語の欄を比べず引き継ぐ()
    {
        var cur = Snap([F("a")]);
        var en = F("a");
        en.TitleJa = "";
        en.DescriptionJa = "";
        en.SectionsJa = [];
        var next = Snap([en]);
        next.IncludesJapanese = false;
        Assert.Empty(DiffEngine.Compute(cur, next, cmdletsFetched: false));

        en.TitleEn = "New title";
        var d = Assert.Single(DiffEngine.Compute(cur, next, cmdletsFetched: false));
        var after = Json.Deserialize<FeatureDef>(d.AfterJson!);
        Assert.Equal("タイトル a", after.TitleJa);
        Assert.Equal("説明", after.DescriptionJa);
    }

    [Fact]
    public void 日本語だけの変化は軽微()
    {
        var next = F("a");
        next.TitleJa = "新しい訳";
        var d = Assert.Single(DiffEngine.Compute(Snap([F("a")]), Snap([next]), cmdletsFetched: false));
        Assert.True(d.IsMinor);
        Assert.Equal("TitleJa", d.Fields.Single().Field);
    }

    [Fact]
    public void 手で直した欄は比べず手の値を残す()
    {
        var cur = F("a");
        cur.TitleJa = "自社の呼び方";
        cur.ManualFields = ["TitleJa"];
        cur.AdminSummary = "補足";
        var next = F("a");
        next.TitleJa = "Learn の訳";
        Assert.Empty(DiffEngine.Compute(Snap([cur]), Snap([next]), cmdletsFetched: false));

        next.DescriptionEn = "Changed";
        var d = Assert.Single(DiffEngine.Compute(Snap([cur]), Snap([next]), cmdletsFetched: false));
        var after = Json.Deserialize<FeatureDef>(d.AfterJson!);
        Assert.Equal("自社の呼び方", after.TitleJa);
        Assert.Equal("補足", after.AdminSummary);
        Assert.Equal(["TitleJa"], after.ManualFields);
    }

    [Fact]
    public void 付随情報だけの変化は既定で選ばない()
    {
        var next = F("a");
        next.UpdatedAt = "2026-10-01";
        next.SortOrder = 5;
        var d = Assert.Single(DiffEngine.Compute(Snap([F("a")]), Snap([next]), cmdletsFetched: false));
        Assert.Equal(ChangeType.MetaOnly, d.Type);
        Assert.False(d.DefaultSelected);
    }

    [Fact]
    public void 消えた項目が再び載れば復活()
    {
        var gone = F("a");
        gone.IsRemoved = true;
        var d = Assert.Single(DiffEngine.Compute(Snap([gone]), Snap([F("a")]), cmdletsFetched: false));
        Assert.Equal(ChangeType.Restored, d.Type);
    }

    [Fact]
    public void 消えた扱いの項目はもう一度削除しない()
    {
        var gone = F("a");
        gone.IsRemoved = true;
        Assert.Empty(DiffEngine.Compute(Snap([gone]), Snap([]), cmdletsFetched: false));
    }

    [Fact]
    public void パラメーターの追加_削除_変更()
    {
        var cur = Snap([], [C("Set-SPOTenant", "A", "B", "C")]);
        var next = C("Set-SPOTenant", "A", "C", "D");
        next.Parameters[1].Description = "changed";
        var d = Assert.Single(DiffEngine.Compute(cur, Snap([], [next]), featuresFetched: false));
        Assert.Equal(ChangeType.Changed, d.Type);
        Assert.Contains(d.Fields, f => f.Field == "param+D");
        Assert.Contains(d.Fields, f => f.Field == "param-B");
        Assert.Contains(d.Fields, f => f.Field == "param~C");
        Assert.DoesNotContain(d.Fields, f => f.Field == "param~A");
    }

    [Fact]
    public void モジュール一覧が取れなければコマンドレットは比べない()
    {
        var cur = Snap([], [C("Get-SPOSite")]);
        var next = Snap([], []);
        next.CompleteSources = [];
        Assert.Empty(DiffEngine.Compute(cur, next, featuresFetched: false));
    }

    [Fact]
    public void 機能を取らなかったときは機能を比べない() =>
        Assert.Empty(DiffEngine.Compute(Snap([F("a")]), Snap([]), featuresFetched: false));
}
