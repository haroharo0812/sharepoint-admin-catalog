using System.Text;
using SpoCatalog.App.Controls;
using SpoCatalog.Core.Data;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;

namespace SpoCatalog.App.Panels;

/// <summary>
/// 機能カタログ。MS Learn の目次どおりの分類ツリーと一覧で SharePoint Online の全機能を見渡し、
/// 選んだ機能の概要・本文・変更履歴・把握状況を右側に出す。
/// </summary>
internal sealed class CatalogPanel : UserControl
{
    private readonly AppState _state;
    private readonly INavigator _nav;
    private readonly TextBox _search = Ui.Search("検索 (空白区切りで AND。タイトル・説明・見出し・本文・コマンドレット・メモ)", 380);
    private readonly ComboBox _status = Ui.Combo(130, "すべての状態", "未確認", "確認済み", "自社で利用中", "対象外", "要再確認", "重要度: 高");
    private readonly ComboBox _tag = Ui.Combo(190, "すべての目印");
    private readonly ComboBox _source = Ui.Combo(220, "すべての取得元");
    private readonly ComboBox _lang = Ui.Combo(90, "日本語", "英語");
    private readonly CheckBox _body = new() { Text = "本文も検索", Checked = true, AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly CheckBox _recent = new() { Text = "最新の版で変わったもの", AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly CheckBox _removed = new() { Text = "消えた項目も表示", AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly Label _count = Ui.Label("", Ui.Bold, Ui.Accent);
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, Font = Ui.Base, HideSelection = false, BorderStyle = BorderStyle.None };
    private readonly ListView _list = Ui.List(("機能 (記事)", 360), ("分類", 200), ("記事の日付", 90), ("把握状況", 90), ("重要度", 56), ("目印", 220), ("版", 40));
    private readonly TabControl _detailTabs = new() { Dock = DockStyle.Fill, Font = Ui.Base };
    private readonly RichTextBox _overview = Ui.Rich();
    private readonly ListView _cmdlets = Ui.List(("出てくるコマンドレット", 260), ("概要", 420));
    private readonly RichTextBox _bodyBox = Ui.Rich();
    private readonly ComboBox _bodyLang = Ui.Combo(90, "日本語", "英語");
    private readonly ItemHistoryPanel _history;
    private readonly NotePanel _note;
    private string? _category;
    private FeatureDef? _current;
    private bool _filling;

    public CatalogPanel(AppState state, INavigator nav)
    {
        _state = state;
        _nav = nav;
        Dock = DockStyle.Fill;
        _history = new ItemHistoryPanel(state);
        _note = new NotePanel(state);

        var bar = Ui.Bar();
        bar.Controls.AddRange([_search, _body, _status, _tag, _source, Ui.Label("表示"), _lang, _recent, _removed, _count,
            Ui.Button("一覧を CSV に書き出す…", (_, _) => ExportCsv())]);

        var treePanel = new Panel { Dock = DockStyle.Fill };
        treePanel.Controls.Add(_tree);
        treePanel.Controls.Add(new Label { Text = "分類 (MS Learn の目次)", Dock = DockStyle.Top, Height = 24, Font = Ui.Bold, ForeColor = Ui.Accent, Padding = new Padding(4, 4, 0, 0) });

        // 概要タブ: 上に操作ボタン、真ん中に概要、下に出てくるコマンドレット
        var ovBar = Ui.Bar();
        ovBar.BackColor = Color.White;
        ovBar.Controls.AddRange([
            Ui.Button("Learn で開く (日本語)", (_, _) => { if (_current is not null) Ui.OpenUrl(_current.UrlJa); }),
            Ui.Button("Learn で開く (英語)", (_, _) => { if (_current is not null) Ui.OpenUrl(_current.Key); }),
            Ui.Button("定義を手で直す…", (_, _) => Edit()),
        ]);
        var ovSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        ovSplit.Panel1.Controls.Add(_overview);
        ovSplit.Panel2.Controls.Add(_cmdlets);
        var ovPage = new TabPage("概要") { BackColor = Color.White };
        ovPage.Controls.Add(ovSplit);
        ovPage.Controls.Add(ovBar);
        _cmdlets.DoubleClick += (_, _) => { if (_cmdlets.SelectedItems.Count == 1) _nav.ShowCmdlet((string)_cmdlets.SelectedItems[0].Tag!); };

        var bodyBar = Ui.Bar();
        bodyBar.BackColor = Color.White;
        bodyBar.Controls.AddRange([Ui.Label("言語"), _bodyLang, Ui.Label("見出しは太字。検索語は黄色で示します。MS Learn の記事本文を取得時点のまま保存しています。", Ui.Small, Ui.Muted)]);
        var bodyPage = new TabPage("本文");
        bodyPage.Controls.Add(_bodyBox);
        bodyPage.Controls.Add(bodyBar);
        _bodyLang.SelectedIndexChanged += (_, _) => ShowBody();

        var histPage = new TabPage("変更履歴");
        histPage.Controls.Add(_history);
        var notePage = new TabPage("把握状況・メモ");
        notePage.Controls.Add(_note);
        _detailTabs.TabPages.AddRange([ovPage, bodyPage, histPage, notePage]);

        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        right.Panel1.Controls.Add(_list);
        right.Panel2.Controls.Add(_detailTabs);
        var main = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        main.Panel1.Controls.Add(treePanel);
        main.Panel2.Controls.Add(right);
        Controls.Add(main);
        Controls.Add(bar);
        Load += (_, _) =>
        {
            main.SplitterDistance = 300;
            right.SplitterDistance = Math.Max(500, right.Width * 46 / 100);
            ovSplit.SplitterDistance = Math.Max(200, ovSplit.Height - 190);
        };

        _list.Sortable();
        _search.TextChanged += (_, _) => RefillList();
        foreach (var c in new Control[] { _status, _tag, _source }) ((ComboBox)c).SelectedIndexChanged += (_, _) => RefillList();
        foreach (var c in new[] { _body, _recent }) c.CheckedChanged += (_, _) => RefillList();
        _removed.CheckedChanged += (_, _) => RefillAll(keepSelection: true);
        _lang.SelectedIndexChanged += (_, _) => { _bodyLang.SelectedIndex = _lang.SelectedIndex; RefillAll(); };
        _tree.AfterSelect += (_, e) => { _category = e.Node?.Tag as string; RefillList(); };
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is FeatureDef f) ShowDetail(f);
        };
        _detailTabs.SelectedIndexChanged += (_, _) => BindLazyTab();
        _state.Changed += () => { if (!IsDisposed) RefillAll(keepSelection: true); };
    }

