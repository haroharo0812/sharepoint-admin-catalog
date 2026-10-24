using SpoCatalog.Core.Data;
using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;
using static SpoCatalog.Tests.LearnPages;

namespace SpoCatalog.Tests;

/// <summary>
/// 試験ごとに (localdb)\SpoCatalog に使い捨てのデータベースを作り、終わったら消す。
/// 接続先は環境変数 SPOCATALOG_TEST_SERVER で変えられる (例: .\SQLEXPRESS)。
/// </summary>
public sealed class TestDb : IDisposable
{
    public TestDb()
    {
        var server = Environment.GetEnvironmentVariable("SPOCATALOG_TEST_SERVER") ?? $@"(localdb)\{LocalDb.InstanceName}";
        var cs = $"Server={server};Database=SpoCatalog_Test_{Guid.NewGuid():N};Integrated Security=true;TrustServerCertificate=true;Connect Timeout=60";
        LocalDb.EnsureInstance(cs);
        Repo = new CatalogRepository(cs);
        Repo.EnsureCreated();
    }

    public CatalogRepository Repo { get; }

    public void Dispose() => Repo.DropDatabase();
}

/// <summary>DB に試験用の取得元 (FakeLearn の URL) を入れたうえで、取得 → 反映の流れを通す。</summary>
public sealed class SyncFlowTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly FakeLearn _learn = Small();
    private readonly SyncService _sync;

    public SyncFlowTests()
    {
        foreach (var s in _db.Repo.GetSources()) _db.Repo.DeleteSource(s.Id);
        foreach (var s in Sources()) _db.Repo.SaveSource(new SourceDef { Name = s.Name, Kind = s.Kind, Url = s.Url, SortOrder = s.SortOrder });
        _sync = new SyncService(_db.Repo, _learn);
    }

    public void Dispose() => _db.Dispose();

    private Task<SyncSummary> Fetch(FetchOptions? o = null) => _sync.FetchAsync(o ?? new FetchOptions(), null, CancellationToken.None, "tester");

    private VersionInfo? ApplyPending(string comment = "test") =>
        _db.Repo.ApplyRun(_db.Repo.GetPendingRun()!.RunId, comment, "tester");

    [Fact]
    public async Task 初回の取得は全部が追加で_反映すると版1になる()
    {
        var s = await Fetch();
        Assert.Equal(RunStatus.Review, s.Status);
        Assert.Equal(3 + 2, s.Added);
        Assert.Empty(s.SourceErrors);
        var (f0, c0) = _db.Repo.CountCurrent();
        Assert.Equal((0, 0), (f0, c0));   // 取得しただけでは現在値は変わらない

        var v = ApplyPending("初回");
        Assert.NotNull(v);
        Assert.Equal(1, v!.VersionNo);
        Assert.Equal(5, v.Added);
        Assert.Equal((3, 2), _db.Repo.CountCurrent());

        var sharing = _db.Repo.GetFeature(Base + "turn-external-sharing-on-or-off")!;
        Assert.Equal("Manage sharing settings", sharing.TitleEn);
        Assert.Equal("共有設定を管理する", sharing.TitleJa);
        Assert.Equal("SharePoint > Sharing", sharing.CategoryEn);
        Assert.Equal("SharePoint (日本語) > 共有", sharing.CategoryJa);
        Assert.Equal(["Change the organization-level settings", "Guests"], sharing.SectionsEn);
        Assert.Equal(["Set-SPOTenant"], sharing.Cmdlets);
        Assert.Contains("PowerShell", sharing.Tags);

        var intro = _db.Repo.GetFeature(Base + "introduction")!;
        Assert.Equal("SharePoint (日本語)", intro.TitleJa); // 日本語の記事は無いが目次の名前は入る
        Assert.Equal("", intro.BodyJa);

        var tenant = _db.Repo.GetCmdlet("Set-SPOTenant")!;
        Assert.Equal(2, tenant.Parameters.Count);
        Assert.Equal("SharingCapabilities", tenant.Parameters[0].Type);

        var history = _db.Repo.GetHistoryForVersion(v.VersionId);
        Assert.Equal(5, history.Count);
        Assert.All(history, h => Assert.Equal("Added", h.ChangeType));
        Assert.Equal(RunStatus.Applied, _db.Repo.GetRuns()[0].Status);
    }

    [Fact]
    public async Task 二回目に変化が無ければ変化なしで版は増えない()
    {
        await Fetch();
        ApplyPending();
        var s = await Fetch();
        Assert.Equal(RunStatus.NoChange, s.Status);
        Assert.Single(_db.Repo.GetVersions());
        Assert.Null(_db.Repo.GetPendingRun());
    }

    [Fact]
    public async Task 記事の変更_追加_削除を選んで反映し履歴に前後が残る()
    {
        await Fetch();
        ApplyPending();

        _learn.Set(Base + "anyone-links", Article("Anyone links", "Best practices for Anyone links.", "2026-10-20",
            ("Set an expiration date", "Expiration can be 0 to 730 days."), ("New section", "Brand new content.")));
        _learn.Set(TocUrl, Toc(new TocItem("SharePoint", "introduction",
            new TocItem("Sharing", null,
                new TocItem("Anyone links", "anyone-links"),
                new TocItem("New feature", "new-feature")))));
        _learn.Set(Base + "new-feature", Article("New feature", "Something new.", "2026-10-21", ("How", "Use it.")));

        var s = await Fetch();
        Assert.Equal(1, s.Added);
        Assert.Equal(1, s.Removed);
        Assert.True(s.Changed >= 1);
        var run = _db.Repo.GetPendingRun()!;
        var staged = _db.Repo.GetStaged(run.RunId);
        var changed = staged.Single(r => r.Diff.Key == Base + "anyone-links" && r.Diff.Type == ChangeType.Changed);
        Assert.Contains(changed.Diff.Fields, f => f.Field == "BodyEn");
        Assert.Contains(changed.Diff.Fields, f => f.Field == "MsDate" && f.Before == "2026-08-15" && f.After == "2026-10-20");
        Assert.Contains(changed.Diff.Fields, f => f.Field == "SectionsEn");

        // 追加だけは反映しない
        var added = staged.Single(r => r.Diff.Type == ChangeType.Added);
        _db.Repo.SetSelected(added.StagedId, false);
        var v = _db.Repo.ApplyRun(run.RunId, "選んで反映", "tester")!;
        Assert.Equal(2, v.VersionNo);
        Assert.Equal(0, v.Added);
        Assert.Equal(1, v.Removed);

        Assert.Null(_db.Repo.GetFeature(Base + "new-feature"));
        var removed = _db.Repo.GetFeature(Base + "turn-external-sharing-on-or-off")!;
        Assert.True(removed.IsRemoved);
        var anyone = _db.Repo.GetFeature(Base + "anyone-links")!;
        Assert.Equal("2026-10-20", anyone.MsDate);
        Assert.Contains("New section", anyone.SectionsEn);

        var h = _db.Repo.GetHistoryForItem(ItemKind.Feature, Base + "anyone-links", includeBodies: true);
        Assert.Equal([2, 1], h.Select(x => x.VersionNo));
        var before = Json.Deserialize<FeatureDef>(h[0].BeforeJson!);
        var after = Json.Deserialize<FeatureDef>(h[0].AfterJson!);
        Assert.Equal("2026-08-15", before.MsDate);
        Assert.Equal("2026-10-20", after.MsDate);
        Assert.Equal("選んで反映", _db.Repo.GetVersions()[0].Comment);
    }

    [Fact]
    public async Task 消えた項目が戻れば復活になる()
    {
        await Fetch();
        ApplyPending();
        var fullToc = _learn.Pages[TocUrl];
        _learn.Set(TocUrl, Toc(new TocItem("SharePoint", "introduction")));
        await Fetch();
        ApplyPending();
        Assert.True(_db.Repo.GetFeature(Base + "anyone-links")!.IsRemoved);

        _learn.Set(TocUrl, fullToc);
        var s = await Fetch();
        Assert.Equal(2, s.Restored);
        ApplyPending();
        Assert.False(_db.Repo.GetFeature(Base + "anyone-links")!.IsRemoved);
    }

    [Fact]
    public async Task 目次が取れないときは削除にせず_何も取れなければ失敗()
    {
        await Fetch();
        ApplyPending();
        _learn.Errors[TocUrl] = 503;
        var s = await Fetch(new FetchOptions { Cmdlets = false });
        Assert.Equal(RunStatus.Failed, s.Status);
        Assert.Contains(s.SourceErrors, e => e.Contains("目次を取れませんでした"));
        Assert.Equal((3, 2), _db.Repo.CountCurrent());

        // 機能は取れずコマンドレットは取れた → 機能は比べない
        var s2 = await Fetch();
        Assert.Equal(0, s2.Removed);
        Assert.Equal(RunStatus.NoChange, s2.Status);
    }

    [Fact]
    public async Task ページが取れないときは現在値を残し反映の対象にしない()
    {
        await Fetch();
        ApplyPending();
        _learn.Errors[Base + "anyone-links"] = 500;
        var s = await Fetch();
        Assert.Equal(1, s.FetchFailed);
        Assert.Equal(RunStatus.NoChange, s.Status);
        Assert.Equal("2026-08-15", _db.Repo.GetFeature(Base + "anyone-links")!.MsDate);
    }

    [Fact]
    public async Task 日本語版は英語版が変わった記事だけ取る()
    {
        await Fetch();
        ApplyPending();
        _learn.Requested.Clear();
        await Fetch();
        Assert.DoesNotContain(_learn.Requested, u => u.StartsWith(BaseJa) && u != TocUrlJa);
        Assert.Contains(_learn.Requested, u => u == TocUrlJa);

        _learn.Requested.Clear();
        await Fetch(new FetchOptions { JapaneseOnlyChanged = false });
        Assert.Contains(_learn.Requested, u => u == BaseJa + "turn-external-sharing-on-or-off");
    }

    [Fact]
    public async Task 日本語のタイトルが空の記事は日本語版を取り直す()
    {
        await Fetch();
        ApplyPending();
        var key = Base + "turn-external-sharing-on-or-off";
        _db.Repo.SaveManualEdit(key, new Dictionary<string, string> { ["TitleJa"] = "" }, "", ["TitleJa"], "空にする", "tester");
        _learn.Requested.Clear();
        var s = await Fetch();
        Assert.Contains(_learn.Requested, u => u == BaseJa + "turn-external-sharing-on-or-off");
        Assert.Equal(1, s.Minor);
    }

    [Fact]
    public async Task 日本語訳だけの変化は軽微で_利用中の印は付けない()
    {
        await Fetch();
        ApplyPending();
        var key = Base + "turn-external-sharing-on-or-off";
        _db.Repo.SaveNote(new AdminNote { Kind = ItemKind.Feature, Key = key, Status = NoteStatus.InUse, Memo = "全社で利用" }, "tester");
        _learn.Set(BaseJa + "turn-external-sharing-on-or-off", Article("共有の設定を管理する", "共有の変え方を説明します。", "2026-09-01", "ja-jp", "日本語の導入。",
            ("組織レベルの設定を変更する", "PowerShell で Set-SPOTenant を実行します。"), ("ゲスト", "ゲストはサインインが必要です。")));
        var s = await Fetch(new FetchOptions { JapaneseOnlyChanged = false });
        Assert.Equal(1, s.Minor);
        ApplyPending();
        Assert.Equal("共有の設定を管理する", _db.Repo.GetFeature(key)!.TitleJa);
        Assert.False(_db.Repo.GetNotes()[(ItemKind.Feature, key)].NeedsRecheck);
    }

    [Fact]
    public async Task 確認済みの項目が変わると要再確認になり_見直して保存すると外れる()
    {
        await Fetch();
        ApplyPending();
        var key = Base + "anyone-links";
        _db.Repo.SaveNote(new AdminNote { Kind = ItemKind.Feature, Key = key, Status = NoteStatus.Reviewed }, "tester");
        _db.Repo.SaveNote(new AdminNote { Kind = ItemKind.Feature, Key = Base + "introduction", Status = NoteStatus.Unreviewed, Memo = "未確認のまま" }, "tester");
        _learn.Set(Base + "anyone-links", Article("Anyone links", "Changed description.", "2026-10-20", ("Set an expiration date", "Changed.")));
        _learn.Set(Base + "introduction", Article("Introduction", "Changed intro.", "2026-10-20", ("Overview", "Changed.")));
        await Fetch();
        ApplyPending();

        var notes = _db.Repo.GetNotes();
        var note = notes[(ItemKind.Feature, key)];
        Assert.True(note.NeedsRecheck);
        Assert.StartsWith("版 2:", note.RecheckReason);
        Assert.Contains("説明 (英語)", note.RecheckReason);
        Assert.False(notes[(ItemKind.Feature, Base + "introduction")].NeedsRecheck);

        note.NeedsRecheck = false;
        var saved = _db.Repo.SaveNote(note, "tester");
        Assert.False(saved.NeedsRecheck);
        Assert.Equal("", saved.RecheckReason);
        Assert.NotNull(saved.ConfirmedAt);
        Assert.Equal(2, _db.Repo.GetNoteHistory(ItemKind.Feature, key).Count);
    }

    [Fact]
    public async Task 手で直した欄は次の取得で上書きされず_印を外すと戻る()
    {
        await Fetch();
        ApplyPending();
        var key = Base + "turn-external-sharing-on-or-off";
        var v = _db.Repo.SaveManualEdit(key, new Dictionary<string, string> { ["TitleJa"] = "外部共有の設定 (自社用語)" }, "自社では「社外共有」と呼ぶ", [], "用語をそろえる", "tester")!;
        Assert.Equal(VersionKind.ManualEdit, v.Kind);
        var f = _db.Repo.GetFeature(key)!;
        Assert.Equal(["TitleJa"], f.ManualFields);
        Assert.Equal("自社では「社外共有」と呼ぶ", f.AdminSummary);

        // 英語の本文が変わっても、手で直したタイトルと補足は残る
        _learn.Set(Base + "turn-external-sharing-on-or-off", Article("Manage sharing settings", "Changed.", "2026-10-22", ("Guests", "Guests must sign in.")));
        await Fetch(new FetchOptions { JapaneseOnlyChanged = false });
        ApplyPending();
        f = _db.Repo.GetFeature(key)!;
        Assert.Equal("外部共有の設定 (自社用語)", f.TitleJa);
        Assert.Equal("自社では「社外共有」と呼ぶ", f.AdminSummary);
        Assert.Equal("Changed.", f.DescriptionEn);

        // 印を外すと次の取得で Learn の訳に戻る
        _db.Repo.SaveManualEdit(key, new Dictionary<string, string>(), f.AdminSummary, ["TitleJa"], "Learn に合わせる", "tester");
        var s = await Fetch(new FetchOptions { JapaneseOnlyChanged = false });
        Assert.Equal(1, s.Minor);
        ApplyPending();
        Assert.Equal("共有設定を管理する", _db.Repo.GetFeature(key)!.TitleJa);
    }

    [Fact]
    public async Task 取得から反映までの間に手で直しても消えない()
    {
        await Fetch();
        ApplyPending();
        var key = Base + "anyone-links";
        _learn.Set(Base + "anyone-links", Article("Anyone links", "Changed.", "2026-10-20", ("Set an expiration date", "Changed.")));
        await Fetch();
        _db.Repo.SaveManualEdit(key, new Dictionary<string, string> { ["CategoryJa"] = "共有 > Anyone" }, "取得後に書いた補足", [], "間に編集", "tester");
        ApplyPending();
        var f = _db.Repo.GetFeature(key)!;
        Assert.Equal("Changed.", f.DescriptionEn);
        Assert.Equal("共有 > Anyone", f.CategoryJa);
        Assert.Equal("取得後に書いた補足", f.AdminSummary);
    }

    [Fact]
    public async Task 前の値に戻すと戻したことが新しい版になる()
    {
        await Fetch();
        ApplyPending();
        _learn.Set(Base + "anyone-links", Article("Anyone links", "Changed.", "2026-10-20", ("Set an expiration date", "Changed.")));
        await Fetch();
        ApplyPending();
        var key = Base + "anyone-links";
        var h = _db.Repo.GetHistoryForItem(ItemKind.Feature, key)[0];
        var v = _db.Repo.Revert(h.HistoryId, "誤反映の取り消し", "tester");
        Assert.Equal(3, v.VersionNo);
        Assert.Equal(VersionKind.Revert, v.Kind);
        Assert.Equal("2026-08-15", _db.Repo.GetFeature(key)!.MsDate);
        Assert.Equal(3, _db.Repo.GetHistoryForItem(ItemKind.Feature, key).Count);

        // 追加を取り消すと消えた扱い
        var added = _db.Repo.GetHistoryForItem(ItemKind.Cmdlet, "Get-SPOTenant").Single();
        _db.Repo.Revert(added.HistoryId, "追加の取り消し", "tester");
        Assert.True(_db.Repo.GetCmdlet("Get-SPOTenant")!.IsRemoved);
    }

    [Fact]
    public async Task 新しく取得すると確認待ちの古い取得は閉じられ反映できない()
    {
        await Fetch();
        var first = _db.Repo.GetPendingRun()!.RunId;
        await Fetch();
        Assert.Equal(RunStatus.Superseded, _db.Repo.GetRun(first)!.Status);
        Assert.Throws<InvalidOperationException>(() => _db.Repo.ApplyRun(first, "", "tester"));
    }

    [Fact]
    public async Task 破棄すると定義は変わらず記録が残る()
    {
        await Fetch();
        var run = _db.Repo.GetPendingRun()!.RunId;
        _db.Repo.DiscardRun(run, "tester");
        Assert.Equal(RunStatus.Discarded, _db.Repo.GetRun(run)!.Status);
        Assert.Equal((0, 0), _db.Repo.CountCurrent());
        Assert.NotEmpty(_db.Repo.GetFetchLog(run));
        Assert.NotEmpty(_db.Repo.GetStaged(run));
    }

    [Fact]
    public async Task コマンドレットのパラメーターの追加を反映する()
    {
        await Fetch();
        ApplyPending();
        _learn.Set(CmdletUrl("Set-SPOTenant"), Cmdlet("Set-SPOTenant", "Sets tenant settings.",
            ("SharingCapability", "SharingCapabilities", false, "Determines what level of sharing is available."),
            ("RequireAnonymousLinksExpireInDays", "Int32", false, "Specifies all anonymous links expire after the number of days."),
            ("NewSetting", "Boolean", false, "A new tenant setting.")));
        var s = await Fetch(new FetchOptions { Features = false });
        Assert.Equal(1, s.Changed);
        ApplyPending();
        Assert.Equal(3, _db.Repo.GetCmdlet("Set-SPOTenant")!.Parameters.Count);
        var h = _db.Repo.GetHistoryForItem(ItemKind.Cmdlet, "Set-SPOTenant")[0];
        Assert.Contains(h.Fields, f => f.Field == "param+NewSetting");
    }

    [Fact]
    public async Task 付随情報だけの変化は版を作らずに書き換える()
    {
        await Fetch();
        ApplyPending();
        var html = _learn.Pages[Base + "anyone-links"].Replace("2026-08-15T08:00:00Z", "2026-10-01T08:00:00Z");
        _learn.Set(Base + "anyone-links", html);
        var s = await Fetch();
        Assert.Equal(1, s.MetaOnly);
        Assert.Equal(RunStatus.Review, s.Status);
        Assert.Null(ApplyPending());
        Assert.Single(_db.Repo.GetVersions());
        Assert.Equal("2026-10-01", _db.Repo.GetFeature(Base + "anyone-links")!.UpdatedAt);
    }
}

