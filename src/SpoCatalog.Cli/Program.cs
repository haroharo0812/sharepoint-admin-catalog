using System.Text;
using SpoCatalog.Core.Data;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

// SharePoint 管理者 機能カタログ のコマンドライン版。画面版と同じ DB を使う。
//   spocatalog-cli status                      … 定義の件数・最新の版・確認待ちの取得
//   spocatalog-cli fetch [--no-ja | --ja-all] [--features-only|--cmdlets-only] [--parallel N]
//                                              … --ja-all は英語版が変わっていない記事の日本語版も取り直す
//                                              … MS Learn から取得して差分を確認待ちにする (反映はしない)
//   spocatalog-cli apply <RunId> [--comment 文]  … 確認待ちの差分 (既定で選ばれたもの) を反映して新しい版を作る
//   spocatalog-cli discard <RunId>             … 確認待ちの差分を破棄
//   spocatalog-cli export-snapshot <path> [--from-db]
//                                              … MS Learn から取って (または DB の現在値を) 控えのファイルに書き出す
//   spocatalog-cli import-snapshot <path>      … 控えのファイルを取り込んで新しい版にする
//   spocatalog-cli parse-page <html>           … 保存した Learn のページをどう読むかを表示 (ページの形が変わったときの確認用)
// 共通: --connection "接続文字列"
// 終了コード: 0 = 正常 (変化なしを含む) / 2 = 確認待ちの差分あり / 1 = 失敗
Console.OutputEncoding = Encoding.UTF8;
var argList = args.ToList();
string? Option(string name)
{
    var i = argList.IndexOf(name);
    if (i < 0 || i + 1 >= argList.Count) return null;
    var v = argList[i + 1];
    argList.RemoveRange(i, 2);
    return v;
}

bool Flag(string name) => argList.Remove(name);