    private bool English => _lang.SelectedIndex == 1;

    private string Cat(FeatureDef f) => English || f.CategoryJa.Length == 0 ? f.CategoryEn : f.CategoryJa;

    private string Title(FeatureDef f) => English ? f.TitleEn : f.DisplayTitle;

    public void RefillAll(bool keepSelection = false)
    {
        var selectedKey = keepSelection ? _current?.Key : null;
        _filling = true;
        var tags = FeatureAnalyzer.TagRules.Select(r => r.Tag).Concat(_state.Features.SelectMany(f => f.Tags)).Distinct().ToList();
        Reset(_tag, "すべての目印", tags);
        Reset(_source, "すべての取得元", _state.Features.Select(f => f.SourceName).Distinct().ToList());
        BuildTree();
        _filling = false;
        RefillList(selectedKey);
    }

    private static void Reset(ComboBox box, string all, List<string> items)
    {
        var keep = box.SelectedItem as string;
        box.BeginUpdate();
        box.Items.Clear();
        box.Items.Add(all);
        foreach (var i in items) box.Items.Add(i);
        box.SelectedItem = keep is not null && box.Items.Contains(keep) ? keep : all;
        box.EndUpdate();
    }

    private void BuildTree()
    {
        var keep = _category;
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        var visible = _state.Features.Where(f => _removed.Checked || !f.IsRemoved).ToList();
        var root = _tree.Nodes.Add($"すべて ({visible.Count})");
        root.Tag = null;
        var nodes = new Dictionary<string, TreeNode>();
        foreach (var f in visible)
        {
            var parts = Cat(f).Split(" > ", StringSplitOptions.RemoveEmptyEntries);
            var path = "";
            var parent = root;
            foreach (var p in parts)
            {
                path = path.Length == 0 ? p : path + " > " + p;
                if (!nodes.TryGetValue(path, out var node))
                {
                    node = parent.Nodes.Add(p);
                    node.Tag = path;
                    nodes[path] = node;
                }

                parent = node;
            }
        }

        foreach (var (path, node) in nodes)
        {
            var n = visible.Count(f => InCategory(f, path));
            node.Text = $"{node.Text} ({n})";
        }

        root.Expand();
        foreach (TreeNode n in root.Nodes) n.Expand();
        _tree.SelectedNode = keep is not null && nodes.TryGetValue(keep, out var k) ? k : root;
        _tree.EndUpdate();
        _category = _tree.SelectedNode?.Tag as string;
    }

