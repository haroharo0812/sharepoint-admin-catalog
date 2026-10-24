using SpoCatalog.Core.Data;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

namespace SpoCatalog.App;

/// <summary>
/// 画面撮影用のデモ DB を作る (--shots --demo のときだけ。通常の DB には触らない)。
/// 同梱の控えから「一部の記事の最後の節・一部のパラメーター・一部の日本語タイトルが無い」古い状態を作って取り込み、
/// 実際の MS Learn から取得し直す。こうすると差分の確認画面に出る「後」の値はすべて Learn の実際の内容になる。
/// </summary>
internal static class DemoBuilder
{
    public static readonly string[] Truncated =
    [
        "https://learn.microsoft.com/en-us/sharepoint/restricted-access-control",
        "https://learn.microsoft.com/en-us/sharepoint/block-download-from-sites",
        "https://learn.microsoft.com/en-us/sharepoint/inactive-site-policy",
        "https://learn.microsoft.com/en-us/sharepoint/site-ownership-policy",
        "https://learn.microsoft.com/en-us/sharepoint/change-history-report",
    ];

    public static readonly string[] Missing =
    [
        "https://learn.microsoft.com/en-us/sharepoint/restricted-content-discovery",
        "https://learn.microsoft.com/en-us/sharepoint/site-access-review",
        "https://learn.microsoft.com/en-us/sharepoint/ai-insights",
    ];

    public static readonly string[] NoJapaneseTitle =
    [
        "https://learn.microsoft.com/en-us/sharepoint/manage-sites-in-new-admin-center",
        "https://learn.microsoft.com/en-us/sharepoint/sharepoint-admin-role",
    ];

    public static async Task BuildAsync(AppState state, Action<string> report)
    {
        var seed = Json.ReadSeed() ?? throw new InvalidOperationException("同梱の控えがありません。");
        seed.Features.RemoveAll(f => Missing.Contains(f.Key));
        foreach (var f in seed.Features.Where(f => Truncated.Contains(f.Key)))
        {
            var lines = f.BodyEn.Split('\n').ToList();
            var last = lines.FindLastIndex(l => l.StartsWith("## ", StringComparison.Ordinal));
            if (last > 0) lines = lines[..last];
            f.BodyEn = string.Join("\n", lines);
            f.BodyHash = FeatureAnalyzer.Hash(f.BodyEn);
            f.SectionsEn = lines.Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l[3..]).ToList();
            f.Cmdlets = FeatureAnalyzer.Cmdlets(f.BodyEn);
        }

        foreach (var f in seed.Features.Where(f => NoJapaneseTitle.Contains(f.Key))) f.TitleJa = "";
        foreach (var (name, drop) in new[] { ("Set-SPOTenant", 3), ("Set-SPOSite", 2) })
        {
            var c = seed.Cmdlets.FirstOrDefault(x => x.Name == name);
            if (c is not null && c.Parameters.Count > drop) c.Parameters.RemoveRange(c.Parameters.Count - drop, drop);
        }

        report("デモ: 古い状態の定義を取り込んでいます…");
        state.Sync.ImportSnapshot(seed, VersionKind.Seed, "デモ用: 同梱の控えから一部の記事の最後の節などを除いた古い状態", "デモ");

        // 確認済み・利用中にしておくと、Learn で変わったときに「要再確認」になる様子を見せられる
        var user = "デモ";
        var sam = seed.Features.Where(f => f.CategoryEn.Contains("SharePoint Advanced Management")).Take(24).ToList();
        foreach (var (f, i) in sam.Select((f, i) => (f, i)))
        {
            state.Repo.SaveNote(new AdminNote
            {
                Kind = ItemKind.Feature,
                Key = f.Key,
                Status = i % 3 == 0 ? NoteStatus.InUse : NoteStatus.Reviewed,
                Importance = i % 4 == 0 ? Importance.High : Importance.Normal,
                Memo = i % 3 == 0 ? "情報システム部門で利用中。設定変更は変更管理票で申請。" : "内容を確認済み。",
            }, user);
        }

        foreach (var key in Truncated)
        {
            state.Repo.SaveNote(new AdminNote
            {
                Kind = ItemKind.Feature,
                Key = key,
                Status = NoteStatus.InUse,
                Importance = Importance.High,
                Memo = "全社で有効化済み。四半期ごとに Learn の更新を確認する。",
                OwnSetting = key.EndsWith("restricted-access-control") ? "Set-SPOTenant -EnableRestrictedAccessControl $true (2026-04 有効化)" : "",
            }, user);
        }

        state.Repo.SaveNote(new AdminNote
        {
            Kind = ItemKind.Cmdlet,
            Key = "Set-SPOTenant",
            Status = NoteStatus.InUse,
            Importance = Importance.High,
            Memo = "テナント設定の変更はこのコマンドレットで行う。実行前に Get-SPOTenant の結果を保存する。",
        }, user);

        report("デモ: MS Learn から最新を取得しています (1〜3 分)…");
        var progress = new Progress<FetchProgress>(p => report($"デモ: {p.Stage} {p.Done}/{p.Total}"));
        await state.Sync.FetchAsync(new FetchOptions(), progress, CancellationToken.None, user);
    }
}
