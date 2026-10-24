using SpoCatalog.App.Panels;
using SpoCatalog.Core.Data;

namespace SpoCatalog.App;

/// <summary>主画面。ホーム・機能カタログ・コマンドレット・定義の更新・更新履歴・取得元と設定 の 6 タブ。</summary>
internal sealed class MainForm : Form, INavigator
{
    private readonly AppState _state;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = Ui.Bold, Padding = new Point(14, 6) };
    private readonly ToolStripStatusLabel _statusDb = new();
    private readonly ToolStripStatusLabel _statusVersion = new();
    private readonly ToolStripStatusLabel _statusPending = new() { ForeColor = Ui.Warn };
    private readonly HomePanel _home;
    private readonly CatalogPanel _catalog;
    private readonly CmdletPanel _cmdlets;
    private readonly UpdatePanel _update;
    private readonly HistoryPanel _history;
    private readonly SettingsPanel _settings;
    private readonly TabPage _homePage = new("ホーム");
    private readonly TabPage _catalogPage = new("機能カタログ");
    private readonly TabPage _cmdletPage = new("コマンドレット");
    private readonly TabPage _updatePage = new("定義の更新 (MS Learn)");
    private readonly TabPage _historyPage = new("更新履歴");
    private readonly TabPage _settingsPage = new("取得元と設定");

    public MainForm(AppState state)
    {
        _state = state;
        Text = "SharePoint 管理者 機能カタログ — MS Learn の定義を手動で更新・履歴つき";
        Font = Ui.Base;
        Icon = Ui.AppIcon();
        Width = 1600;
        Height = 960;
        MinimumSize = new Size(1100, 700);
        StartPosition = FormStartPosition.CenterScreen;

        _home = new HomePanel(state, this);
        _catalog = new CatalogPanel(state, this);
        _cmdlets = new CmdletPanel(state, this);
        _update = new UpdatePanel(state, this);
        _history = new HistoryPanel(state, this);
        _settings = new SettingsPanel(state);
        _homePage.Controls.Add(_home);
        _catalogPage.Controls.Add(_catalog);
        _cmdletPage.Controls.Add(_cmdlets);
        _updatePage.Controls.Add(_update);
        _historyPage.Controls.Add(_history);
        _settingsPage.Controls.Add(_settings);
        _tabs.TabPages.AddRange([_homePage, _catalogPage, _cmdletPage, _updatePage, _historyPage, _settingsPage]);
        foreach (TabPage p in _tabs.TabPages) p.Font = Ui.Base;

        var status = new StatusStrip { Font = Ui.Small };
        status.Items.AddRange([_statusDb, new ToolStripStatusLabel { Spring = true }, _statusPending, _statusVersion]);
        Controls.Add(_tabs);
        Controls.Add(status);

        _state.Changed += UpdateStatus;
        FormClosing += (_, e) =>
        {
            if (_update.Busy && !Ui.Confirm(this, "MS Learn から取得中です。終了すると取得は中断されます (定義は変わりません)。終了しますか?")) e.Cancel = true;
        };
    }

    /// <summary>DB から読み終えたら全画面を埋める。</summary>
    public void BindAll()
    {
        _home.Bind();
        _catalog.RefillAll();
        _cmdlets.RefillAll();
        _update.Bind();
        _history.Bind();
        _settings.Bind();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        try
        {
            var b = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_state.ConnectionString);
            _statusDb.Text = $"SQL Server: {b.DataSource} / {b.InitialCatalog}";
        }
        catch
        {
            _statusDb.Text = "SQL Server";
        }

        _statusVersion.Text = _state.LatestVersion is { } v
            ? $"定義の版 {v.VersionNo} ({v.CreatedAt:yyyy-MM-dd HH:mm} {Labels.Of(v.Kind)})・機能 {_state.Features.Count(f => !f.IsRemoved)}・コマンドレット {_state.Cmdlets.Count(c => !c.IsRemoved)}"
            : "定義の版なし";
        _statusPending.Text = _state.PendingRun is { } r ? $"確認待ちの差分あり (RunId {r.RunId})　" : "";
    }

    public void ShowFeature(string key)
    {
        _tabs.SelectedTab = _catalogPage;
        _catalog.Select(key);
    }

    public void ShowCmdlet(string name)
    {
        _tabs.SelectedTab = _cmdletPage;
        if (name.Length > 0) _cmdlets.Select(name);
    }

    public void ShowCatalog(string? categoryPrefix = null, string? status = null)
    {
        _tabs.SelectedTab = _catalogPage;
        _catalog.Filter(categoryPrefix, status);
    }

    public void ShowUpdate() => _tabs.SelectedTab = _updatePage;

    public void ShowHistory(int? versionId = null)
    {
        _tabs.SelectedTab = _historyPage;
        _history.Bind(versionId);
    }

    /// <summary>画面撮影用: タブを切り替える。</summary>
    internal void SelectTab(int index) => _tabs.SelectedIndex = index;

    internal CatalogPanel Catalog => _catalog;

    internal CmdletPanel Cmdlets => _cmdlets;

    internal UpdatePanel UpdateView => _update;

    internal HistoryPanel History => _history;
}
