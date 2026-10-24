using System.Drawing.Imaging;
using SpoCatalog.Core.Data;
using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Model;

namespace SpoCatalog.App;

/// <summary>
/// 画面を順に開いて撮る (--shots)。デモ DB のときだけ、途中で確認待ちの差分を反映して「反映後」の画面も撮る。
/// RichTextBox は DrawToBitmap で描けないので、画面から写し取る。
/// </summary>
internal static class Screenshots
{
    public static async Task RunAsync(MainForm main, AppState state, string dir)
    {
        Directory.CreateDirectory(dir);
        main.WindowState = FormWindowState.Normal;
        main.Bounds = new Rectangle(20, 20, 1600, 960);
        main.TopMost = true;
        var n = 0;

        async Task Shot(string name, Action setup)
        {
            setup();
            await Task.Delay(900);
            Application.DoEvents();
            var b = main.Bounds;
            using var bmp = new Bitmap(b.Width, b.Height);
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
            bmp.Save(Path.Combine(dir, $"{++n:00}_{name}.png"), ImageFormat.Png);
        }

        var demo = state.Repo.ConnectionString.Contains("SpoCatalog_Demo", StringComparison.OrdinalIgnoreCase);
        try
        {
            await Shot("ホーム", () => main.SelectTab(0));
            if (state.PendingRun is not null)
            {
                await Shot("定義の更新_差分の一覧と本文の差分", () =>
                {
                    main.SelectTab(3);
                    main.UpdateView.SelectRow(r => r.Diff.Key.EndsWith("restricted-access-control") && r.Diff.Type == ChangeType.Changed);
                });
                await Shot("定義の更新_新しく載った記事", () => main.UpdateView.SelectRow(r => r.Diff.Type == ChangeType.Added));
                await Shot("定義の更新_パラメーターの追加", () => main.UpdateView.SelectRow(r => r.Diff.Key == "Set-SPOTenant"));
                await Shot("定義の更新_軽微な変化", () => main.UpdateView.SelectRow(r => r.Diff.IsMinor));
            }

            if (demo && state.PendingRun is { } run)
            {
                state.Repo.ApplyRun(run.RunId, "デモ: 2026-10 の定期確認。取得した差分をすべて反映", "デモ");
                state.ReloadAndNotify();
                await Shot("更新履歴_版と変わった項目", () =>
                {
                    main.ShowHistory(state.LatestVersion?.VersionId);
                    main.History.SelectItem(h => h.Key.EndsWith("restricted-access-control"));
                });
                await Shot("更新履歴_取得の記録", () => main.History.ShowRuns());
                await Shot("ホーム_反映後", () => main.SelectTab(0));

                // 画面のボタンと同じ処理で取得する (コマンドレットだけ・約 330 ページ)
                main.SelectTab(3);
                var fetching = main.UpdateView.FetchForShotsAsync(features: false, cmdlets: true, japanese: false);
                await Task.Delay(4000);
                await Shot("定義の更新_取得中", () => { });
                await fetching;
                await Shot("定義の更新_取得後", () => { });
            }

            await Shot("機能カタログ_概要", () =>
            {
                main.ShowFeature("https://learn.microsoft.com/en-us/sharepoint/restricted-access-control");
                main.Catalog.ShowTab(0);
            });
            await Shot("機能カタログ_本文", () => main.Catalog.ShowTab(1));
            await Shot("機能カタログ_変更履歴", () => main.Catalog.ShowTab(2));
            await Shot("機能カタログ_把握状況", () => main.Catalog.ShowTab(3));
            await Shot("機能カタログ_検索", () =>
            {
                main.Catalog.ShowTab(0);
                main.Catalog.SearchFor("Anyone 有効期限");
            });
            await Shot("機能カタログ_分野で絞り込み", () =>
            {
                main.Catalog.SearchFor("");
                main.ShowCatalog("SharePoint および OneDrive > 共有");
            });
            await Shot("コマンドレット_概要", () =>
            {
                main.ShowCmdlet("Set-SPOTenant");
                main.Cmdlets.ShowTab(0);
            });
            await Shot("コマンドレット_パラメーター", () => main.Cmdlets.ShowTab(1));
            await Shot("コマンドレット_出てくる機能", () => main.Cmdlets.ShowTab(2));
            await Shot("取得元と設定", () => main.SelectTab(5));
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(dir, "error.txt"), ex.ToString());
        }

        main.Close();
    }
}
