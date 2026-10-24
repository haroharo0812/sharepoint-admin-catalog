using SpoCatalog.App.Controls;
using SpoCatalog.Core.Data;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

namespace SpoCatalog.App.Panels;

/// <summary>
/// SharePoint Online 管理シェルのコマンドレット一覧。構文・パラメーター (型・必須・説明) と、
/// そのコマンドレットが出てくる機能の記事を見せる。Set-SPOTenant のパラメーターはテナント全体の設定の一覧として読める。
/// </summary>
internal sealed class CmdletPanel : UserControl
{
    private readonly AppState _state;
    private readonly INavigator _nav;
    private readonly TextBox _search = Ui.Search("検索 (名前・概要・パラメーター名・パラメーターの説明)", 340);
    private readonly ComboBox _verb = Ui.Combo(120, "すべての動詞");
    private readonly ComboBox _status = Ui.Combo(130, "すべての状態", "未確認", "確認済み", "自社で利用中", "対象外", "要再確認");
    private readonly CheckBox _removed = new() { Text = "消えた項目も表示", AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly Label _count = Ui.Label("", Ui.Bold, Ui.Accent);
    private readonly ListView _list = Ui.List(("コマンドレット", 290), ("概要", 360), ("パラメーター", 80), ("更新日", 90), ("把握状況", 90));
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Font = Ui.Base };
    private readonly RichTextBox _overview = Ui.Rich();
    private readonly TextBox _paramSearch = Ui.Search("パラメーターを絞り込む", 240);
    private readonly ListView _params = Ui.List(("パラメーター", 260), ("型", 160), ("必須", 46), ("説明", 600));
    private readonly RichTextBox _paramDetail = Ui.Rich();
    private readonly ListView _features = Ui.List(("このコマンドレットが出てくる機能の記事", 420), ("分類", 360));
    private readonly TextBox _summary = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = Ui.Base };
    private readonly ItemHistoryPanel _history;
    private readonly NotePanel _note;
    private CmdletDef? _current;

    public CmdletPanel(AppState state, INavigator nav)
    {
        _state = state;
        _nav = nav;
        Dock = DockStyle.Fill;
        _history = new ItemHistoryPanel(state);
        _note = new NotePanel(state);

        var bar = Ui.Bar();
        bar.Controls.AddRange([_search, _verb, _status, _removed, _count, Ui.Button("パラメーター一覧を CSV に書き出す…", (_, _) => ExportCsv())]);

        // 概要: 上に説明と構文、下に管理者の補足
        var ovBar = Ui.Bar();
        ovBar.BackColor = Color.White;
        ovBar.Controls.AddRange([
            Ui.Button("Learn で開く", (_, _) => { if (_current is not null) Ui.OpenUrl(_current.Url); }),
            Ui.Button("補足を保存", (_, _) => SaveSummary()),
            Ui.Label("管理者の補足は下の欄に書きます (日本語の要約・自社での使い方など。保存すると版が増えます)", Ui.Small, Ui.Muted),
        ]);
        var ovSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        ovSplit.Panel1.Controls.Add(_overview);
        ovSplit.Panel2.Controls.Add(_summary);
        var ovPage = new TabPage("概要・構文") { BackColor = Color.White };
        ovPage.Controls.Add(ovSplit);
        ovPage.Controls.Add(ovBar);

        var pBar = Ui.Bar();
        pBar.BackColor = Color.White;
        pBar.Controls.Add(_paramSearch);
        var pSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        pSplit.Panel1.Controls.Add(_params);
        pSplit.Panel2.Controls.Add(_paramDetail);
        var paramPage = new TabPage("パラメーター");
        paramPage.Controls.Add(pSplit);
        paramPage.Controls.Add(pBar);
        _paramSearch.TextChanged += (_, _) => FillParams();
        _params.SelectedIndexChanged += (_, _) =>
        {
            if (_params.SelectedItems.Count != 1 || _params.SelectedItems[0].Tag is not ParamDef p) return;
            _paramDetail.Clear();
            _paramDetail.Line("-" + p.Name, Ui.Title, Ui.Accent);
            _paramDetail.Line($"型 {p.Type}{(p.Required ? "・必須 (いずれかのパラメーター セットで)" : "")}", Ui.Small, Ui.Muted);
            _paramDetail.Line();
            _paramDetail.Line(p.Description);
        };
        _params.Sortable();

        var featPage = new TabPage("出てくる機能");
        featPage.Controls.Add(_features);
        _features.DoubleClick += (_, _) => { if (_features.SelectedItems.Count == 1) _nav.ShowFeature((string)_features.SelectedItems[0].Tag!); };
        var histPage = new TabPage("変更履歴");
        histPage.Controls.Add(_history);
        var notePage = new TabPage("把握状況・メモ");
        notePage.Controls.Add(_note);
        _tabs.TabPages.AddRange([ovPage, paramPage, featPage, histPage, notePage]);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        split.Panel1.Controls.Add(_list);
        split.Panel2.Controls.Add(_tabs);
        Controls.Add(split);
        Controls.Add(bar);
        Load += (_, _) =>
        {
            split.SplitterDistance = Math.Max(520, split.Width * 42 / 100);
            ovSplit.SplitterDistance = Math.Max(240, ovSplit.Height - 170);
            pSplit.SplitterDistance = Math.Max(240, pSplit.Height - 200);
        };

        _list.Sortable();
        _search.TextChanged += (_, _) => Refill();
        _verb.SelectedIndexChanged += (_, _) => Refill();
        _status.SelectedIndexChanged += (_, _) => Refill();
        _removed.CheckedChanged += (_, _) => Refill();
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItems.Count == 1 && _list.SelectedItems[0].Tag is CmdletDef c) ShowDetail(c);
        };
        _tabs.SelectedIndexChanged += (_, _) => BindLazy();
        _state.Changed += () => { if (!IsDisposed) RefillAll(); };
    }

    public void RefillAll()
    {
        var keep = _verb.SelectedItem as string;
        _verb.BeginUpdate();
        _verb.Items.Clear();
        _verb.Items.Add("すべての動詞");
        foreach (var v in _state.Cmdlets.Select(c => c.Verb).Distinct().Order()) _verb.Items.Add(v);
        _verb.SelectedItem = keep is not null && _verb.Items.Contains(keep) ? keep : "すべての動詞";
        _verb.EndUpdate();
        Refill();
    }

    public void Select(string name)
    {
        if (!_state.CmdletByName.ContainsKey(name)) return;
        _search.Text = "";
        _verb.SelectedIndex = 0;
        _status.SelectedIndex = 0;
        Refill(name);
    }

    private void Refill(string? select = null)
    {
        select ??= _current?.Name;
        var terms = _search.Text.Split(' ', '　').Where(t => t.Length > 0).ToArray();
        var rows = _state.Cmdlets.Where(c =>
        {
            if (c.IsRemoved && !_removed.Checked) return false;
            if (_verb.SelectedIndex > 0 && c.Verb != (string)_verb.SelectedItem!) return false;
            if (_status.SelectedIndex > 0)
            {
                var n = _state.NoteOf(ItemKind.Cmdlet, c.Name);
                var ok = _status.SelectedIndex switch
                {
                    1 => n.Status == NoteStatus.Unreviewed,
                    2 => n.Status == NoteStatus.Reviewed,
                    3 => n.Status == NoteStatus.InUse,
                    4 => n.Status == NoteStatus.NotApplicable,
                    5 => n.NeedsRecheck,
                    _ => true,
                };
                if (!ok) return false;
            }

            return terms.All(t => c.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || c.Synopsis.Contains(t, StringComparison.OrdinalIgnoreCase)
                                  || c.Description.Contains(t, StringComparison.OrdinalIgnoreCase) || c.AdminSummary.Contains(t, StringComparison.OrdinalIgnoreCase)
                                  || c.Parameters.Any(p => p.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || p.Description.Contains(t, StringComparison.OrdinalIgnoreCase)));
        }).ToList();
        _list.ListViewItemSorter = null;
        _list.Fill(rows.Select(c =>
        {
            var it = Ui.Item(c, c.Name, c.Synopsis, c.Parameters.Count.ToString(), c.UpdatedAt, _state.StatusText(ItemKind.Cmdlet, c.Name));
            if (c.IsRemoved) it.ForeColor = Color.Gray;
            else if (_state.NoteOf(ItemKind.Cmdlet, c.Name).NeedsRecheck) it.BackColor = Ui.WarnBack;
            else if (_state.ChangedInLatest(ItemKind.Cmdlet, c.Name)) it.BackColor = Ui.AccentLight;
            return it;
        }));
        _count.Text = $"{rows.Count} 個";
        var target = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => ((CmdletDef)i.Tag!).Name == select) ?? (_list.Items.Count > 0 ? _list.Items[0] : null);
        if (target is not null)
        {
            target.Selected = true;
            target.EnsureVisible();
        }
    }

    private void ShowDetail(CmdletDef c)
    {
        _current = c;
        var o = _overview;
        o.SuspendLayout();
        o.Clear();
        o.Line(c.Name, Ui.Title, Ui.Accent);
        if (c.IsRemoved) o.Line("このコマンドレットはモジュールの一覧から消えました (履歴として残しています)。", Ui.Bold, Ui.Warn, Ui.WarnBack);
        if (c.TocOnly) o.Line("取得時にページを開けませんでした (一覧の情報だけです)。", Ui.Bold, Ui.Warn, Ui.WarnBack);
        var note = _state.NoteOf(ItemKind.Cmdlet, c.Name);
        if (note.NeedsRecheck) o.Line("要再確認: " + note.RecheckReason, Ui.Bold, Ui.Warn, Ui.WarnBack);
        o.Line();
        o.Line("概要", Ui.Bold, Ui.Accent);
        o.Line(c.Synopsis, indent: 12);
        o.Line();
        if (c.Description.Length > 0 && c.Description != c.Synopsis)
        {
            o.Line("説明", Ui.Bold, Ui.Accent);
            o.Line(c.Description, indent: 12);
            o.Line();
        }

        o.Line($"パラメーター {c.Parameters.Count} 個 (必須があるもの {c.Parameters.Count(p => p.Required)} 個)・ページの更新 {c.UpdatedAt ?? "-"}", Ui.Small, Ui.Muted);
        o.Line();
        o.Line("構文", Ui.Bold, Ui.Accent);
        o.Line(c.Syntax.Length == 0 ? "(構文なし)" : c.Syntax, Ui.Mono);
        o.Line();
        o.Line(c.Url, Ui.Small, Ui.Muted);
        o.SelectionStart = 0;
        o.ScrollToCaret();
        o.ResumeLayout();
        _summary.Text = c.AdminSummary;
        FillParams();
        _features.Fill((_state.FeaturesByCmdlet.GetValueOrDefault(c.Name) ?? []).Select(f => Ui.Item(f.Key, f.DisplayTitle, f.DisplayCategory)));
        BindLazy();
    }

    internal void ShowTab(int index) => _tabs.SelectedIndex = index;

    private void FillParams()
    {
        if (_current is null) return;
        var t = _paramSearch.Text.Trim();
        _params.Fill(_current.Parameters
            .Where(p => t.Length == 0 || p.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || p.Description.Contains(t, StringComparison.OrdinalIgnoreCase))
            .Select(p => Ui.Item(p, "-" + p.Name, p.Type, p.Required ? "必須" : "", p.Description.Replace("\n", " "))));
        if (_params.Items.Count > 0) _params.Items[0].Selected = true;
        else _paramDetail.Clear();
    }

    private void BindLazy()
    {
        if (_current is null) return;
        if (_tabs.SelectedIndex == 3) _history.Bind(ItemKind.Cmdlet, _current.Name);
        if (_tabs.SelectedIndex == 4) _note.Bind(ItemKind.Cmdlet, _current.Name);
    }

    private void SaveSummary()
    {
        if (_current is null) return;
        try
        {
            var v = _state.Repo.SaveCmdletSummary(_current.Name, _summary.Text, "コマンドレットの補足を編集", SyncService.CurrentUser);
            if (v is null) return;
            _state.ReloadAndNotify();
        }
        catch (Exception ex)
        {
            Ui.Error(this, "保存できませんでした: " + ex.Message);
        }
    }

    private void ExportCsv()
    {
        using var dlg = new SaveFileDialog { Filter = "CSV (UTF-8)|*.csv", FileName = $"SharePointコマンドレット_パラメーター_{DateTime.Now:yyyyMMdd}.csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(CatalogPanel.Csv("コマンドレット", "概要", "パラメーター", "型", "必須", "パラメーターの説明", "URL"));
        foreach (ListViewItem it in _list.Items)
        {
            var c = (CmdletDef)it.Tag!;
            if (c.Parameters.Count == 0) sb.AppendLine(CatalogPanel.Csv(c.Name, c.Synopsis, "", "", "", "", c.Url));
            foreach (var p in c.Parameters) sb.AppendLine(CatalogPanel.Csv(c.Name, c.Synopsis, "-" + p.Name, p.Type, p.Required ? "必須" : "", p.Description, c.Url));
        }

        File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));
        MessageBox.Show(this, $"{_list.Items.Count} 個のコマンドレットを書き出しました。\n{dlg.FileName}", "CSV に書き出し");
    }
}
