using SpoCatalog.Core.Data;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

namespace SpoCatalog.App.Panels;

/// <summary>取得元の管理・接続先の情報・控えファイルの書き出しと取込・目印の意味。</summary>
internal sealed class SettingsPanel : UserControl
{
    private readonly AppState _state;
    private readonly ListView _sources = Ui.List(("取得", 46), ("並び", 46), ("名前", 260), ("種類", 150), ("URL", 520), ("メモ", 420));
    private readonly RichTextBox _info = Ui.Rich();

    public SettingsPanel(AppState state)
    {
        _state = state;
        Dock = DockStyle.Fill;
        BackColor = Color.White;

        var bar = Ui.Bar();
        bar.Controls.AddRange([
            Ui.Label("取得元 (MS Learn の目次 toc.json とコマンドレットのモジュール一覧)", Ui.Bold),
            Ui.Button("追加…", (_, _) => Edit(new SourceDef { Kind = SourceKind.Toc, SortOrder = 5 })),
            Ui.Button("編集…", (_, _) => { if (Selected is { } s) Edit(s); }),
            Ui.Button("削除", (_, _) => Delete()),
            Ui.Button("初期の取得元を足す", (_, _) => AddDefaults()),
        ]);
        var dataBar = Ui.Bar();
        dataBar.Controls.AddRange([
            Ui.Label("データ", Ui.Bold),
            Ui.Button("現在の定義を控えファイルに書き出す…", (_, _) => Export()),
            Ui.Button("控えファイルを取り込む…", (_, _) => Import()),
        ]);

        var top = new Panel { Dock = DockStyle.Top, Height = 250 };
        top.Controls.Add(_sources);
        top.Controls.Add(bar);
        var bottom = new Panel { Dock = DockStyle.Fill };
        bottom.Controls.Add(_info);
        bottom.Controls.Add(dataBar);
        Controls.Add(bottom);
        Controls.Add(new Splitter { Dock = DockStyle.Top, Height = 4 });
        Controls.Add(top);
        _sources.DoubleClick += (_, _) => { if (Selected is { } s) Edit(s); };
        _state.Changed += () => { if (!IsDisposed) Bind(); };
    }

    private SourceDef? Selected => _sources.SelectedItems.Count == 1 ? _sources.SelectedItems[0].Tag as SourceDef : null;

    public void Bind()
    {
        _sources.Fill(_state.Repo.GetSources().Select(s => Ui.Item(s, s.Enabled ? "○" : "－", s.SortOrder.ToString(), s.Name,
            s.Kind == SourceKind.Toc ? "目次 (toc.json)" : "モジュール一覧", s.Url, s.Note)));

        var i = _info;
        i.Clear();
        i.Line("接続先 (情報はすべてこの SQL Server に保存しています)", Ui.Bold, Ui.Accent);
        string server;
        try
        {
            server = _state.Repo.ServerDescription();
        }
        catch (Exception ex)
        {
            server = "接続できません: " + ex.Message;
        }

        i.Line(server, indent: 12);
        i.Line(Mask(_state.ConnectionString), Ui.Small, Ui.Muted, indent: 12);
        i.Line($"別の SQL Server を使うときは、環境変数 {LocalDb.EnvVar} か、実行ファイルの隣の {LocalDb.FileName} に接続文字列を 1 行で書きます。", Ui.Small, Ui.Muted, indent: 12);
        i.Line();
        i.Line("保存しているもの (テーブル)", Ui.Bold, Ui.Accent);
        foreach (var (t, d) in new[]
                 {
                     ("Feature / Cmdlet / CmdletParameter", "定義の現在値 (機能の記事・コマンドレット・パラメーター)"),
                     ("DefinitionVersion", "定義の版 (反映・手動の編集・巻き戻し・初期取込のたびに 1 つ)"),
                     ("ItemHistory", "版ごと・項目ごとの変更 (変わる前と後の全体を JSON で)"),
                     ("UpdateRun / FetchLog / StagedChange", "MS Learn からの取得の記録・ページごとの結果・確認待ちの差分"),
                     ("AdminNote / AdminNoteHistory", "管理者の把握状況・メモ・自社の設定値とその履歴"),
                     ("Source", "取得元"),
                 })
        {
            i.Line($"・{t}: {d}", indent: 12);
        }

        i.Line();
        i.Line("目印 (タグ) の意味", Ui.Bold, Ui.Accent);
        i.Line("記事の英語の本文・タイトル・説明に次の語があると付けます。機能の提供条件 (ライセンス・地域など) を断定するものではないので、必ず本文で確かめてください。", Ui.Small, Ui.Muted, indent: 12);
        foreach (var (tag, meaning, _) in FeatureAnalyzer.TagRules) i.Line($"・{tag}: {meaning}", indent: 12);
        i.Line();
        i.Line("このプログラムがしないこと", Ui.Bold, Ui.Accent);
        i.Line("・Microsoft 365 テナントには接続しません (設定の読み書きはしません)。読むのは公開されている MS Learn のページだけです。", indent: 12);
        i.Line("・MS Learn から取得しても自動では反映しません。差分を見て選んだものだけが新しい版になります。", indent: 12);
        i.Line("・MS Learn の目次に載っていない情報 (メッセージ センターの通知・ロードマップなど) は対象外です。", indent: 12);
    }

