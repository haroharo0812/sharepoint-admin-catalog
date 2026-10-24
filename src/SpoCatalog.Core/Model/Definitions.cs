using System.Text.Json.Serialization;

namespace SpoCatalog.Core.Model;

/// <summary>定義の種類。機能 = Learn の記事 1 本、コマンドレット = SharePoint Online 管理シェルの 1 コマンド。</summary>
public enum ItemKind
{
    Feature,
    Cmdlet,
}

/// <summary>
/// 機能の定義。MS Learn の目次 (toc.json) に載っている記事 1 本を 1 件とする。
/// Key は英語版の正規化 URL。日本語の欄は ja-jp の同じ記事から取る。
/// </summary>
public sealed class FeatureDef
{
    public string Key { get; set; } = "";
    public string SourceName { get; set; } = "";
    public int SortOrder { get; set; }
    public string CategoryEn { get; set; } = "";
    public string CategoryJa { get; set; } = "";
    public string TitleEn { get; set; } = "";
    public string TitleJa { get; set; } = "";
    public string DescriptionEn { get; set; } = "";
    public string DescriptionJa { get; set; } = "";
    public string? MsDate { get; set; }
    public string? UpdatedAt { get; set; }
    public string? GitCommit { get; set; }
    public string? Topic { get; set; }
    public string? Service { get; set; }
    public string? Subservice { get; set; }
    public List<string> SectionsEn { get; set; } = [];
    public List<string> SectionsJa { get; set; } = [];
    public List<string> Cmdlets { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public string BodyEn { get; set; } = "";
    public string BodyJa { get; set; } = "";
    public string BodyHash { get; set; } = "";
    public string? FinalUrl { get; set; }

    /// <summary>
    /// 管理者が手で直した欄 (TitleJa など)。次に Learn から取ったとき、この欄の差は「手動で直した欄」として既定で反映しない。
    /// </summary>
    public List<string> ManualFields { get; set; } = [];

    /// <summary>管理者の補足 (自社での呼び方・注意点など)。Learn からの取得では変わらない。</summary>
    public string AdminSummary { get; set; } = "";

    /// <summary>ページが取れず、目次の情報しか入っていない。</summary>
    public bool TocOnly { get; set; }

    /// <summary>DB 上で「Learn から消えた」として扱っている (目次から外れた)。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsRemoved { get; set; }

    [JsonIgnore]
    public string UrlJa => Key.Replace("/en-us/", "/ja-jp/", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(TitleJa) ? TitleEn : TitleJa;

    [JsonIgnore]
    public string DisplayCategory => string.IsNullOrWhiteSpace(CategoryJa) ? CategoryEn : CategoryJa;

    public FeatureDef Clone() => Json.Clone(this);
}

/// <summary>コマンドレットのパラメーター 1 個。</summary>
public sealed class ParamDef
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Required { get; set; }
    public string Description { get; set; } = "";
}

/// <summary>SharePoint Online 管理シェル (Microsoft.Online.SharePoint.PowerShell) のコマンドレット 1 個。</summary>
public sealed class CmdletDef
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Synopsis { get; set; } = "";
    public string Description { get; set; } = "";
    public string? UpdatedAt { get; set; }
    public string? GitCommit { get; set; }
    public string Syntax { get; set; } = "";
    public List<ParamDef> Parameters { get; set; } = [];
    public bool TocOnly { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsRemoved { get; set; }

    /// <summary>管理者の補足 (日本語の要約・自社での使い方など)。Learn からの取得では変わらない。</summary>
    public string AdminSummary { get; set; } = "";

    [JsonIgnore]
    public string Verb => Name.Contains('-') ? Name[..Name.IndexOf('-')] : Name;

    [JsonIgnore]
    public string Noun => Name.Contains('-') ? Name[(Name.IndexOf('-') + 1)..] : Name;

    public CmdletDef Clone() => Json.Clone(this);
}

/// <summary>ある時点の定義一式。DB の現在値・Learn からの取得結果・同梱の控えのいずれにも使う。</summary>
public sealed class Snapshot
{
    public string TakenAt { get; set; } = "";
    public List<FeatureDef> Features { get; set; } = [];
    public List<CmdletDef> Cmdlets { get; set; } = [];

    /// <summary>
    /// 目次 (または モジュールの一覧) まで取れた取得元。ここに無い取得元の項目は「消えた」と判定しない。
    /// 名前は <see cref="SourceDef.Name"/>。コマンドレットの一覧は <see cref="SourceDef.ModuleSourceName"/>。
    /// </summary>
    public List<string> CompleteSources { get; set; } = [];

    /// <summary>目次にあったがページの取得に失敗したキー。現在値を残す。</summary>
    public List<string> FailedKeys { get; set; } = [];

    /// <summary>英語版は取れたが日本語版が取れなかったキー。日本語の欄は現在値を残す。</summary>
    public List<string> JaFailedKeys { get; set; } = [];

    /// <summary>英語版の本文が前回と同じだったので日本語版を取りに行かなかったキー。日本語の欄は現在値を残す。</summary>
    public List<string> JaSkippedKeys { get; set; } = [];

    /// <summary>日本語版を取ったか。取っていなければ日本語の欄は比べない。</summary>
    public bool IncludesJapanese { get; set; } = true;
}

/// <summary>定義の取得元。目次 (toc.json) かコマンドレットのモジュール一覧ページ。</summary>
public sealed class SourceDef
{
    public const string ModuleSourceName = "SharePoint Online 管理シェル";

    public int Id { get; set; }
    public string Name { get; set; } = "";
    public SourceKind Kind { get; set; }
    public string Url { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int SortOrder { get; set; }
    public string Note { get; set; } = "";
}

public enum SourceKind
{
    Toc,
    Module,
}
