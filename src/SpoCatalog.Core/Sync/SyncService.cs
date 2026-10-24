using SpoCatalog.Core.Data;
using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;

namespace SpoCatalog.Core.Sync;

/// <summary>取得 1 回の結果のまとめ。</summary>
public sealed record SyncSummary(int RunId, RunStatus Status, int Added, int Changed, int Removed, int Restored, int Minor, int MetaOnly, int FetchFailed,
    int Tried, int Failed, IReadOnlyList<string> SourceErrors)
{
    public int Definitional => Added + Changed + Removed + Restored;

    public string Describe() =>
        Status == RunStatus.NoChange
            ? $"変化なし (取得 {Tried} ページ・失敗 {Failed})"
            : $"追加 {Added}・変更 {Changed} (うち軽微 {Minor})・削除 {Removed}・復活 {Restored}・取得失敗 {FetchFailed} (取得 {Tried} ページ・失敗 {Failed})";
}

/// <summary>
/// 定義の手動更新の流れ: MS Learn から取得 → 現在値と比べて差分を DB に保存 (確認待ち) → 管理者が選んで反映 → 新しい版。
/// 自動では反映しない。反映するまで現在値は変わらない。
/// </summary>
public sealed class SyncService(CatalogRepository repo, ILearnClient client)
{
    public static string CurrentUser => $@"{Environment.UserDomainName}\{Environment.UserName}";

    /// <summary>Learn から取って差分を確認待ちにする。</summary>
    public async Task<SyncSummary> FetchAsync(FetchOptions options, IProgress<FetchProgress>? progress, CancellationToken cancel, string? user = null)
    {
        var runId = repo.CreateRun(options, user ?? CurrentUser);
        try
        {
            var sources = repo.GetSources();
            var current = repo.LoadCurrent();
            var result = await new LearnFetcher(client).FetchAsync(sources, options, progress, cancel, current);
            progress?.Report(new FetchProgress("現在の定義と比べています", 0, 1));
            var diffs = DiffEngine.Compute(current, result.Snapshot, options.Features, options.Cmdlets);
            if (result.Snapshot.Features.Count == 0 && result.Snapshot.Cmdlets.Count == 0 && result.SourceErrors.Count > 0)
            {
                var message = "MS Learn から何も取れませんでした。\n" + string.Join("\n", result.SourceErrors);
                repo.FailRun(runId, RunStatus.Failed, message);
                return Summarize(runId, RunStatus.Failed, diffs, result);
            }

            progress?.Report(new FetchProgress("差分を保存しています", 0, 1));
            var status = repo.SaveFetched(runId, result, diffs);
            return Summarize(runId, status, diffs, result);
        }
        catch (OperationCanceledException)
        {
            repo.FailRun(runId, RunStatus.Cancelled, "取得を中断しました。");
            throw;
        }
        catch (Exception ex)
        {
            repo.FailRun(runId, RunStatus.Failed, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// 控え (同梱の初期データや書き出したファイル) を取り込む。取得と同じく差分を作り、全部を選んで反映する。
    /// </summary>
    public VersionInfo? ImportSnapshot(Snapshot snapshot, VersionKind kind, string comment, string? user = null)
    {
        user ??= CurrentUser;
        var runId = repo.CreateRun(new FetchOptions { Japanese = snapshot.IncludesJapanese }, user);
        var current = repo.LoadCurrent();
        var diffs = DiffEngine.Compute(current, snapshot);
        var result = new FetchResult { Snapshot = snapshot };
        var status = repo.SaveFetched(runId, result, diffs);
        if (status == RunStatus.NoChange) return null;
        return repo.ApplyRun(runId, comment, user, kind);
    }

    /// <summary>DB が空なら同梱の控えを取り込む。取り込んだら true。</summary>
    public bool SeedIfEmpty()
    {
        var (features, cmdlets) = repo.CountCurrent();
        if (features > 0 || cmdlets > 0 || repo.GetVersions().Count > 0) return false;
        var seed = Json.ReadSeed();
        if (seed is null) return false;
        ImportSnapshot(seed, VersionKind.Seed, $"同梱の控え ({seed.TakenAt} に MS Learn から取得) を初回に取り込み", "SpoCatalog");
        return true;
    }

    private static SyncSummary Summarize(int runId, RunStatus status, IReadOnlyList<ItemDiff> diffs, FetchResult result) => new(
        runId, status,
        diffs.Count(d => d.Type == ChangeType.Added),
        diffs.Count(d => d.Type == ChangeType.Changed),
        diffs.Count(d => d.Type == ChangeType.Removed),
        diffs.Count(d => d.Type == ChangeType.Restored),
        diffs.Count(d => d.IsMinor),
        diffs.Count(d => d.Type == ChangeType.MetaOnly),
        diffs.Count(d => d.Type == ChangeType.FetchFailed),
        result.Tried, result.Failed, result.SourceErrors);
}
