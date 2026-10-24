using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Model;

namespace SpoCatalog.Core.Data;

public enum VersionKind
{
    /// <summary>MS Learn から取得して反映した。</summary>
    LearnSync,

    /// <summary>同梱の控えを初回に取り込んだ。</summary>
    Seed,

    /// <summary>控えのファイルを取り込んだ。</summary>
    Import,

    /// <summary>管理者が手で直した。</summary>
    ManualEdit,

    /// <summary>履歴から前の値に戻した。</summary>
    Revert,
}

public enum RunStatus
{
    Fetching,
    Review,
    NoChange,
    Applied,
    Discarded,
    Superseded,
    Failed,
    Cancelled,
}

public sealed record VersionInfo(
    int VersionId,
    int VersionNo,
    DateTime CreatedAt,
    string CreatedBy,
    VersionKind Kind,
    int? RunId,
    string Comment,
    int Added,
    int Changed,
    int Removed);

public sealed record RunInfo(
    int RunId,
    DateTime StartedAt,
    DateTime? FinishedAt,
    RunStatus Status,
    string CreatedBy,
    string Options,
    int Tried,
    int Succeeded,
    int Failed,
    string Message,
    int? VersionId,
    string? AppliedBy,
    DateTime? AppliedAt);

public sealed record StagedRow(int StagedId, int RunId, ItemDiff Diff, bool Selected);

public sealed record HistoryRow(
    long HistoryId,
    int VersionId,
    int VersionNo,
    DateTime CreatedAt,
    string CreatedBy,
    VersionKind VersionKind,
    ItemKind Kind,
    string Key,
    string Name,
    string ChangeType,
    bool IsMinor,
    List<FieldChange> Fields,
    string? BeforeJson,
    string? AfterJson)
{
    public string FieldSummary => string.Join("・", Fields.Select(f => f.Label).Distinct());
}

public sealed record FetchLogRow(int Seq, string Url, int Status, string? Error, int ElapsedMs);

/// <summary>管理者の把握状況。</summary>
public enum NoteStatus
{
    Unreviewed,
    Reviewed,
    InUse,
    NotApplicable,
}

public enum Importance
{
    High,
    Normal,
    Low,
}

public sealed class AdminNote
{
    public ItemKind Kind { get; set; }
    public string Key { get; set; } = "";
    public NoteStatus Status { get; set; } = NoteStatus.Unreviewed;
    public Importance Importance { get; set; } = Importance.Normal;
    public string Memo { get; set; } = "";
    public string OwnSetting { get; set; } = "";
    public bool NeedsRecheck { get; set; }
    public string RecheckReason { get; set; } = "";
    public DateTime? ConfirmedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";

    public AdminNote Clone() => (AdminNote)MemberwiseClone();
}

public sealed record NoteHistoryRow(DateTime ChangedAt, string ChangedBy, AdminNote? Before, AdminNote After);

/// <summary>日本語の表示名。</summary>
public static class Labels
{
    public static string Of(VersionKind k) => k switch
    {
        VersionKind.LearnSync => "MS Learn から反映",
        VersionKind.Seed => "初期取込 (同梱の控え)",
        VersionKind.Import => "控えファイルの取込",
        VersionKind.ManualEdit => "手動で編集",
        VersionKind.Revert => "履歴から戻した",
        _ => k.ToString(),
    };

    public static string Of(RunStatus s) => s switch
    {
        RunStatus.Fetching => "取得中",
        RunStatus.Review => "差分の確認待ち",
        RunStatus.NoChange => "変化なし",
        RunStatus.Applied => "反映済み",
        RunStatus.Discarded => "破棄",
        RunStatus.Superseded => "破棄 (新しい取得あり)",
        RunStatus.Failed => "失敗",
        RunStatus.Cancelled => "中断",
        _ => s.ToString(),
    };

    public static string Of(ChangeType t) => t switch
    {
        ChangeType.Added => "追加",
        ChangeType.Changed => "変更",
        ChangeType.Removed => "削除",
        ChangeType.Restored => "復活",
        ChangeType.MetaOnly => "付随情報のみ",
        ChangeType.FetchFailed => "取得失敗",
        _ => t.ToString(),
    };

    public static string OfChange(string changeType) =>
        Enum.TryParse<ChangeType>(changeType, out var t) ? Of(t) : changeType switch
        {
            "ManualEdit" => "手動編集",
            "Revert" => "巻き戻し",
            _ => changeType,
        };

    public static string Of(NoteStatus s) => s switch
    {
        NoteStatus.Unreviewed => "未確認",
        NoteStatus.Reviewed => "確認済み",
        NoteStatus.InUse => "自社で利用中",
        NoteStatus.NotApplicable => "対象外",
        _ => s.ToString(),
    };

    public static string Of(Importance i) => i switch
    {
        Importance.High => "高",
        Importance.Normal => "中",
        Importance.Low => "低",
        _ => i.ToString(),
    };

    public static string Of(ItemKind k) => k == ItemKind.Feature ? "機能" : "コマンドレット";
}
