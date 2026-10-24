using SpoCatalog.Core.Data;
using SpoCatalog.Core.Model;

namespace SpoCatalog.App.Dialogs;

/// <summary>理由などを 1 行書いてもらう。</summary>
internal sealed class PromptDialog : Form
{
    private readonly TextBox _box;

    public PromptDialog(string title, string message, string initial)
    {
        Text = title;
        Font = Ui.Base;
        Width = 620;
        Height = 270;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        var label = new Label { Text = message, Dock = DockStyle.Top, Height = 110, Padding = new Padding(10) };
        _box = new TextBox { Text = initial, Dock = DockStyle.Top, Font = Ui.Base, Margin = new Padding(10) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        var cancel = new Button { Text = "やめる", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.AddRange([cancel, ok]);
        AcceptButton = ok;
        CancelButton = cancel;
        var pad = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(10, 0, 10, 0) };
        pad.Controls.Add(_box);
        Controls.Add(pad);
        Controls.Add(label);
        Controls.Add(buttons);
    }

    public string Value => _box.Text.Trim();
}

/// <summary>取得 1 回分のログ (URL ごとの結果と時間)。</summary>
internal sealed class FetchLogDialog : Form
{
    public FetchLogDialog(RunInfo run, List<FetchLogRow> log)
    {
        Text = $"取得ログ — RunId {run.RunId} ({run.StartedAt:yyyy-MM-dd HH:mm})";
        Font = Ui.Base;
        Width = 1100;
        Height = 700;
        StartPosition = FormStartPosition.CenterParent;
        Icon = Ui.AppIcon();
        var only = new CheckBox { Text = "失敗だけ表示", AutoSize = true, Margin = new Padding(6, 8, 3, 3) };
        var list = Ui.List(("#", 50), ("URL", 700), ("HTTP", 60), ("時間 (ms)", 80), ("エラー", 260));
        void Fill() => list.Fill(log.Where(l => !only.Checked || l.Error is not null).Select(l =>
        {
            var it = Ui.Item(l, l.Seq.ToString(), l.Url, l.Status.ToString(), l.ElapsedMs.ToString(), l.Error);
            if (l.Error is not null) it.ForeColor = Ui.Warn;
            return it;
        }));
        only.CheckedChanged += (_, _) => Fill();
        list.DoubleClick += (_, _) => { if (list.SelectedItems.Count == 1) Ui.OpenUrl(((FetchLogRow)list.SelectedItems[0].Tag!).Url); };
        list.Sortable();
        Fill();
        var bar = Ui.Bar();
        bar.Controls.Add(Ui.Label($"{log.Count} ページ・失敗 {log.Count(l => l.Error is not null)}・合計 {log.Sum(l => (long)l.ElapsedMs) / 1000.0:0.0} 秒 (並行して取るため実時間はこれより短い)"));
        bar.Controls.Add(only);
        Controls.Add(list);
        Controls.Add(bar);
    }
}

/// <summary>取得元 (MS Learn の目次 toc.json かモジュール一覧) の追加・編集。</summary>
internal sealed class SourceDialog : Form
{
    private readonly TextBox _name = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _kind = Ui.Combo(200, "目次 (toc.json)", "コマンドレットのモジュール一覧");
    private readonly TextBox _url = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown _order = new() { Minimum = 0, Maximum = 99, Width = 60 };
    private readonly CheckBox _enabled = new() { Text = "取得する", Checked = true, AutoSize = true };
    private readonly TextBox _note = new() { Dock = DockStyle.Fill, Multiline = true, Height = 60 };

    public SourceDialog(SourceDef source)
    {
        Source = source;
        Text = source.Id == 0 ? "取得元を追加" : "取得元を編集";
        Font = Ui.Base;
        Width = 760;
        Height = 380;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Add(string label, Control c)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 8, 3, 3), Font = Ui.Bold });
            grid.Controls.Add(c);
        }

        _name.Text = source.Name;
        _kind.SelectedIndex = source.Kind == SourceKind.Module ? 1 : 0;
        _url.Text = source.Url;
        _order.Value = Math.Clamp(source.SortOrder, 0, 99);
        _enabled.Checked = source.Enabled;
        _note.Text = source.Note;
        Add("名前", _name);
        Add("種類", _kind);
        Add("URL", _url);
        Add("並び順", _order);
        Add("", _enabled);
        Add("メモ", _note);
        grid.Controls.Add(new Label());
        grid.Controls.Add(new Label
        {
            Text = "目次の URL の例: https://learn.microsoft.com/en-us/sharepoint/toc.json (記事のページを開き、URL の最後を toc.json にしたもの)。英語 (en-us) で指定すると日本語版 (ja-jp) も自動で取ります。",
            AutoSize = true,
            MaximumSize = new Size(580, 0),
            ForeColor = Ui.Muted,
        });
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        var cancel = new Button { Text = "やめる", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "保存", AutoSize = true };
        ok.Click += (_, _) =>
        {
            Source.Name = _name.Text.Trim();
            Source.Kind = _kind.SelectedIndex == 1 ? SourceKind.Module : SourceKind.Toc;
            Source.Url = _url.Text.Trim();
            Source.SortOrder = (int)_order.Value;
            Source.Enabled = _enabled.Checked;
            Source.Note = _note.Text.Trim();
            DialogResult = DialogResult.OK;
            Close();
        };
        buttons.Controls.AddRange([cancel, ok]);
        CancelButton = cancel;
        Controls.Add(grid);
        Controls.Add(buttons);
    }

    public SourceDef Source { get; }
}