public sealed class RepositoryTests : IDisposable
{
    private readonly TestDb _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public void テーブルの作成は何度でも流せて_初期の取得元が入る()
    {
        _db.Repo.EnsureCreated();
        _db.Repo.EnsureCreated();
        var sources = _db.Repo.GetSources();
        Assert.Equal(CatalogRepository.DefaultSources.Count, sources.Count);
        Assert.Contains(sources, s => s.Url == "https://learn.microsoft.com/en-us/sharepoint/toc.json");
        Assert.Single(sources, s => s.Kind == SourceKind.Module);
    }

    [Fact]
    public void 取得元は_learn_microsoft_com_だけ()
    {
        Assert.Throws<ArgumentException>(() => _db.Repo.SaveSource(new SourceDef { Name = "x", Url = "https://example.com/toc.json" }));
        var s = new SourceDef { Name = "Viva", Url = "https://learn.microsoft.com/en-us/viva/toc.json", SortOrder = 7 };
        _db.Repo.SaveSource(s);
        s.Enabled = false;
        _db.Repo.SaveSource(s);
        Assert.False(_db.Repo.GetSources().Single(x => x.Name == "Viva").Enabled);
        _db.Repo.DeleteSource(s.Id);
        Assert.DoesNotContain(_db.Repo.GetSources(), x => x.Name == "Viva");
    }