    private static string Mask(string cs) =>
        System.Text.RegularExpressions.Regex.Replace(cs, @"(?i)(password|pwd)\s*=\s*[^;]*", "$1=****");

    private void Edit(SourceDef s)
    {
        using var dlg = new Dialogs.SourceDialog(new SourceDef { Id = s.Id, Name = s.Name, Kind = s.Kind, Url = s.Url, Enabled = s.Enabled, SortOrder = s.SortOrder, Note = s.Note });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            _state.Repo.SaveSource(dlg.Source);
            Bind();
        }
        catch (Exception ex)
        {
            Ui.Error(this, "保存できませんでした: " + ex.Message);
        }
    }

    private void Delete()
    {
        if (Selected is not { } s || !Ui.Confirm(this, $"取得元「{s.Name}」を削除します。定義と履歴は残ります (次の取得からこの目次を見なくなります)。")) return;
        _state.Repo.DeleteSource(s.Id);
        Bind();
    }

    private void AddDefaults()
    {
        var names = _state.Repo.GetSources().Select(s => s.Name).ToHashSet();
        var added = 0;
        foreach (var s in CatalogRepository.DefaultSources.Where(s => !names.Contains(s.Name)))
        {
            _state.Repo.SaveSource(new SourceDef { Name = s.Name, Kind = s.Kind, Url = s.Url, Enabled = true, SortOrder = s.SortOrder, Note = s.Note });
            added++;
        }

        Bind();
        MessageBox.Show(this, added == 0 ? "初期の取得元はすべて登録済みです。" : $"{added} 件を足しました。", "取得元");
    }

    private void Export()
    {
        using var dlg = new SaveFileDialog { Filter = "控えファイル (*.json.gz)|*.json.gz|JSON (*.json)|*.json", FileName = $"spocatalog-{DateTime.Now:yyyyMMdd}.json.gz" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var snap = _state.Repo.LoadCurrent();
        snap.Features.RemoveAll(f => f.IsRemoved);
        snap.Cmdlets.RemoveAll(c => c.IsRemoved);
        snap.CompleteSources.Clear();
        Json.WriteSnapshot(snap, dlg.FileName);
        MessageBox.Show(this, $"機能 {snap.Features.Count} 件・コマンドレット {snap.Cmdlets.Count} 個を書き出しました。\n{dlg.FileName}", "書き出し");
    }

    private void Import()
    {
        using var dlg = new OpenFileDialog { Filter = "控えファイル (*.json.gz;*.json)|*.json.gz;*.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var snap = Json.ReadSnapshot(dlg.FileName);
            snap.CompleteSources.Clear(); // ファイルに無い項目を「消えた」とはしない
            if (!Ui.Confirm(this, $"機能 {snap.Features.Count} 件・コマンドレット {snap.Cmdlets.Count} 個を取り込み、違いを新しい版として反映します。よろしいですか?")) return;
            var v = _state.Sync.ImportSnapshot(snap, VersionKind.Import, $"控えファイル {Path.GetFileName(dlg.FileName)} を取り込み");
            _state.ReloadAndNotify();
            MessageBox.Show(this, v is null ? "違いはありませんでした。" : $"版 {v.VersionNo} を作りました (追加 {v.Added}・変更 {v.Changed})。", "取り込み");
        }
        catch (Exception ex)
        {
            Ui.Error(this, "取り込めませんでした: " + ex.Message);
        }
    }
}
