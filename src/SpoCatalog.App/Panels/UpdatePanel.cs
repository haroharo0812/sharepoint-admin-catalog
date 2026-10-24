using SpoCatalog.App.Controls;
using SpoCatalog.Core.Data;
using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

namespace SpoCatalog.App.Panels;

/// <summary>
/// 定義の手動更新。①MS Learn から最新を取得 → ②差分を 1 件ずつ確かめて反映するものを選ぶ → ③反映して新しい版にする。
/// 取得しただけでは現在値は変わらない。反映しない差分は「破棄」すれば記録だけが残る。
/// </summary>
internal sealed class UpdatePanel : UserControl
{
    private readonly AppState _state;
    private readonly INavigator _nav;
    private readonly CheckBox _features = new() { Text = "機能 (記事)", Checked = true, AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly CheckBox _cmdlets = new() { Text = "コマンドレット", Checked = true, AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly CheckBox _ja = new() { Text = "日本語版も取得", Checked = true, AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly CheckBox _jaChanged = new() { Text = "日本語版は英語版が変わった記事だけ", Checked = true, AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly NumericUpDown _parallel = new() { Minimum = 1, Maximum = 12, Value = 4, Width = 50, Margin = new Padding(3, 6, 3, 3) };
    private readonly Button _fetch;
    private readonly Button _cancel;
    private readonly ProgressBar _progress = new() { Width = 260, Height = 20, Margin = new Padding(8, 8, 3, 3) };
    private readonly Label _progressText = Ui.Label("", Ui.Small, Ui.Muted);
    private readonly Label _runInfo = new() { Dock = DockStyle.Top, AutoSize = false, Height = 58, Font = Ui.Base, Padding = new Padding(8, 6, 8, 4), BackColor = Ui.AccentLight };
    private readonly ComboBox _type = Ui.Combo(150, "反映の対象 (既定)", "追加", "変更", "削除", "復活", "取得失敗", "付随情報のみ", "すべて");
    private readonly ComboBox _kind = Ui.Combo(170, "機能とコマンドレット", "機能だけ", "コマンドレットだけ");
    private readonly CheckBox _minor = new() { Text = "軽微な変化 (日本語訳・分類・目印だけ) も表示", Checked = true, AutoSize = true, Margin = new Padding(6, 8, 3, 3), Font = Ui.Base };
    private readonly Label _count = Ui.Label("", Ui.Bold, Ui.Accent);
    private readonly ListView _list = Ui.List(("反映", 50), ("種類", 80), ("区分", 100), ("名前", 380), ("変わった欄", 420));
    private readonly DiffViewer _diff = new();
    private readonly TextBox _comment = new() { Width = 520, Font = Ui.Base, PlaceholderText = "反映のコメント (例: 2026-10 の定期確認。SAM の新機能を確認済み)", Margin = new Padding(3, 5, 3, 3) };
    private readonly Button _apply;
    private readonly Button _discard;
    private List<StagedRow> _rows = [];
    private CancellationTokenSource? _cts;
    private bool _filling;

    public UpdatePanel(AppState state, INavigator nav)
    {
        _state = state;
        _nav = nav;
        Dock = DockStyle.Fill;
        _fetch = Ui.Primary("① MS Learn から最新を取得", async (_, _) => await FetchAsync());
        _cancel = Ui.Button("中断", (_, _) => _cts?.Cancel());
        _cancel.Enabled = false;
        _apply = Ui.Primary("③ 選んだ差分を反映して新しい版を作る", (_, _) => Apply());
        _discard = Ui.Button("この取得を破棄", (_, _) => Discard());

        var fetchBar = Ui.Bar();
        fetchBar.Controls.AddRange([Ui.Label("取得する範囲", Ui.Bold), _features, _cmdlets, _ja, _jaChanged, Ui.Label("同時取得数"), _parallel, _fetch, _cancel, _progress, _progressText]);
        var help = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 40,
            ForeColor = Ui.Muted,
            Font = Ui.Small,
            Padding = new Padding(8, 2, 8, 2),
            Text = "取得しても定義はまだ変わりません。② 下の一覧で差分を 1 件ずつ確かめ、反映するものに印を付けてから ③ を押すと新しい版になり、更新履歴に残ります。" +
                   "全部を取ると約 1,300 ページ (1〜3 分) です。Learn から「待て」(429) と言われたら自動で待って取り直します。目次が取れなかった取得元の項目は「削除」と判定しません。手で直した欄は上書きしません。",
        };

        var filterBar = Ui.Bar();
        filterBar.Controls.AddRange([Ui.Label("② 差分の確認", Ui.Bold), _type, _kind, _minor,
            Ui.Button("表示中をすべて選ぶ", (_, _) => SelectVisible(true)), Ui.Button("表示中をすべて外す", (_, _) => SelectVisible(false)),
            Ui.Button("軽微な変化を外す", (_, _) => SelectMinor(false)), _count]);

        var applyBar = Ui.Bar(DockStyle.Bottom);
        applyBar.Controls.AddRange([Ui.Label("コメント"), _comment, _apply, _discard]);

        _list.CheckBoxes = true;
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        split.Panel1.Controls.Add(_list);
        split.Panel2.Controls.Add(_diff);
        Load += (_, _) => split.SplitterDistance = Math.Max(560, split.Width * 50 / 100);

        Controls.Add(split);
        Controls.Add(filterBar);
        Controls.Add(_runInfo);
        Controls.Add(help);
        Controls.Add(fetchBar);
        Controls.Add(applyBar);

        _type.SelectedIndexChanged += (_, _) => FillList();
        _kind.SelectedIndexChanged += (_, _) => FillList();
        _minor.CheckedChanged += (_, _) => FillList();
        _ja.CheckedChanged += (_, _) => _jaChanged.Enabled = _ja.Checked;
        _list.ItemCheck += OnItemCheck;
        _list.SelectedIndexChanged += (_, _) => ShowSelected();
        _list.Sortable();
        _state.Changed += () => { if (!IsDisposed && _cts is null) Bind(); };
    }

    public bool Busy => _cts is not null;

    public void Bind()
    {
        var run = _state.PendingRun;
        _rows = run is null ? [] : _state.Repo.GetStaged(run.RunId, includeBodies: false);
        if (run is null)
        {
            var last = _state.LastRun;
            _runInfo.Text = last is null
                ? "確認待ちの取得はありません。「① MS Learn から最新を取得」を押すと、今の定義と比べた差分がここに出ます。"
                : $"確認待ちの取得はありません。前回の取得: RunId {last.RunId}・{last.StartedAt:yyyy-MM-dd HH:mm}・{Labels.Of(last.Status)}・{last.Options}" +
                  (last.Message.Length > 0 ? "\n" + last.Message.Replace("\n", " / ") : "");
        }
        else
        {
            var defs = _rows.Where(r => r.Diff.DefaultSelected).ToList();
            _runInfo.Text = $"確認待ち: RunId {run.RunId}・{run.StartedAt:yyyy-MM-dd HH:mm} 取得 ({run.CreatedBy})・{run.Options}・{run.Tried} ページ中 失敗 {run.Failed}\n" +
                            $"追加 {defs.Count(r => r.Diff.Type == ChangeType.Added)}・変更 {defs.Count(r => r.Diff.Type == ChangeType.Changed)} (うち軽微 {defs.Count(r => r.Diff.IsMinor)})・" +
                            $"削除 {defs.Count(r => r.Diff.Type == ChangeType.Removed)}・復活 {defs.Count(r => r.Diff.Type == ChangeType.Restored)}・" +
                            $"取得失敗 {_rows.Count(r => r.Diff.Type == ChangeType.FetchFailed)}・付随情報のみ {_rows.Count(r => r.Diff.Type == ChangeType.MetaOnly)}" +
                            (run.Message.Length > 0 ? "\n" + run.Message.Replace("\n", " / ") : "");
        }

        _apply.Enabled = _discard.Enabled = run is not null;
        FillList();
    }

    private void FillList()
    {
        _filling = true;
        var rows = _rows.Where(r =>
        {
            var d = r.Diff;
            var typeOk = _type.SelectedIndex switch
            {
                0 => d.DefaultSelected,
                1 => d.Type == ChangeType.Added,
                2 => d.Type == ChangeType.Changed,
                3 => d.Type == ChangeType.Removed,
                4 => d.Type == ChangeType.Restored,
                5 => d.Type == ChangeType.FetchFailed,
                6 => d.Type == ChangeType.MetaOnly,
                _ => true,
            };
            var kindOk = _kind.SelectedIndex switch
            {
                1 => d.Kind == ItemKind.Feature,
                2 => d.Kind == ItemKind.Cmdlet,
                _ => true,
            };
            return typeOk && kindOk && (_minor.Checked || !d.IsMinor);
        }).ToList();

        _list.ListViewItemSorter = null;
        _list.Fill(rows.Select(r =>
        {
            var it = Ui.Item(r, "", Labels.Of(r.Diff.Type) + (r.Diff.IsMinor ? " (軽微)" : ""), Labels.Of(r.Diff.Kind), r.Diff.Name, r.Diff.FieldSummary);
            it.Checked = r.Selected && r.Diff.Applicable && r.Diff.Type != ChangeType.MetaOnly;
            it.ForeColor = r.Diff.Applicable && r.Diff.Type != ChangeType.MetaOnly ? (r.Diff.IsMinor ? Ui.Muted : SystemColors.ControlText) : Color.Gray;
            it.BackColor = r.Diff.Type switch
            {
                ChangeType.Added or ChangeType.Restored => Ui.AddBack,
                ChangeType.Removed => Ui.DelBack,
                ChangeType.FetchFailed => Ui.WarnBack,
                _ => Color.White,
            };
            return it;
        }));
        _filling = false;
        UpdateCount();
        if (_list.Items.Count > 0) _list.Items[0].Selected = true;
        else _diff.ShowMessage(_rows.Count == 0 ? "差分はありません。" : "この絞り込みに当たる差分はありません。");
    }

    /// <summary>画面撮影用: 範囲を決めて「① MS Learn から最新を取得」と同じ処理を走らせる。</summary>
    internal Task FetchForShotsAsync(bool features, bool cmdlets, bool japanese)
    {
        _features.Checked = features;
        _cmdlets.Checked = cmdlets;
        _ja.Checked = japanese;
        return FetchAsync();
    }

    /// <summary>条件に合う差分を一覧で選ぶ (見つからなければ絞り込みを「すべて」にして探す)。</summary>
    internal void SelectRow(Func<StagedRow, bool> match)
    {
        var item = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => match((StagedRow)i.Tag!));
        if (item is null && _type.SelectedIndex != 7)
        {
            _type.SelectedIndex = 7;
            item = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => match((StagedRow)i.Tag!));
        }

        if (item is null) return;
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
    }

    private void UpdateCount()
    {
        var selected = _rows.Count(r => r.Selected && r.Diff.DefaultSelected);
        _count.Text = $"表示 {_list.Items.Count} 件・反映する {selected} 件";
    }

    private void OnItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_filling) return;
        var row = (StagedRow)_list.Items[e.Index].Tag!;
        if (!row.Diff.Applicable || row.Diff.Type == ChangeType.MetaOnly)
        {
            e.NewValue = CheckState.Unchecked;
            return;
        }

