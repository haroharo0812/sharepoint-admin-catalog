using SpoCatalog.Core.Data;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

namespace SpoCatalog.App.Controls;

/// <summary>
/// 管理者の把握状況 (未確認 / 確認済み / 自社で利用中 / 対象外)・重要度・メモ・自社の設定値。
/// 定義が Learn で変わると DB 側で「要再確認」の印が付くので、ここで内容を見直して印を外す。
/// </summary>
internal sealed class NotePanel : UserControl
{
    private readonly AppState _state;
    private readonly ComboBox _status = Ui.Combo(150, Labels.Of(NoteStatus.Unreviewed), Labels.Of(NoteStatus.Reviewed), Labels.Of(NoteStatus.InUse), Labels.Of(NoteStatus.NotApplicable));
    private readonly ComboBox _importance = Ui.Combo(70, Labels.Of(Importance.High), Labels.Of(Importance.Normal), Labels.Of(Importance.Low));
    private readonly TextBox _memo = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = Ui.Base };
    private readonly TextBox _own = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = Ui.Base };
    private readonly Label _recheck = new() { AutoSize = false, Dock = DockStyle.Top, Height = 44, Font = Ui.Bold, ForeColor = Ui.Warn, BackColor = Ui.WarnBack, Padding = new Padding(6), Visible = false };
    private readonly CheckBox _clearRecheck = new() { Text = "見直した (要再確認の印を外す)", AutoSize = true, Font = Ui.Base, Margin = new Padding(12, 7, 3, 3) };
    private readonly Label _updated = Ui.Label("", Ui.Small, Ui.Muted);
    private readonly ListView _history = Ui.List(("日時", 130), ("更新者", 130), ("状態", 90), ("重要度", 56), ("メモ", 260));
    private ItemKind _kind;
    private string _key = "";

    public NotePanel(AppState state)
    {
        _state = state;
        Dock = DockStyle.Fill;
        BackColor = Color.White;

        var top = Ui.Bar();
        top.BackColor = Color.White;
        top.Controls.Add(Ui.Label("把握状況"));
        top.Controls.Add(_status);
        top.Controls.Add(Ui.Label("重要度"));
        top.Controls.Add(_importance);
        top.Controls.Add(_clearRecheck);
        top.Controls.Add(Ui.Primary("保存", (_, _) => Save()));
        top.Controls.Add(_updated);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(4) };
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        grid.Controls.Add(Ui.Label("メモ (確認した内容・社内の決定事項・問い合わせ先など)", Ui.Bold), 0, 0);
        grid.Controls.Add(_memo, 0, 1);
        grid.Controls.Add(Ui.Label("自社の設定値 (例: Set-SPOTenant -SharingCapability ExternalUserSharingOnly / 管理センターでの設定)", Ui.Bold), 0, 2);
        grid.Controls.Add(_own, 0, 3);
        grid.Controls.Add(Ui.Label("把握状況の変更履歴", Ui.Bold), 0, 4);
        grid.Controls.Add(_history, 0, 5);

        Controls.Add(grid);
        Controls.Add(_recheck);
        Controls.Add(top);
    }

    public void Bind(ItemKind kind, string key)
    {
        _kind = kind;
        _key = key;
        var n = _state.NoteOf(kind, key);
        _status.SelectedIndex = (int)n.Status;
        _importance.SelectedIndex = (int)n.Importance;
        _memo.Text = n.Memo;
        _own.Text = n.OwnSetting;
        _recheck.Visible = n.NeedsRecheck;
        _recheck.Text = "要再確認: " + n.RecheckReason + "\n内容 (変更履歴タブ) を見直したら「見直した」に印を付けて保存してください。";
        _clearRecheck.Visible = n.NeedsRecheck;
        _clearRecheck.Checked = false;
        _updated.Text = n.UpdatedBy.Length == 0 ? "まだ記録はありません" : $"最終更新 {n.UpdatedAt:yyyy-MM-dd HH:mm} {n.UpdatedBy}" + (n.ConfirmedAt is { } c ? $"・確認 {c:yyyy-MM-dd}" : "");
        _history.Fill(_state.Repo.GetNoteHistory(kind, key).Select(h => Ui.Item(h,
            h.ChangedAt.ToString("yyyy-MM-dd HH:mm"), h.ChangedBy, Labels.Of(h.After.Status), Labels.Of(h.After.Importance), h.After.Memo.Replace("\r\n", " "))));
    }

    private void Save()
    {
        if (_key.Length == 0) return;
        var before = _state.NoteOf(_kind, _key);
        var note = before.Clone();
        note.Kind = _kind;
        note.Key = _key;
        note.Status = (NoteStatus)_status.SelectedIndex;
        note.Importance = (Importance)_importance.SelectedIndex;
        note.Memo = _memo.Text.Trim();
        note.OwnSetting = _own.Text.Trim();
        if (_clearRecheck.Checked) note.NeedsRecheck = false;
        try
        {
            _state.Repo.SaveNote(note, SyncService.CurrentUser);
            _state.RefreshNotes();
            Bind(_kind, _key);
        }
        catch (Exception ex)
        {
            Ui.Error(this, "保存できませんでした: " + ex.Message);
        }
    }
}
