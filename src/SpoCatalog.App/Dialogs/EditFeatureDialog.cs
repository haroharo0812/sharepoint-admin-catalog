using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Model;

namespace SpoCatalog.App.Dialogs;

/// <summary>
/// 機能の定義を手で直す。直した欄は「手動」の印が付き、次に MS Learn から取得しても上書きされない。
/// 印を外すと、次の取得で Learn の値に戻る。保存すると新しい版 (手動で編集) として履歴に残る。
/// </summary>
internal sealed class EditFeatureDialog : Form
{
    private readonly Dictionary<string, TextBox> _boxes = [];
    private readonly TextBox _summary = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = Ui.Base };
    private readonly TextBox _comment = new() { Dock = DockStyle.Fill, Font = Ui.Base, PlaceholderText = "変更の理由 (履歴に残ります)" };
    private readonly CheckedListBox _release = new() { Dock = DockStyle.Fill, Font = Ui.Base, CheckOnClick = true, Height = 70 };

    public EditFeatureDialog(FeatureDef f)
    {
        Text = "定義を手で直す — " + f.DisplayTitle;
        Font = Ui.Base;
        Width = 860;
        Height = 700;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        Icon = Ui.AppIcon();

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10), AutoScroll = true };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var row = 0;
        void Add(string label, Control c, float height = 0)
        {
            grid.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, height) : new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Font = Ui.Bold, Margin = new Padding(3, 8, 3, 3) }, 0, row);
            c.Dock = DockStyle.Fill;
            grid.Controls.Add(c, 1, row++);
        }

        Add("英語のタイトル (参考)", new Label { Text = f.TitleEn, AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(3, 8, 3, 3) });
        foreach (var (field, label) in DiffEngine.EditableFeatureFields)
        {
            var value = field switch
            {
                "TitleJa" => f.TitleJa,
                "DescriptionJa" => f.DescriptionJa,
                "CategoryJa" => f.CategoryJa,
                "Tags" => string.Join("・", f.Tags),
                _ => "",
            };
            var multi = field == "DescriptionJa";
            var box = new TextBox { Text = value, Font = Ui.Base, Multiline = multi, ScrollBars = multi ? ScrollBars.Vertical : ScrollBars.None };
            _boxes[field] = box;
            Add(label + (f.ManualFields.Contains(field) ? " ✎手動" : ""), box, multi ? 90 : 0);
        }

        Add("管理者の補足", _summary, 150);
        _summary.Text = f.AdminSummary;
        foreach (var m in f.ManualFields) _release.Items.Add(new ReleaseItem(m, DiffEngine.FeatureFieldLabel(m)));
        if (f.ManualFields.Count > 0) Add("手動の印を外す欄", _release, 80);
        Add("変更の理由", _comment);
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label
        {
            Text = "・分類は「 > 」で区切ります。目印は「・」で区切ります。\n・直した欄は次に MS Learn から取得しても上書きしません。Learn の値に戻したいときは「手動の印を外す欄」に印を付けて保存し、次の取得で反映してください。\n・管理者の補足は自社向けの要約や注意点です。Learn からの取得では変わりません。",
            AutoSize = true,
            ForeColor = Ui.Muted,
            MaximumSize = new Size(640, 0),
            Margin = new Padding(3, 8, 3, 3),
        }, 1, row);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        var cancel = new Button { Text = "やめる", DialogResult = DialogResult.Cancel, AutoSize = true, Height = 30 };
        var ok = Ui.Primary("保存して版を作る", (_, _) => { DialogResult = DialogResult.OK; Close(); });
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        CancelButton = cancel;
        Controls.Add(grid);
        Controls.Add(buttons);
    }

    public IReadOnlyDictionary<string, string> Values => _boxes.ToDictionary(kv => kv.Key, kv => kv.Value.Text);

    public string AdminSummary => _summary.Text;

    public IEnumerable<string> Release => _release.CheckedItems.Cast<ReleaseItem>().Select(r => r.Field).ToList();

    public string Comment => _comment.Text.Trim().Length == 0 ? "手動で編集" : _comment.Text.Trim();

    private sealed record ReleaseItem(string Field, string Label)
    {
        public override string ToString() => Label;
    }
}