        var on = e.NewValue == CheckState.Checked;
        _state.Repo.SetSelected(row.StagedId, on);
        Replace(row with { Selected = on }, e.Index);
        BeginInvoke(UpdateCount);
    }

    private void Replace(StagedRow updated, int listIndex)
    {
        var i = _rows.FindIndex(r => r.StagedId == updated.StagedId);
        if (i >= 0) _rows[i] = updated;
        _list.Items[listIndex].Tag = updated;
    }

    private void SelectVisible(bool on)
    {
        var targets = _list.Items.Cast<ListViewItem>().Select(i => (StagedRow)i.Tag!).Where(r => r.Diff.DefaultSelected).ToList();
        _state.Repo.SetSelected(targets.Select(r => r.StagedId), on);
        foreach (var r in targets)
        {
            var i = _rows.FindIndex(x => x.StagedId == r.StagedId);
            _rows[i] = r with { Selected = on };
        }

        FillList();
    }

    private void SelectMinor(bool on)
    {
        var targets = _rows.Where(r => r.Diff.IsMinor).ToList();
        _state.Repo.SetSelected(targets.Select(r => r.StagedId), on);
        foreach (var r in targets)
        {
            var i = _rows.FindIndex(x => x.StagedId == r.StagedId);
            _rows[i] = r with { Selected = on };
        }

        FillList();
    }

    private void ShowSelected()
    {
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not StagedRow row) return;
        var d = row.Diff;
        if (d.Type is ChangeType.Added or ChangeType.Removed)
        {
            // 追加・削除は欄の差が無いので、項目の中身そのものを見せる
            var (before, after) = _state.Repo.GetStagedJson(row.StagedId);
            var json = d.Type == ChangeType.Added ? after : before;
            var fields = new List<FieldChange>(d.Fields);
            if (json is not null) fields.AddRange(Describe(d.Kind, json, d.Type == ChangeType.Added));
            _diff.Show(d.Name, $"{Labels.Of(d.Kind)}・{Labels.Of(d.Type)}", fields, d.Kind == ItemKind.Feature ? d.Key : null);
        }
        else
        {
            _diff.Show(row);
        }
    }

    /// <summary>項目の中身を「後」(追加) または「前」(削除) だけの欄にして見せる。</summary>
    private static IEnumerable<FieldChange> Describe(ItemKind kind, string json, bool asAfter)
    {
        FieldChange F(string label, string value, bool multi = false) =>
            asAfter ? new FieldChange { Label = label, After = value, Multiline = multi } : new FieldChange { Label = label, Before = value, Multiline = multi };

        if (kind == ItemKind.Feature)
        {
            var f = Json.Deserialize<FeatureDef>(json);
            yield return F("タイトル", f.TitleJa.Length > 0 ? f.TitleJa + " / " + f.TitleEn : f.TitleEn);
            yield return F("説明", (f.DescriptionJa + "\n" + f.DescriptionEn).Trim());
            yield return F("記事の日付 (ms.date)", f.MsDate ?? "");
            yield return F("見出し", string.Join("\n", f.SectionsJa.Count > 0 ? f.SectionsJa : f.SectionsEn), true);
            yield return F("出てくるコマンドレット", string.Join("\n", f.Cmdlets), true);
            yield return F("目印", string.Join("・", f.Tags));
        }
        else
        {
            var c = Json.Deserialize<CmdletDef>(json);
            yield return F("概要", c.Synopsis);
            yield return F($"パラメーター ({c.Parameters.Count} 個)", string.Join("\n", c.Parameters.Select(p => "-" + p.Name + " [" + p.Type + "]")), true);
            yield return F("構文", c.Syntax, true);
        }
    }

    private async Task FetchAsync()
    {
        if (!_features.Checked && !_cmdlets.Checked)
        {
            Ui.Error(this, "取得する範囲を 1 つ以上選んでください。");
            return;
        }

        if (_state.PendingRun is not null && !Ui.Confirm(this, "確認待ちの取得があります。新しく取得すると、確認待ちの差分は破棄 (新しい取得あり) になります。続けますか?"))
            return;

        var options = new FetchOptions
        {
            Features = _features.Checked,
            Cmdlets = _cmdlets.Checked,
            Japanese = _ja.Checked,
            JapaneseOnlyChanged = _jaChanged.Checked,
            Parallel = (int)_parallel.Value,
        };
        _cts = new CancellationTokenSource();
        SetBusy(true);
        var progress = new Progress<FetchProgress>(p =>
        {
            _progress.Maximum = Math.Max(1, p.Total);
            _progress.Value = Math.Min(_progress.Maximum, p.Done);
            _progressText.Text = $"{p.Stage} {(p.Total > 1 ? $"{p.Done}/{p.Total}" : "")}";
        });
        void OnThrottled(TimeSpan wait) => BeginInvoke(() => _progressText.Text = $"MS Learn から間隔を空けるよう求められたため {wait.TotalSeconds:0} 秒待って続けます…");
        var http = _state.Client as Core.Learn.HttpLearnClient;
        if (http is not null) http.Throttled += OnThrottled;
        try
        {
            var token = _cts.Token;
            var summary = await Task.Run(() => _state.Sync.FetchAsync(options, progress, token), token);
            _progressText.Text = $"取得を終えました: {summary.Describe()}";
            _progress.Value = _progress.Maximum;
            _type.SelectedIndex = 0;
        }
        catch (OperationCanceledException)
        {
            _progressText.Text = "取得を中断しました (定義は変わっていません)。";
        }
        catch (Exception ex)
        {
            _progressText.Text = "取得に失敗しました。";
            Ui.Error(this, "MS Learn からの取得に失敗しました: " + ex.Message);
        }
        finally
        {
            if (http is not null) http.Throttled -= OnThrottled;
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            _state.ReloadAndNotify();
        }
    }

    private void SetBusy(bool busy)
    {
        _fetch.Enabled = !busy;
        _cancel.Enabled = busy;
        _apply.Enabled = _discard.Enabled = !busy && _state.PendingRun is not null;
        Cursor = busy ? Cursors.AppStarting : Cursors.Default;
    }

    private void Apply()
    {
        var run = _state.PendingRun;
        if (run is null) return;
        var picked = _rows.Where(r => r.Selected && r.Diff.DefaultSelected).ToList();
        var meta = _rows.Count(r => r.Diff.Type == ChangeType.MetaOnly);
        var nextNo = (_state.LatestVersion?.VersionNo ?? 0) + 1;
        var message = picked.Count == 0
            ? $"反映する差分が選ばれていません。付随情報 (更新日時など) {meta} 件だけを書き換えて、この取得を閉じますか? (版は増えません)"
            : $"選んだ {picked.Count} 件 (追加 {picked.Count(r => r.Diff.Type == ChangeType.Added)}・変更 {picked.Count(r => r.Diff.Type == ChangeType.Changed)}・" +
              $"削除 {picked.Count(r => r.Diff.Type == ChangeType.Removed)}・復活 {picked.Count(r => r.Diff.Type == ChangeType.Restored)}) を反映して、版 {nextNo} を作ります。\n" +
              "選ばなかった差分は反映せず、この取得の記録に残します。よろしいですか?";
        if (!Ui.Confirm(this, message)) return;
        try
        {
            var comment = _comment.Text.Trim().Length > 0 ? _comment.Text.Trim() : $"MS Learn から取得 (RunId {run.RunId}) した差分を反映";
            var v = _state.Repo.ApplyRun(run.RunId, comment, SyncService.CurrentUser);
            _comment.Text = "";
            _state.ReloadAndNotify();
            if (v is not null)
            {
                MessageBox.Show(this, $"版 {v.VersionNo} を作りました (追加 {v.Added}・変更 {v.Changed}・削除 {v.Removed})。\n確認済みにしていた項目が変わった場合は「要再確認」の印が付いています。",
                    "反映しました");
                _nav.ShowHistory(v.VersionId);
            }
        }
        catch (Exception ex)
        {
            Ui.Error(this, "反映できませんでした: " + ex.Message);
        }
    }

    private void Discard()
    {
        var run = _state.PendingRun;
        if (run is null || !Ui.Confirm(this, $"RunId {run.RunId} の差分を反映せずに破棄します。定義は変わりません (取得の記録は残ります)。よろしいですか?")) return;
        _state.Repo.DiscardRun(run.RunId, SyncService.CurrentUser);
        _state.ReloadAndNotify();
    }
}