try
{
    var connection = LocalDb.Resolve(Option("--connection"), AppContext.BaseDirectory);
    var command = argList.Count > 0 ? argList[0] : "status";

    if (command == "parse-page")
    {
        // 保存した Learn のページ (HTML) をこのプログラムがどう読むかを見る (ページの形が変わったときの確認用)
        var file = argList.ElementAtOrDefault(1) ?? throw new ArgumentException("HTML ファイルを指定してください。");
        var page = LearnHtml.Parse(File.ReadAllText(file));
        Console.WriteLine($"タイトル: {page.Title}");
        Console.WriteLine($"説明: {page.Description}");
        Console.WriteLine($"ms.date: {page.MsDate} / updated_at: {page.UpdatedAt} / 種類: {page.Topic}");
        Console.WriteLine("見出し: " + string.Join(" | ", page.Sections));
        Console.WriteLine($"本文 {page.Lines.Count} 行 (先頭 12 行と末尾 4 行):");
        foreach (var l in page.Lines.Take(12)) Console.WriteLine("  " + l);
        Console.WriteLine("  …");
        foreach (var l in page.Lines.TakeLast(4)) Console.WriteLine("  " + l);
        return 0;
    }

    if (command == "export-snapshot" && !argList.Contains("--from-db"))
    {
        // DB を使わずに Learn から取って書き出す (同梱の控えを作るとき)
        var path = argList.ElementAtOrDefault(1) ?? throw new ArgumentException("書き出し先のパスを指定してください。");
        using var http = new HttpLearnClient();
        var options = ParseOptions();
        var result = await new LearnFetcher(http).FetchAsync(CatalogRepository.DefaultSources, options, ConsoleProgress(), CancellationToken.None);
        Json.WriteSnapshot(result.Snapshot, path);
        Console.WriteLine($"書き出しました: {path}");
        Console.WriteLine($"機能 {result.Snapshot.Features.Count} 件・コマンドレット {result.Snapshot.Cmdlets.Count} 件・取得 {result.Tried} ページ (失敗 {result.Failed})・目次の外部リンク {result.SkippedExternal} 件は対象外");
        foreach (var e in result.SourceErrors) Console.WriteLine("  ! " + e);
        foreach (var f in result.Log.Where(l => l.Error is not null)) Console.WriteLine($"  × {f.Url} {f.Error}");
        return 0;
    }

    LocalDb.EnsureInstance(connection);
    var repo = new CatalogRepository(connection);
    repo.EnsureCreated();
    if (repo.RecoveryMessage is { } recovered) Console.WriteLine(recovered);
    using var client = new HttpLearnClient();
    var sync = new SyncService(repo, client);
    if (sync.SeedIfEmpty()) Console.WriteLine("DB が空だったので同梱の控えを取り込みました。");

    switch (command)
    {
        case "status":
        {
            var (features, cmdlets) = repo.CountCurrent();
            Console.WriteLine($"接続先: {repo.ServerDescription()}");
            Console.WriteLine($"機能 {features} 件・コマンドレット {cmdlets} 件");
            if (repo.GetVersions().FirstOrDefault() is { } v)
                Console.WriteLine($"最新の版: {v.VersionNo} ({v.CreatedAt:yyyy-MM-dd HH:mm} {Labels.Of(v.Kind)} 追加 {v.Added}・変更 {v.Changed}・削除 {v.Removed})");
            if (repo.GetPendingRun() is { } pending)
            {
                Console.WriteLine($"確認待ちの取得: RunId {pending.RunId} ({pending.StartedAt:yyyy-MM-dd HH:mm})");
                return 2;
            }

            return 0;
        }

        case "fetch":
        {
            var summary = await sync.FetchAsync(ParseOptions(), ConsoleProgress(), CancellationToken.None);
            Console.WriteLine();
            Console.WriteLine($"RunId {summary.RunId}: {Labels.Of(summary.Status)} — {summary.Describe()}");
            foreach (var e in summary.SourceErrors) Console.WriteLine("  ! " + e);
            if (summary.Status == RunStatus.Review)
            {
                foreach (var row in repo.GetStaged(summary.RunId, includeBodies: false).Where(r => r.Diff.Type != SpoCatalog.Core.Diff.ChangeType.MetaOnly).Take(60))
                    Console.WriteLine($"  [{Labels.Of(row.Diff.Type)}] {Labels.Of(row.Diff.Kind)} {row.Diff.Name} — {row.Diff.FieldSummary}");
                Console.WriteLine($"反映するには: spocatalog-cli apply {summary.RunId} --comment \"確認した内容\"");
                return 2;
            }

            return summary.Status == RunStatus.Failed ? 1 : 0;
        }

        case "apply":
        {
            var runId = int.Parse(argList.ElementAtOrDefault(1) ?? throw new ArgumentException("RunId を指定してください。"));
            var comment = Option("--comment") ?? "コマンドラインから反映";
            var v = repo.ApplyRun(runId, comment, SyncService.CurrentUser);
            Console.WriteLine(v is null ? "定義の変化は無く、付随情報だけを更新しました。" : $"版 {v.VersionNo} を作りました (追加 {v.Added}・変更 {v.Changed}・削除 {v.Removed})。");
            return 0;
        }

        case "discard":
        {
            var runId = int.Parse(argList.ElementAtOrDefault(1) ?? throw new ArgumentException("RunId を指定してください。"));
            repo.DiscardRun(runId, SyncService.CurrentUser);
            Console.WriteLine($"RunId {runId} を破棄しました。");
            return 0;
        }

        case "export-snapshot":
        {
            var path = argList.ElementAtOrDefault(1) ?? throw new ArgumentException("書き出し先のパスを指定してください。");
            var snap = repo.LoadCurrent();
            snap.Features.RemoveAll(f => f.IsRemoved);
            snap.Cmdlets.RemoveAll(c => c.IsRemoved);
            Json.WriteSnapshot(snap, path);
            Console.WriteLine($"DB の現在値を書き出しました: {path}");
            return 0;
        }

        case "import-snapshot":
        {
            var path = argList.ElementAtOrDefault(1) ?? throw new ArgumentException("取り込むファイルを指定してください。");
            var snap = Json.ReadSnapshot(path);
            var v = sync.ImportSnapshot(snap, VersionKind.Import, Option("--comment") ?? $"控えファイル {Path.GetFileName(path)} を取り込み");
            Console.WriteLine(v is null ? "変化はありませんでした。" : $"版 {v.VersionNo} を作りました (追加 {v.Added}・変更 {v.Changed}・削除 {v.Removed})。");
            return 0;
        }

        default:
            Console.Error.WriteLine("使い方: spocatalog-cli status | fetch | apply <RunId> | discard <RunId> | export-snapshot <path> | import-snapshot <path>");
            return 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("失敗しました: " + ex.Message);
    return 1;
}

FetchOptions ParseOptions()
{
    var o = new FetchOptions
    {
        Japanese = !Flag("--no-ja"),
        JapaneseOnlyChanged = !Flag("--ja-all"),
        Parallel = int.TryParse(Option("--parallel"), out var p) ? p : 4,
        MaxPages = int.TryParse(Option("--max-pages"), out var m) ? m : 0,
    };
    if (Flag("--features-only")) o.Cmdlets = false;
    if (Flag("--cmdlets-only")) o.Features = false;
    return o;
}

IProgress<FetchProgress> ConsoleProgress()
{
    var last = "";
    return new Progress<FetchProgress>(p =>
    {
        var line = p.Total > 1 ? $"{p.Stage} {p.Done}/{p.Total}" : p.Stage;
        if (line == last) return;
        last = line;
        if (p.Total <= 1 || p.Done % 25 == 0 || p.Done == p.Total) Console.WriteLine(line + (p.Last is null ? "" : "  " + p.Last));
    });
}