    /// <summary>LocalDB のインスタンスを作り直したときと同じ状態 (登録だけ消えてファイルが残る) にする。残ったファイルのパスを返す。</summary>
    private (string Mdf, string Ldf) Detach()
    {
        var b = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_db.Repo.ConnectionString);
        var name = b.InitialCatalog;
        b.InitialCatalog = "master";
        Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
        using var c = new Microsoft.Data.SqlClient.SqlConnection(b.ConnectionString);
        c.Open();
        string Path1(int type)
        {
            using var q = c.CreateCommand();
            q.CommandText = $"SELECT physical_name FROM sys.master_files WHERE database_id = DB_ID(N'{name}') AND type = {type}";
            return (string)q.ExecuteScalar()!;
        }

        var files = (Path1(0), Path1(1));
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; EXEC sp_detach_db N'{name}';";
        cmd.ExecuteNonQuery();
        Assert.True(File.Exists(files.Item1));
        return files;
    }

    [Fact]
    public void 登録が消えてファイルだけ残っていたら接続し直して続きから使う()
    {
        var sync = new SyncService(_db.Repo, new FakeLearn());
        sync.ImportSnapshot(new Snapshot { Features = [DiffEngineTests.F("a")] }, VersionKind.Import, "前回までの定義", "tester");
        Detach();

        var again = new CatalogRepository(_db.Repo.ConnectionString);
        again.EnsureCreated();
        Assert.Contains("接続し直しました", again.RecoveryMessage);
        Assert.Equal((1, 0), again.CountCurrent());
        Assert.Equal("前回までの定義", Assert.Single(again.GetVersions()).Comment);

        var third = new CatalogRepository(_db.Repo.ConnectionString);
        third.EnsureCreated();
        Assert.Null(third.RecoveryMessage);
    }

    [Fact]
    public void 残ったファイルが壊れていたら退避して作り直す()
    {
        var (mdf, ldf) = Detach();
        File.WriteAllBytes(mdf, new byte[64 * 1024]);
        var again = new CatalogRepository(_db.Repo.ConnectionString);
        try
        {
            again.EnsureCreated();
            Assert.Contains("退避", again.RecoveryMessage);
            Assert.False(File.Exists(mdf) && new FileInfo(mdf).Length == 64 * 1024);
            Assert.Equal((0, 0), again.CountCurrent());
            Assert.Equal(CatalogRepository.DefaultSources.Count, again.GetSources().Count);
        }
        finally
        {
            foreach (var f in Directory.GetFiles(Path.GetDirectoryName(mdf)!, Path.GetFileName(mdf) + ".退避-*")
                         .Concat(Directory.GetFiles(Path.GetDirectoryName(ldf)!, Path.GetFileName(ldf) + ".退避-*")))
                File.Delete(f);
        }
    }

    [Fact]
    public void 同梱の控えを初回に取り込む()
    {
        var sync = new SyncService(_db.Repo, new FakeLearn());
        Assert.True(sync.SeedIfEmpty());
        Assert.False(sync.SeedIfEmpty());
        var (features, cmdlets) = _db.Repo.CountCurrent();
        Assert.True(features > 400, $"機能 {features} 件");
        Assert.True(cmdlets > 250, $"コマンドレット {cmdlets} 個");
        var v = Assert.Single(_db.Repo.GetVersions());
        Assert.Equal(VersionKind.Seed, v.Kind);
        Assert.Equal(features + cmdlets, v.Added);
        var rac = _db.Repo.GetFeature("https://learn.microsoft.com/en-us/sharepoint/restricted-access-control")!;
        Assert.False(string.IsNullOrEmpty(rac.TitleJa));
        Assert.Contains("SharePoint Advanced Management", rac.Tags);
        Assert.True(_db.Repo.GetCmdlet("Set-SPOTenant")!.Parameters.Count > 200);
    }

    [Fact]
    public void 控えの書き出しと取り込みで同じ定義に戻る()
    {
        var sync = new SyncService(_db.Repo, new FakeLearn());
        sync.ImportSnapshot(new Snapshot
        {
            Features = [DiffEngineTests.F("a"), DiffEngineTests.F("b")],
            Cmdlets = [DiffEngineTests.C("Get-SPOSite", "Identity")],
        }, VersionKind.Import, "テスト", "tester");
        var path = Path.Combine(Path.GetTempPath(), $"spocatalog-test-{Guid.NewGuid():N}.json.gz");
        try
        {
            Json.WriteSnapshot(_db.Repo.LoadCurrent(), path);
            var back = Json.ReadSnapshot(path);
            Assert.Equal(2, back.Features.Count);
            Assert.Equal("Identity", back.Cmdlets.Single().Parameters.Single().Name);
            Assert.Null(sync.ImportSnapshot(back, VersionKind.Import, "同じもの", "tester"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
