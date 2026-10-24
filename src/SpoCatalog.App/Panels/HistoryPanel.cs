using SpoCatalog.App.Controls;
using SpoCatalog.Core.Data;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

namespace SpoCatalog.App.Panels;

/// <summary>
/// 定義の更新履歴。版の一覧 (いつ・誰が・何件) → その版で変わった項目 → 欄ごとの前後。
/// 取得の記録 (反映しなかった取得・失敗した取得を含む) と取得ログもここで見る。
/// 履歴の 1 行を「前の値に戻す」と、戻したこと自体が新しい版として残る。
/// </summary>
internal sealed class HistoryPanel : UserControl
{
    private readonly AppState _state;
    private readonly INavigator _nav;
    private readonly ListView _versions = Ui.List(("版", 46), ("日時", 120), ("種類", 150), ("追加", 50), ("変更", 50), ("削除", 50), ("実行者", 150), ("コメント", 320));
    private readonly ListView _runs = Ui.List(("RunId", 56), ("取得日時", 120), ("状態", 150), ("範囲", 240), ("ページ", 60), ("失敗", 46), ("版", 40), ("実行者", 150), ("反映・破棄", 150));
    private readonly ListView _items = Ui.List(("区分", 90), ("名前", 340), ("変更", 70), ("変わった欄", 300));
    private readonly TextBox _itemSearch = Ui.Search("この版の項目を絞り込む", 220);
    private readonly DiffViewer _diff = new();
    private readonly TabControl _left = new() { Dock = DockStyle.Fill, Font = Ui.Base };
    private List<HistoryRow> _rows = [];

    public HistoryPanel(AppState state, INavigator nav)
    {
        _state = state;
        _nav = nav;
        Dock = DockStyle.Fill;

        var vPage = new TabPage("定義の版");
        vPage.Controls.Add(_versions);
        var rBar = Ui.Bar(DockStyle.Bottom);
        rBar.Controls.Add(Ui.Button("取得ログを見る…", (_, _) => ShowLog()));
        rBar.Controls.Add(Ui.Label("反映しなかった取得・失敗した取得も残ります", Ui.Small, Ui.Muted));
        var rPage = new TabPage("MS Learn からの取得の記録");
        rPage.Controls.Add(_runs);
        rPage.Controls.Add(rBar);
        _left.TabPages.AddRange([vPage, rPage]);

        var itemBar = Ui.Bar();
        itemBar.Controls.AddRange([_itemSearch,
            Ui.Button("この項目を開く", (_, _) => OpenItem()),
            Ui.Button("この変更を取り消す (前の値に戻す)…", (_, _) => Revert())]);
        var itemPanel = new Panel { Dock = DockStyle.Fill };
        itemPanel.Controls.Add(_items);
        itemPanel.Controls.Add(itemBar);

        var rightSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        rightSplit.Panel1.Controls.Add(itemPanel);
        rightSplit.Panel2.Controls.Add(_diff);
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        split.Panel1.Controls.Add(_left);
        split.Panel2.Controls.Add(rightSplit);
        Controls.Add(split);
        Load += (_, _) =>
        {
            split.SplitterDistance = Math.Max(520, split.Width * 45 / 100);
            rightSplit.SplitterDistance = Math.Max(200, rightSplit.Height * 40 / 100);
        };

        _versions.SelectedIndexChanged += (_, _) =>
        {
            if (_versions.SelectedItems.Count == 1 && _versions.SelectedItems[0].Tag is VersionInfo v) ShowVersion(v);
        };
        _runs.SelectedIndexChanged += (_, _) =>
        {
            if (_runs.SelectedItems.Count == 1 && _runs.SelectedItems[0].Tag is RunInfo r) ShowRun(r);
        };
        _runs.DoubleClick += (_, _) => ShowLog();
        _items.SelectedIndexChanged += (_, _) =>
        {
            if (_items.SelectedItems.Count == 1 && _items.SelectedItems[0].Tag is HistoryRow h)
            {
                var full = _state.Repo.GetHistoryRow(h.HistoryId) ?? h;
                _diff.Show(full);
            }
        };
        _items.DoubleClick += (_, _) => OpenItem();
        _itemSearch.TextChanged += (_, _) => FillItems();
        _state.Changed += () => { if (!IsDisposed) Bind(); };
    }

