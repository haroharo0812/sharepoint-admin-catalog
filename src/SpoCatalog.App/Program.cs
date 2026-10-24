using SpoCatalog.Core.Data;
using SpoCatalog.Core.Learn;

namespace SpoCatalog.App;

// SharePoint 管理者 機能カタログ
//   SpoCatalog.exe                         … 通常起動 (既定の接続先は (localdb)\SpoCatalog の SpoCatalog)
//   SpoCatalog.exe --connection "接続文字列" … 別の SQL Server を使う
//   SpoCatalog.exe --shots <フォルダー> [--demo]
//                                          … 画面を順に撮って PNG で保存して終わる (--demo は撮影用の別 DB を作る)
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var list = args.ToList();
        string? Option(string name)
        {
            var i = list.IndexOf(name);
            return i >= 0 && i + 1 < list.Count ? list[i + 1] : null;
        }

        var shots = Option("--shots");
        var demo = list.Contains("--demo");
        var connection = demo ? LocalDb.DefaultConnectionString("SpoCatalog_Demo") : LocalDb.Resolve(Option("--connection"), AppContext.BaseDirectory);

        using var client = new HttpLearnClient();
        var repo = new CatalogRepository(connection);
        var state = new AppState(repo, client);

        string? error = null;
        using (var splash = new SplashForm())
        {
            async Task Init()
            {
                splash.SetText("SQL Server を準備しています…");
                LocalDb.EnsureInstance(connection);
                if (demo) repo.DropDatabase();
                repo.EnsureCreated();
                if (demo)
                {
                    splash.SetText("撮影用のデモ DB を作っています (MS Learn から取得します)…");
                    await DemoBuilder.BuildAsync(state, splash.SetText);
                }
                else if (state.Sync.SeedIfEmpty())
                {
                    splash.SetText("同梱の定義 (MS Learn の控え) を取り込みました。");
                }

                splash.SetText("定義を読み込んでいます…");
                state.Reload();
            }

            splash.Shown += async (_, _) =>
            {
                try
                {
                    await Task.Run(Init);
                }
                catch (Exception ex)
                {
                    error = ex.GetBaseException().Message;
                }

                splash.Close();
            };
            Application.Run(splash);
        }

        if (error is not null)
        {
            MessageBox.Show(
                "起動できませんでした。\n\n" + error + "\n\n" +
                $"既定では SQL Server Express LocalDB の (localdb)\\{LocalDb.InstanceName} を使います。別の SQL Server を使うときは、環境変数 {LocalDb.EnvVar} か " +
                $"実行ファイルの隣の {LocalDb.FileName} に接続文字列を書いてください。",
                "SharePoint 管理者 機能カタログ", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        if (repo.RecoveryMessage is { } recovered && shots is null)
            MessageBox.Show(recovered, "SharePoint 管理者 機能カタログ", MessageBoxButtons.OK, MessageBoxIcon.Information);

        using var main = new MainForm(state);
        main.BindAll();
        if (shots is not null) main.Shown += async (_, _) => await Screenshots.RunAsync(main, state, shots);
        Application.Run(main);
        return 0;
    }
}

/// <summary>起動中の表示 (DB の用意と初回の取込に数秒〜数十秒かかる)。</summary>
internal sealed class SplashForm : Form
{
    private readonly Label _text = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Ui.Base, Padding = new Padding(16, 0, 16, 0) };

    public SplashForm()
    {
        Text = "SharePoint 管理者 機能カタログ";
        Icon = Ui.AppIcon();
        Width = 560;
        Height = 170;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = MinimizeBox = false;
        ControlBox = false;
        var title = new Label { Text = "SharePoint 管理者 機能カタログ", Dock = DockStyle.Top, Height = 40, Font = Ui.Title, ForeColor = Ui.Accent, Padding = new Padding(14, 10, 0, 0) };
        var bar = new ProgressBar { Dock = DockStyle.Bottom, Style = ProgressBarStyle.Marquee, Height = 16 };
        Controls.Add(_text);
        Controls.Add(bar);
        Controls.Add(title);
        _text.Text = "起動しています…";
    }

    public void SetText(string text)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(() => _text.Text = text);
        else _text.Text = text;
    }
}
