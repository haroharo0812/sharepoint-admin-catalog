using SpoCatalog.Core.Data;
using SpoCatalog.Core.Model;

namespace SpoCatalog.App.Panels;

/// <summary>
/// ホーム。定義の件数・版・前回の取得と、分野ごとの把握状況 (未確認・確認済み・利用中・対象外・要再確認) を一覧にし、
/// MS Learn で最近更新された記事と、最新の版で変わった項目を並べる。行をダブルクリックすると該当の一覧へ移る。
/// </summary>
internal sealed class HomePanel : UserControl
{
    private readonly AppState _state;
    private readonly INavigator _nav;
    private readonly FlowLayoutPanel _cards = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), WrapContents = true };
    private readonly Label _header = new() { Dock = DockStyle.Top, AutoSize = false, Height = 56, Font = Ui.Base, Padding = new Padding(12, 8, 12, 4) };
    private readonly ListView _areas = Ui.List(("分野 (MS Learn の目次)", 330), ("機能", 56), ("未確認", 60), ("確認済み", 66), ("利用中", 60), ("対象外", 60), ("要再確認", 70), ("把握率", 60));
    private readonly ListView _recent = Ui.List(("記事の日付", 90), ("機能 (記事)", 420), ("分類", 220));
    private readonly ListView _latest = Ui.List(("区分", 90), ("名前", 380), ("変更", 70), ("変わった欄", 240));
    private readonly Label _latestTitle = Ui.Label("最新の版で変わった項目", Ui.Bold, Ui.Accent);

    public HomePanel(AppState state, INavigator nav)
    {
        _state = state;
        _nav = nav;
        Dock = DockStyle.Fill;
        BackColor = Color.White;

        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        right.Panel1.Controls.Add(_recent);
        right.Panel1.Controls.Add(Titled("MS Learn で最近更新された記事 (ms.date の新しい順)"));
        right.Panel2.Controls.Add(_latest);
        var latestBar = new Panel { Dock = DockStyle.Top, Height = 28 };
        latestBar.Controls.Add(_latestTitle);
        right.Panel2.Controls.Add(latestBar);

        var left = new Panel { Dock = DockStyle.Fill };
        left.Controls.Add(_areas);
        left.Controls.Add(Titled("分野ごとの把握状況 (ダブルクリックで一覧へ。把握率 = 確認済み・利用中・対象外の割合)"));

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(right);
        Controls.Add(split);
        Controls.Add(_cards);
        Controls.Add(_header);
        Load += (_, _) =>
        {
            split.SplitterDistance = Math.Max(560, split.Width * 52 / 100);
            right.SplitterDistance = Math.Max(160, right.Height / 2);
        };

        _areas.Sortable();
        _areas.DoubleClick += (_, _) => { if (_areas.SelectedItems.Count == 1) _nav.ShowCatalog((string)_areas.SelectedItems[0].Tag!); };
        _recent.DoubleClick += (_, _) => { if (_recent.SelectedItems.Count == 1) _nav.ShowFeature((string)_recent.SelectedItems[0].Tag!); };
        _latest.DoubleClick += (_, _) =>
        {
            if (_latest.SelectedItems.Count != 1 || _latest.SelectedItems[0].Tag is not HistoryRow h) return;
            if (h.Kind == ItemKind.Feature) _nav.ShowFeature(h.Key);
            else _nav.ShowCmdlet(h.Key);
        };
        _state.Changed += () => { if (!IsDisposed) Bind(); };
    }

    private static Label Titled(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Top,
        Height = 26,
        Font = Ui.Bold,
        ForeColor = Ui.Accent,
        Padding = new Padding(4, 6, 0, 0),
    };

    public void Bind()
    {
        var features = _state.Features.Where(f => !f.IsRemoved).ToList();
        var cmdlets = _state.Cmdlets.Where(c => !c.IsRemoved).ToList();
        var v = _state.LatestVersion;
        var run = _state.LastRun;
        _header.Text = "SharePoint Online の全機能を MS Learn の記事単位で見渡し、管理者として把握した状況を記録します。定義は「定義の更新」で手動で MS Learn と突き合わせて更新します。\n" +
                       (v is null ? "定義の版はまだありません。" : $"現在の定義: 版 {v.VersionNo} ({v.CreatedAt:yyyy-MM-dd HH:mm}・{Labels.Of(v.Kind)})") +
                       (run is null ? "" : $"　前回の MS Learn 取得: {run.StartedAt:yyyy-MM-dd HH:mm} ({Labels.Of(run.Status)})");

        int Count(Func<AdminNote, bool> p, IEnumerable<FeatureDef> set) => set.Count(f => p(_state.NoteOf(ItemKind.Feature, f.Key)));
        var grasped = Count(n => n.Status != NoteStatus.Unreviewed, features);
        var recheck = _state.Notes.Values.Count(n => n.NeedsRecheck);
        _cards.SuspendLayout();
        _cards.Controls.Clear();
        _cards.Controls.Add(Card("機能 (記事)", features.Count.ToString("N0"), $"{features.Select(f => f.SourceName).Distinct().Count()} つの目次から", () => _nav.ShowCatalog()));
        _cards.Controls.Add(Card("コマンドレット", cmdlets.Count.ToString("N0"), $"パラメーター {cmdlets.Sum(c => c.Parameters.Count):N0} 個", () => _nav.ShowCmdlet(cmdlets.FirstOrDefault(c => c.Name == "Set-SPOTenant")?.Name ?? "")));
        _cards.Controls.Add(Card("把握率 (機能)", features.Count == 0 ? "-" : $"{grasped * 100.0 / features.Count:0.0}%", $"{grasped:N0} / {features.Count:N0} 件を確認", () => _nav.ShowCatalog(status: "未確認")));
        _cards.Controls.Add(Card("要再確認", recheck.ToString("N0"), "確認後に Learn で変わった項目", () => _nav.ShowCatalog(status: "要再確認"), recheck > 0));
        _cards.Controls.Add(Card("確認待ちの差分", _state.PendingRun is null ? "なし" : $"RunId {_state.PendingRun.RunId}", _state.PendingRun is null ? "「定義の更新」で取得" : "反映するか確認してください", _nav.ShowUpdate, _state.PendingRun is not null));
        _cards.Controls.Add(Card("定義の版", v is null ? "-" : v.VersionNo.ToString(), v is null ? "" : $"{_state.Versions.Count} 版 (最新 {v.CreatedAt:yyyy-MM-dd})", () => _nav.ShowHistory()));
        _cards.ResumeLayout();

        // 分野 = 目次の 2 階層目まで
        var areas = features.GroupBy(f => Area(f.DisplayCategory)).OrderBy(g => g.Min(f => f.SortOrder));
        _areas.ListViewItemSorter = null;
        _areas.Fill(areas.Select(g =>
        {
            var list = g.ToList();
            var un = Count(n => n.Status == NoteStatus.Unreviewed, list);
            var re = Count(n => n.Status == NoteStatus.Reviewed, list);
            var use = Count(n => n.Status == NoteStatus.InUse, list);
            var na = Count(n => n.Status == NoteStatus.NotApplicable, list);
            var rc = Count(n => n.NeedsRecheck, list);
            var it = Ui.Item(g.Key, g.Key, list.Count.ToString(), un.ToString(), re.ToString(), use.ToString(), na.ToString(), rc.ToString(),
                $"{(list.Count - un) * 100.0 / list.Count:0}%");
            if (rc > 0) it.BackColor = Ui.WarnBack;
            return it;
        }));

        _recent.Fill(features.Where(f => f.MsDate is not null).OrderByDescending(f => f.MsDate).ThenBy(f => f.SortOrder).Take(60)
            .Select(f => Ui.Item(f.Key, f.MsDate, f.DisplayTitle, f.DisplayCategory.Split(" > ").LastOrDefault())));

        if (v is null)
        {
            _latest.Items.Clear();
            return;
        }

        _latestTitle.Text = $"最新の版 {v.VersionNo} ({Labels.Of(v.Kind)}・{v.CreatedAt:yyyy-MM-dd HH:mm}) で変わった項目";
        var rows = _state.Repo.GetHistoryForVersion(v.VersionId);
        _latest.Fill(rows.Take(300).Select(h => Ui.Item(h, Labels.Of(h.Kind), h.Name, Labels.OfChange(h.ChangeType), h.FieldSummary)));
    }

    /// <summary>分類のうち「SharePoint と OneDrive > 共有」のように 2 階層目までを分野とする。</summary>
    public static string Area(string category)
    {
        var parts = category.Split(" > ", StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "(分類なし)",
            1 => parts[0],
            _ => parts[0] + " > " + parts[1],
        };
    }

    private static Control Card(string title, string value, string sub, Action onClick, bool alert = false)
    {
        var p = new Panel
        {
            Width = 210,
            Height = 96,
            Margin = new Padding(6),
            BackColor = alert ? Ui.WarnBack : Ui.AccentLight,
            Cursor = Cursors.Hand,
        };
        var t = new Label { Text = title, Font = Ui.Bold, ForeColor = alert ? Ui.Warn : Ui.Accent, Location = new Point(10, 8), AutoSize = true };
        var v = new Label { Text = value, Font = Ui.Big, ForeColor = alert ? Ui.Warn : Ui.Accent, Location = new Point(8, 28), AutoSize = true };
        var s = new Label { Text = sub, Font = Ui.Small, ForeColor = Ui.Muted, Location = new Point(10, 72), AutoSize = true };
        p.Controls.AddRange([t, v, s]);
        foreach (Control c in p.Controls) c.Click += (_, _) => onClick();
        p.Click += (_, _) => onClick();
        return p;
    }
}