    private bool InCategory(FeatureDef f, string prefix)
    {
        var c = Cat(f);
        return c == prefix || c.StartsWith(prefix + " > ", StringComparison.Ordinal);
    }

    /// <summary>ホームなどから絞り込んで開く。分類は日本語・英語どちらの分類の先頭一致でもよい。</summary>
    public void Filter(string? categoryPrefix, string? status)
    {
        _filling = true;
        _search.Text = "";
        _tag.SelectedIndex = 0;
        _source.SelectedIndex = 0;
        _status.SelectedItem = status is not null && _status.Items.Contains(status) ? status : "すべての状態";
        _filling = false;
        if (categoryPrefix is null)
        {
            _tree.SelectedNode = _tree.Nodes.Count > 0 ? _tree.Nodes[0] : null;
        }
        else
        {
            var node = FindNode(_tree.Nodes, categoryPrefix);
            if (node is not null) _tree.SelectedNode = node;
        }

        _category = _tree.SelectedNode?.Tag as string;
        RefillList();
    }

    private static TreeNode? FindNode(TreeNodeCollection nodes, string path)
    {
        foreach (TreeNode n in nodes)
        {
            if (n.Tag as string == path) return n;
            if (FindNode(n.Nodes, path) is { } hit) return hit;
        }

        return null;
    }

    public void Select(string key)
    {
        if (!_state.FeatureByKey.TryGetValue(key, out var f)) return;
        if (f.IsRemoved && !_removed.Checked) _removed.Checked = true;
        if (!Matches(f, Terms()))
        {
            _filling = true;
            _search.Text = "";
            _status.SelectedIndex = 0;
            _tag.SelectedIndex = 0;
            _source.SelectedIndex = 0;
            _recent.Checked = false;
            _filling = false;
            _tree.SelectedNode = _tree.Nodes.Count > 0 ? _tree.Nodes[0] : null;
            _category = null;
        }

        RefillList(key);
    }

    internal void ShowTab(int index) => _detailTabs.SelectedIndex = index;

    internal void SearchFor(string text) => _search.Text = text;

    private string[] Terms() => _search.Text.Split(' ', '　').Where(t => t.Length > 0).ToArray();

