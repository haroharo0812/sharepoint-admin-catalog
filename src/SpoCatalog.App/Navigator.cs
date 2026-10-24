namespace SpoCatalog.App;

/// <summary>画面どうしの移動 (機能 → コマンドレット、ホーム → 絞り込んだ一覧 など)。MainForm が実装する。</summary>
internal interface INavigator
{
    void ShowFeature(string key);

    void ShowCmdlet(string name);

    /// <summary>機能カタログを、分類 (日本語の分類の先頭一致) と把握状況で絞り込んで開く。</summary>
    void ShowCatalog(string? categoryPrefix = null, string? status = null);

    void ShowUpdate();

    void ShowHistory(int? versionId = null);
}
