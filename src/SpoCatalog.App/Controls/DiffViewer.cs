using SpoCatalog.Core.Data;
using SpoCatalog.Core.Diff;

namespace SpoCatalog.App.Controls;

/// <summary>
/// 欄ごとの「前 → 後」を見せる。本文や見出しなど複数行の欄は行の差分にして、
/// 足された行を緑・消えた行を赤で塗り、変わっていない行は前後 2 行だけ残して畳む。
/// </summary>
internal sealed class DiffViewer : UserControl
{
    private const int Context = 2;
    private readonly RichTextBox _box = Ui.Rich();

    public DiffViewer()
    {
        Dock = DockStyle.Fill;
        Controls.Add(_box);
    }

    public void Clear() => _box.Clear();

    public void ShowMessage(string text)
    {
        _box.Clear();
        _box.Line(text, color: Ui.Muted);
    }

    public void Show(string title, string subtitle, IReadOnlyList<FieldChange> fields, string? url = null)
    {
        _box.SuspendLayout();
        _box.Clear();
        _box.Line(title, Ui.Title, Ui.Accent);
        if (subtitle.Length > 0) _box.Line(subtitle, Ui.Small, Ui.Muted);
        if (url is not null) _box.Line(url, Ui.Small, Ui.Muted);
        _box.Line();

        foreach (var f in fields)
        {
            _box.Line("■ " + f.Label + (f.Minor ? "  (軽微)" : ""), Ui.Bold, f.Minor ? Ui.Muted : Ui.Accent);
            if (f.Multiline)
            {
                var lines = LineDiff.Compute(f.Before, f.After);
                _box.Line("  " + LineDiff.Summary(lines), Ui.Small, Ui.Muted);
                WriteLines(lines);
            }
            else
            {
                if (f.Before.Length > 0 || f.After.Length == 0) _box.Line("前: " + Show(f.Before), back: f.After.Length > 0 ? Ui.DelBack : null, indent: 12);
                if (f.After.Length > 0) _box.Line("後: " + Show(f.After), back: f.Before.Length > 0 ? Ui.AddBack : null, indent: 12);
            }

            _box.Line();
        }

        _box.SelectionStart = 0;
        _box.ScrollToCaret();
        _box.ResumeLayout();
    }

    public void Show(StagedRow row) =>
        Show(row.Diff.Name, $"{Labels.Of(row.Diff.Kind)}・{Labels.Of(row.Diff.Type)}{(row.Diff.IsMinor ? "・軽微" : "")}", row.Diff.Fields, row.Diff.Kind == Core.Model.ItemKind.Feature ? row.Diff.Key : null);

    public void Show(HistoryRow h) =>
        Show(h.Name, $"版 {h.VersionNo} ({h.CreatedAt:yyyy-MM-dd HH:mm} {Labels.Of(h.VersionKind)}・{h.CreatedBy})・{Labels.OfChange(h.ChangeType)}", h.Fields);

    private static string Show(string s) => s.Length == 0 ? "(空)" : s;

    private void WriteLines(List<DiffLine> lines)
    {
        var keep = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Op == LineOp.Same) continue;
            for (var j = Math.Max(0, i - Context); j <= Math.Min(lines.Count - 1, i + Context); j++) keep[j] = true;
        }

        var skipped = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!keep[i])
            {
                skipped++;
                continue;
            }

            if (skipped > 0)
            {
                _box.Line($"   … 同じ行 {skipped} 行 …", Ui.Small, Ui.Muted, indent: 12);
                skipped = 0;
            }

            var l = lines[i];
            switch (l.Op)
            {
                case LineOp.Added:
                    _box.Line("＋ " + l.Text, back: Ui.AddBack, indent: 12);
                    break;
                case LineOp.Deleted:
                    _box.Line("－ " + l.Text, color: Color.FromArgb(150, 30, 30), back: Ui.DelBack, indent: 12);
                    break;
                default:
                    _box.Line("　 " + l.Text, color: Ui.Muted, indent: 12);
                    break;
            }
        }

        if (skipped > 0) _box.Line($"   … 同じ行 {skipped} 行 …", Ui.Small, Ui.Muted, indent: 12);
    }
}
