using System.Diagnostics;

namespace SpoCatalog.App;

/// <summary>画面で共通に使う色・文字・部品の作り方。</summary>
internal static class Ui
{
    public static readonly Font Base = new("Yu Gothic UI", 9.75f);
    public static readonly Font Bold = new("Yu Gothic UI", 9.75f, FontStyle.Bold);
    public static readonly Font Title = new("Yu Gothic UI", 13f, FontStyle.Bold);
    public static readonly Font Big = new("Yu Gothic UI", 20f, FontStyle.Bold);
    public static readonly Font Small = new("Yu Gothic UI", 8.5f);
    public static readonly Font Mono = new("Consolas", 9.75f);

    public static readonly Color Accent = Color.FromArgb(3, 120, 124);      // SharePoint の青緑
    public static readonly Color AccentLight = Color.FromArgb(225, 242, 243);
    public static readonly Color Panel = Color.FromArgb(248, 249, 250);
    public static readonly Color Muted = Color.FromArgb(96, 100, 108);
    public static readonly Color AddBack = Color.FromArgb(220, 245, 222);
    public static readonly Color DelBack = Color.FromArgb(253, 226, 226);
    public static readonly Color Warn = Color.FromArgb(176, 92, 0);
    public static readonly Color WarnBack = Color.FromArgb(255, 243, 220);

    public static ListView List(params (string Text, int Width)[] columns)
    {
        var lv = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            Dock = DockStyle.Fill,
            Font = Base,
            BorderStyle = BorderStyle.FixedSingle,
        };
        foreach (var (text, width) in columns) lv.Columns.Add(text, width);
        typeof(ListView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(lv, true);
        return lv;
    }

    public static Button Button(string text, EventHandler onClick, int width = 0)
    {
        var b = new Button { Text = text, AutoSize = width == 0, Font = Base, Height = 30, Padding = new Padding(6, 0, 6, 0), Margin = new Padding(3, 3, 3, 3) };
        if (width > 0) b.Width = width;
        b.Click += onClick;
        return b;
    }

    public static Button Primary(string text, EventHandler onClick)
    {
        var b = Button(text, onClick);
        b.BackColor = Accent;
        b.ForeColor = Color.White;
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.Font = Bold;
        return b;
    }

    public static Label Label(string text, Font? font = null, Color? color = null) => new()
    {
        Text = text,
        AutoSize = true,
        Font = font ?? Base,
        ForeColor = color ?? SystemColors.ControlText,
        Margin = new Padding(3, 8, 3, 3),
    };

    public static FlowLayoutPanel Bar(DockStyle dock = DockStyle.Top) => new()
    {
        Dock = dock,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = true,
        Padding = new Padding(4, 4, 4, 2),
        BackColor = Panel,
    };

    public static RichTextBox Rich(bool mono = false) => new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        BackColor = Color.White,
        BorderStyle = BorderStyle.None,
        Font = mono ? Mono : Base,
        DetectUrls = true,
        WordWrap = true,
        ScrollBars = RichTextBoxScrollBars.Vertical,
    };

    public static TextBox Search(string placeholder, int width = 260) => new()
    {
        PlaceholderText = placeholder,
        Width = width,
        Font = Base,
        Margin = new Padding(3, 5, 3, 3),
    };

    public static ComboBox Combo(int width, params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Font = Base, Margin = new Padding(3, 5, 3, 3) };
        c.Items.AddRange(items);
        if (items.Length > 0) c.SelectedIndex = 0;
        return c;
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("ブラウザーで開けませんでした: " + ex.Message, "SharePoint 管理者 機能カタログ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public static void Error(IWin32Window? owner, string message) =>
        MessageBox.Show(owner, message, "SharePoint 管理者 機能カタログ", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    public static bool Confirm(IWin32Window? owner, string message) =>
        MessageBox.Show(owner, message, "SharePoint 管理者 機能カタログ", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;

    /// <summary>リッチテキストに 1 段落を足す。</summary>
    public static void Append(this RichTextBox box, string text, Font? font = null, Color? color = null, Color? back = null, int indent = 0)
    {
        box.SelectionStart = box.TextLength;
        box.SelectionLength = 0;
        box.SelectionFont = font ?? box.Font;
        box.SelectionColor = color ?? SystemColors.ControlText;
        box.SelectionBackColor = back ?? box.BackColor;
        box.SelectionIndent = indent;
        box.AppendText(text);
        box.SelectionBackColor = box.BackColor;
    }

    public static void Line(this RichTextBox box, string text = "", Font? font = null, Color? color = null, Color? back = null, int indent = 0) =>
        box.Append(text + "\n", font, color, back, indent);

    /// <summary>リストの更新中に描き直さない。</summary>
    public static void Fill(this ListView lv, IEnumerable<ListViewItem> items)
    {
        lv.BeginUpdate();
        lv.Items.Clear();
        lv.Items.AddRange(items.ToArray());
        lv.EndUpdate();
    }

    public static ListViewItem Item(object? tag, params string?[] cells)
    {
        var it = new ListViewItem(cells[0] ?? "") { Tag = tag };
        for (var i = 1; i < cells.Length; i++) it.SubItems.Add(cells[i] ?? "");
        return it;
    }

    /// <summary>列の見出しを押すと並べ替える (数字の列は数として比べる)。</summary>
    public static void Sortable(this ListView lv)
    {
        var col = -1;
        var asc = true;
        lv.ColumnClick += (_, e) =>
        {
            asc = e.Column == col ? !asc : true;
            col = e.Column;
            lv.ListViewItemSorter = new Sorter(col, asc);
            lv.Sort();
        };
    }

    private sealed class Sorter(int column, bool asc) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = Cell(x as ListViewItem);
            var b = Cell(y as ListViewItem);
            var r = double.TryParse(a.TrimEnd('%'), out var da) && double.TryParse(b.TrimEnd('%'), out var db)
                ? da.CompareTo(db)
                : string.Compare(a, b, StringComparison.CurrentCulture);
            return asc ? r : -r;
        }

        private string Cell(ListViewItem? it) => it is null || column >= it.SubItems.Count ? "" : it.SubItems[column].Text;
    }

    public static Icon? AppIcon()
    {
        using var s = typeof(Ui).Assembly.GetManifestResourceStream("SpoCatalog.app.ico");
        return s is null ? null : new Icon(s);
    }
}