    private bool Matches(FeatureDef f, string[] terms)
    {
        if (f.IsRemoved && !_removed.Checked) return false;
        if (_category is not null && !InCategory(f, _category)) return false;
        if (_tag.SelectedIndex > 0 && !f.Tags.Contains((string)_tag.SelectedItem!)) return false;
        if (_source.SelectedIndex > 0 && f.SourceName != (string)_source.SelectedItem!) return false;
        if (_recent.Checked && !_state.ChangedInLatest(ItemKind.Feature, f.Key)) return false;
        if (_status.SelectedIndex > 0)
        {
            var n = _state.NoteOf(ItemKind.Feature, f.Key);
            var ok = _status.SelectedIndex switch
            {
                1 => n.Status == NoteStatus.Unreviewed,
                2 => n.Status == NoteStatus.Reviewed,
                3 => n.Status == NoteStatus.InUse,
                4 => n.Status == NoteStatus.NotApplicable,
                5 => n.NeedsRecheck,
                6 => n.Importance == Importance.High,
                _ => true,
            };
            if (!ok) return false;
        }

        if (terms.Length == 0) return true;
        var note = _state.NoteOf(ItemKind.Feature, f.Key);
        foreach (var t in terms)
        {
            bool Has(string s) => s.Contains(t, StringComparison.OrdinalIgnoreCase);
            var hit = Has(f.TitleJa) || Has(f.TitleEn) || Has(f.DescriptionJa) || Has(f.DescriptionEn) || Has(f.CategoryJa) || Has(f.CategoryEn)
                      || f.SectionsJa.Any(Has) || f.SectionsEn.Any(Has) || f.Cmdlets.Any(Has) || f.Tags.Any(Has) || Has(f.AdminSummary)
                      || Has(note.Memo) || Has(note.OwnSetting) || Has(f.Key)
                      || (_body.Checked && (Has(f.BodyJa) || Has(f.BodyEn)));
            if (!hit) return false;
        }

        return true;
    }

