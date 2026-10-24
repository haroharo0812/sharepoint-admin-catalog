using SpoCatalog.Core.Data;
using SpoCatalog.Core.Model;

namespace SpoCatalog.App.Controls;

/// <summary>1 項目の定義の変更履歴 (版ごと)。行を選ぶと、その版で何が変わったかを欄ごとに見せる。</summary>
internal sealed class ItemHistoryPanel : UserControl
{
    private readonly AppState _state;
    private readonly ListView _list = Ui.List(("版", 46), ("日時", 120), ("種類", 130), ("変更", 70), ("変わった欄", 300), ("実行者", 140));
    private readonly DiffViewer _diff = new();

    public ItemHistoryPanel(AppState state)
    {
        _state = state;
        Dock = DockStyle.Fill;
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 150 };
        split.Panel1.Controls.Add(_list);
        split.Panel2.Controls.Add(_diff);
        Controls.Add(split);
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is HistoryRow h) _diff.Show(h);
        };
    }

    public void Bind(ItemKind kind, string key)
    {
        var rows = _state.Repo.GetHistoryForItem(kind, key);
        _list.Fill(rows.Select(h => Ui.Item(h, h.VersionNo.ToString(), h.CreatedAt.ToString("yyyy-MM-dd HH:mm"), Labels.Of(h.VersionKind),
            Labels.OfChange(h.ChangeType), h.FieldSummary, h.CreatedBy)));
        if (_list.Items.Count > 0) _list.Items[0].Selected = true;
        else _diff.ShowMessage("この項目の変更履歴はまだありません。");
    }
}