    public void Bind(int? selectVersionId = null)
    {
        var keep = selectVersionId ?? (_versions.SelectedItems.Count == 1 ? (_versions.SelectedItems[0].Tag as VersionInfo)?.VersionId : null);
        _versions.Fill(_state.Versions.Select(v => Ui.Item(v, v.VersionNo.ToString(), v.CreatedAt.ToString("yyyy-MM-dd HH:mm"), Labels.Of(v.Kind),
            v.Added.ToString(), v.Changed.ToString(), v.Removed.ToString(), v.CreatedBy, v.Comment)));
        _runs.Fill(_state.Repo.GetRuns().Select(r =>
        {
            var no = r.VersionId is { } id ? _state.Versions.FirstOrDefault(v => v.VersionId == id)?.VersionNo.ToString() : "";
            var it = Ui.Item(r, r.RunId.ToString(), r.StartedAt.ToString("yyyy-MM-dd HH:mm"), Labels.Of(r.Status), r.Options, r.Tried.ToString(), r.Failed.ToString(),
                no, r.CreatedBy, r.AppliedAt is { } at ? $"{at:yyyy-MM-dd HH:mm} {r.AppliedBy}" : "");
            if (r.Status == RunStatus.Review) it.BackColor = Ui.AccentLight;
            if (r.Status is RunStatus.Failed or RunStatus.Cancelled) it.ForeColor = Ui.Warn;
            return it;
        }));
        var target = _versions.Items.Cast<ListViewItem>().FirstOrDefault(i => ((VersionInfo)i.Tag!).VersionId == keep)
                     ?? (_versions.Items.Count > 0 ? _versions.Items[0] : null);
        if (target is not null)
        {
            _left.SelectedIndex = 0;
            target.Selected = true;
            target.EnsureVisible();
        }
        else
        {
            _items.Items.Clear();
            _diff.ShowMessage("定義の版はまだありません。");
        }
    }

    private void ShowVersion(VersionInfo v)
    {
        _rows = _state.Repo.GetHistoryForVersion(v.VersionId);
        FillItems();
        if (_items.Items.Count == 0)
        {
            _diff.ShowMessage($"版 {v.VersionNo} ({Labels.Of(v.Kind)}) {v.Comment}");
        }
    }

    private void ShowRun(RunInfo r)
    {
        if (r.VersionId is { } id && _state.Versions.FirstOrDefault(v => v.VersionId == id) is { } v)
        {
            ShowVersion(v);
            return;
        }

        _rows = [];
        FillItems();
        _diff.Show($"RunId {r.RunId}: {Labels.Of(r.Status)}", $"{r.StartedAt:yyyy-MM-dd HH:mm} {r.CreatedBy}・{r.Options}",
        [
            new() { Label = "取得", After = $"{r.Tried} ページ (失敗 {r.Failed})" },
            new() { Label = "メッセージ", After = r.Message },
            new() { Label = "版", After = r.Status == RunStatus.Applied ? "定義の変化なし (付随情報だけ更新)" : "版は作っていません (定義は変わっていません)" },
        ]);
    }

    private void FillItems()
    {
        var t = _itemSearch.Text.Trim();
        _items.Fill(_rows.Where(h => t.Length == 0 || h.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || h.Key.Contains(t, StringComparison.OrdinalIgnoreCase)
                                     || h.FieldSummary.Contains(t, StringComparison.OrdinalIgnoreCase))
            .Select(h =>
            {
                var it = Ui.Item(h, Labels.Of(h.Kind), h.Name, Labels.OfChange(h.ChangeType) + (h.IsMinor ? " (軽微)" : ""), h.FieldSummary);
                if (h.IsMinor) it.ForeColor = Ui.Muted;
                return it;
            }));
        if (_items.Items.Count > 0) _items.Items[0].Selected = true;
    }

    internal void SelectItem(Func<HistoryRow, bool> match)
    {
        var item = _items.Items.Cast<ListViewItem>().FirstOrDefault(i => match((HistoryRow)i.Tag!));
        if (item is null) return;
        item.Selected = true;
        item.EnsureVisible();
    }

    internal void ShowRuns()
    {
        _left.SelectedIndex = 1;
        if (_runs.Items.Count > 0) _runs.Items[0].Selected = true;
    }

    private HistoryRow? SelectedRow => _items.SelectedItems.Count == 1 ? _items.SelectedItems[0].Tag as HistoryRow : null;

    private void OpenItem()
    {
        if (SelectedRow is not { } h) return;
        if (h.Kind == ItemKind.Feature) _nav.ShowFeature(h.Key);
        else _nav.ShowCmdlet(h.Key);
    }

    private void Revert()
    {
        if (SelectedRow is not { } h) return;
        var what = h.ChangeType == "Added" ? "この追加を取り消し、項目を「消えた」扱いにします" : "この変更の前の値に戻します";
        using var prompt = new Dialogs.PromptDialog("前の値に戻す", $"{h.Name}\n版 {h.VersionNo} の{Labels.OfChange(h.ChangeType)}について、{what}。\n戻したこと自体が新しい版として履歴に残ります。理由を書いてください。",
            $"版 {h.VersionNo} の変更を取り消し");
        if (prompt.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var v = _state.Repo.Revert(h.HistoryId, prompt.Value, SyncService.CurrentUser);
            _state.ReloadAndNotify();
            Bind(v.VersionId);
        }
        catch (Exception ex)
        {
            Ui.Error(this, "戻せませんでした: " + ex.Message);
        }
    }

    private void ShowLog()
    {
        if (_runs.SelectedItems.Count != 1 || _runs.SelectedItems[0].Tag is not RunInfo r) return;
        using var dlg = new Dialogs.FetchLogDialog(r, _state.Repo.GetFetchLog(r.RunId));
        dlg.ShowDialog(this);
    }
}