    private void RefillList(string? selectKey = null)
    {
        if (_filling) return;
        selectKey ??= _current?.Key;
        var terms = Terms();
        var rows = _state.Features.Where(f => Matches(f, terms)).ToList();
        _list.ListViewItemSorter = null;
        _list.Fill(rows.Select(f =>
        {
            var note = _state.NoteOf(ItemKind.Feature, f.Key);
            var it = Ui.Item(f, Title(f), Cat(f).Split(" > ").LastOrDefault() ?? "", f.MsDate, _state.StatusText(ItemKind.Feature, f.Key),
                Labels.Of(note.Importance), string.Join("・", f.Tags),
                _state.LastChanged.TryGetValue((ItemKind.Feature, f.Key), out var v) ? v.ToString() : "");
            if (f.IsRemoved) it.ForeColor = Color.Gray;
            else if (note.NeedsRecheck) it.BackColor = Ui.WarnBack;
            else if (_state.ChangedInLatest(ItemKind.Feature, f.Key)) it.BackColor = Ui.AccentLight;
            return it;
        }));
        _count.Text = $"{rows.Count} 件";
        var target = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => ((FeatureDef)i.Tag!).Key == selectKey) ?? (_list.Items.Count > 0 ? _list.Items[0] : null);
        if (target is not null)
        {
            target.Selected = true;
            target.EnsureVisible();
        }
        else
        {
            _current = null;
            _overview.Clear();
        }
    }

    private void ShowDetail(FeatureDef f)
    {
        _current = f;
        var o = _overview;
        o.SuspendLayout();
        o.Clear();
        o.Line(f.DisplayTitle, Ui.Title, Ui.Accent);
        if (f.TitleJa.Length > 0 && f.TitleJa != f.TitleEn) o.Line(f.TitleEn, Ui.Base, Ui.Muted);
        if (f.IsRemoved) o.Line("この機能の記事は MS Learn の目次から消えました (履歴として残しています)。", Ui.Bold, Ui.Warn, Ui.WarnBack);
        if (f.TocOnly) o.Line("この記事は取得時にページを開けませんでした (目次の情報だけです)。", Ui.Bold, Ui.Warn, Ui.WarnBack);
        var note = _state.NoteOf(ItemKind.Feature, f.Key);
        if (note.NeedsRecheck) o.Line("要再確認: " + note.RecheckReason, Ui.Bold, Ui.Warn, Ui.WarnBack);
        o.Line();
        Field("分類", f.CategoryJa.Length > 0 ? f.CategoryJa + "\n" + f.CategoryEn : f.CategoryEn);
        Field("説明", (f.DescriptionJa.Length > 0 ? f.DescriptionJa + "\n" : "") + f.DescriptionEn);
        Field("記事の日付", $"{f.MsDate ?? "-"} (ms.date)・最終更新 {f.UpdatedAt ?? "-"}・種類 {f.Topic ?? "-"}・取得元 {f.SourceName}");
        Field("目印", f.Tags.Count == 0 ? "なし" : string.Join("・", f.Tags) + "  ※本文にその語があることを示す目印です");
        if (f.ManualFields.Count > 0) Field("手で直した欄", string.Join("・", f.ManualFields.Select(Core.Diff.DiffEngine.FeatureFieldLabel)) + " (Learn から取得しても上書きしません)");
        if (f.AdminSummary.Length > 0)
        {
            o.Line("管理者の補足", Ui.Bold, Ui.Accent);
            o.Line(f.AdminSummary, back: Ui.AccentLight, indent: 12);
            o.Line();
        }

        o.Line("この記事で扱う内容 (見出し)", Ui.Bold, Ui.Accent);
        var ja = f.SectionsJa;
        var en = f.SectionsEn;
        for (var i = 0; i < Math.Max(ja.Count, en.Count); i++)
        {
            var j = i < ja.Count ? ja[i] : "";
            var e = i < en.Count ? en[i] : "";
            o.Line($"{i + 1}. {(English || j.Length == 0 ? e : j)}", indent: 12);
            if (!English && j.Length > 0 && e.Length > 0 && j != e) o.Line("    " + e, Ui.Small, Ui.Muted, indent: 12);
        }

        if (ja.Count == 0 && en.Count == 0) o.Line("(見出しなし)", color: Ui.Muted, indent: 12);
        o.Line();

        var dated = FeatureAnalyzer.DatedLines(LineSplit(f.BodyEn)).Take(15).ToList();
        if (dated.Count > 0)
        {
            o.Line("日付の書かれた記述 (提供開始・終了などの時期の手掛かり。英語の本文から)", Ui.Bold, Ui.Accent);
            foreach (var d in dated) o.Line("・" + d, indent: 12);
            o.Line();
        }

        o.Line("URL", Ui.Bold, Ui.Accent);
        o.Line(f.UrlJa, Ui.Small, indent: 12);
        o.Line(f.Key, Ui.Small, indent: 12);
        if (f.FinalUrl is not null) o.Line("転送先: " + f.FinalUrl, Ui.Small, Ui.Muted, indent: 12);
        o.SelectionStart = 0;
        o.ScrollToCaret();
        o.ResumeLayout();

        _cmdlets.Fill(f.Cmdlets.Select(c => Ui.Item(c, c, _state.CmdletByName.TryGetValue(c, out var d) ? d.Synopsis : "(モジュールの一覧に無い名前)")));
        BindLazyTab();

        void Field(string label, string text)
        {
            o.Line(label, Ui.Bold, Ui.Accent);
            o.Line(text, indent: 12);
            o.Line();
        }
    }

    private static IEnumerable<string> LineSplit(string s) => s.Split('\n');

    /// <summary>本文・履歴・把握状況は開いているタブだけ読み込む。</summary>
    private void BindLazyTab()
    {
        if (_current is null) return;
        switch (_detailTabs.SelectedIndex)
        {
            case 1: ShowBody(); break;
            case 2: _history.Bind(ItemKind.Feature, _current.Key); break;
            case 3: _note.Bind(ItemKind.Feature, _current.Key); break;
        }
    }

    private void ShowBody()
    {
        if (_current is null) return;
        var b = _bodyBox;
        b.SuspendLayout();
        b.Clear();
        var text = _bodyLang.SelectedIndex == 1 || _current.BodyJa.Length == 0 ? _current.BodyEn : _current.BodyJa;
        b.Line(_bodyLang.SelectedIndex == 1 ? _current.TitleEn : _current.DisplayTitle, Ui.Title, Ui.Accent);
        if (_bodyLang.SelectedIndex == 0 && _current.BodyJa.Length == 0) b.Line("(日本語版の本文はありません。英語版を表示しています)", Ui.Small, Ui.Muted);
        b.Line();
        foreach (var line in LineSplit(text))
        {
            if (line.StartsWith("## ")) { b.Line(); b.Line(line[3..], Ui.Title); }
            else if (line.StartsWith("### ")) b.Line(line[4..], Ui.Bold, Ui.Accent);
            else if (line.StartsWith("#### ")) b.Line(line[5..], Ui.Bold);
            else if (line.StartsWith('・')) b.Line(line, indent: 16);
            else if (line is "Note" or "注意" or "注" or "Important" or "重要" or "Tip" or "ヒント" or "Warning" or "警告" or "Caution")
                b.Line(line, Ui.Bold, Ui.Warn);
            else b.Line(line);
        }

        foreach (var t in Terms())
        {
            var start = 0;
            while (start < b.TextLength && b.Find(t, start, RichTextBoxFinds.None) is var i and >= 0)
            {
                b.SelectionBackColor = Color.FromArgb(255, 240, 120);
                start = i + t.Length;
            }
        }

        b.SelectionStart = 0;
        b.SelectionLength = 0;
        b.ScrollToCaret();
        b.ResumeLayout();
    }

    private void Edit()
    {
        if (_current is null) return;
        using var dlg = new Dialogs.EditFeatureDialog(_current);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var v = _state.Repo.SaveManualEdit(_current.Key, dlg.Values, dlg.AdminSummary, dlg.Release, dlg.Comment, Core.Sync.SyncService.CurrentUser);
            if (v is null)
            {
                Ui.Error(this, "変わった欄がないため保存しませんでした。");
                return;
            }

            _state.ReloadAndNotify();
        }
        catch (Exception ex)
        {
            Ui.Error(this, "保存できませんでした: " + ex.Message);
        }
    }

    private void ExportCsv()
    {
        using var dlg = new SaveFileDialog { Filter = "CSV (UTF-8)|*.csv", FileName = $"SharePoint機能一覧_{DateTime.Now:yyyyMMdd}.csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var sb = new StringBuilder();
        sb.AppendLine(Csv("タイトル (日本語)", "タイトル (英語)", "分類 (日本語)", "分類 (英語)", "説明 (日本語)", "説明 (英語)", "記事の日付", "目印", "出てくるコマンドレット",
            "把握状況", "重要度", "メモ", "自社の設定値", "管理者の補足", "URL (日本語)", "URL (英語)", "状態"));
        foreach (ListViewItem it in _list.Items)
        {
            var f = (FeatureDef)it.Tag!;
            var n = _state.NoteOf(ItemKind.Feature, f.Key);
            sb.AppendLine(Csv(f.TitleJa, f.TitleEn, f.CategoryJa, f.CategoryEn, f.DescriptionJa, f.DescriptionEn, f.MsDate ?? "", string.Join("・", f.Tags),
                string.Join(" ", f.Cmdlets), _state.StatusText(ItemKind.Feature, f.Key), Labels.Of(n.Importance), n.Memo, n.OwnSetting, f.AdminSummary,
                f.UrlJa, f.Key, f.IsRemoved ? "目次から消えた" : ""));
        }

        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        MessageBox.Show(this, $"{_list.Items.Count} 件を書き出しました。\n{dlg.FileName}", "CSV に書き出し");
    }

    internal static string Csv(params string[] cells) =>
        string.Join(",", cells.Select(c => "\"" + (c ?? "").Replace("\"", "\"\"") + "\""));
}
