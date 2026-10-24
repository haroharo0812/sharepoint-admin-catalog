using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoCatalog.Core.Learn;

/// <summary>
/// 記事の本文から、管理者が絞り込みに使う目印 (タグ) と、出てくるコマンドレット名を拾う。
/// タグは「本文にこの語がある」ことだけを表し、機能の提供条件を断定するものではない。
/// </summary>
public static partial class FeatureAnalyzer
{
    /// <summary>タグ名と、英語の本文 (タイトル・説明を含む) で探す正規表現。UI の説明にもこの表を使う。</summary>
    public static readonly IReadOnlyList<(string Tag, string Meaning, Regex Pattern)> TagRules =
    [
        ("プレビュー", "本文に public preview / in preview などの語がある",
            new Regex(@"\b(public preview|private preview|in preview|is currently in preview|preview feature)\b|\(preview\)", RegexOptions.IgnoreCase)),
        ("廃止・提供終了", "本文に retire / deprecate / end of support などの語がある",
            new Regex(@"\b(retire[sd]?|retirement|retiring|deprecat\w*|end of support|no longer (be )?(available|supported))\b", RegexOptions.IgnoreCase)),
        ("SharePoint Advanced Management", "本文に SharePoint Advanced Management の語がある",
            new Regex(@"SharePoint Advanced Management", RegexOptions.IgnoreCase)),
        ("Copilot・エージェント", "本文に Microsoft 365 Copilot / agent の語がある",
            new Regex(@"\bCopilot\b|\bagents? in SharePoint\b|\bSharePoint agents?\b", RegexOptions.IgnoreCase)),
        ("従量課金", "本文に pay-as-you-go の語がある",
            new Regex(@"pay-as-you-go", RegexOptions.IgnoreCase)),
        ("PowerShell", "本文に SharePoint Online 管理シェルのコマンドレットか PowerShell の語がある",
            new Regex(@"-SPO[A-Za-z]+\b|\bPowerShell\b", RegexOptions.IgnoreCase)),
        ("管理センター", "本文に SharePoint admin center の語がある",
            new Regex(@"SharePoint admin center", RegexOptions.IgnoreCase)),
        ("OneDrive", "本文に OneDrive の語がある",
            new Regex(@"\bOneDrive\b", RegexOptions.IgnoreCase)),
        ("Microsoft Purview", "本文に Purview の語がある (秘密度ラベル・保持・DLP など)",
            new Regex(@"\bPurview\b|sensitivity label|retention polic|\bDLP\b", RegexOptions.IgnoreCase)),
        ("Microsoft Entra", "本文に Microsoft Entra / conditional access の語がある",
            new Regex(@"Microsoft Entra|Azure AD\b|conditional access", RegexOptions.IgnoreCase)),
        ("外部共有・ゲスト", "本文に external sharing / guest の語がある",
            new Regex(@"external sharing|\bguests?\b|Anyone links?", RegexOptions.IgnoreCase)),
        ("Multi-Geo", "本文に Multi-Geo の語がある",
            new Regex(@"Multi-Geo", RegexOptions.IgnoreCase)),
        ("政府機関向けクラウド", "本文に GCC / GCC High / DoD の語がある",
            new Regex(@"\bGCC\b|GCC High|\bDoD\b", RegexOptions.IgnoreCase)),
        ("ライセンス・価格", "本文に license / licensing / pricing の語がある",
            new Regex(@"\blicen[cs]e[sd]?\b|\blicensing\b|\bpricing\b", RegexOptions.IgnoreCase)),
    ];

    [GeneratedRegex(@"\b[A-Z][a-z]+-SPO[A-Za-z0-9]+\b")]
    private static partial Regex CmdletName();

    [GeneratedRegex(@"\b(January|February|March|April|May|June|July|August|September|October|November|December)( \d{1,2},)? 20\d\d\b|\b20\d\d-\d\d-\d\d\b|\bQ[1-4] (CY)?20\d\d\b|\b(early|mid|late|end of) 20\d\d\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex DateMention();

    public static List<string> Tags(string title, string description, string body)
    {
        var text = title + "\n" + description + "\n" + body;
        return TagRules.Where(r => r.Pattern.IsMatch(text)).Select(r => r.Tag).ToList();
    }

    /// <summary>本文に出てくる SharePoint Online 管理シェルのコマンドレット (出てきた順・重複なし)。</summary>
    public static List<string> Cmdlets(string body) =>
        CmdletName().Matches(body).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>日付が書かれている行 (提供開始・終了の時期を拾うため)。</summary>
    public static List<string> DatedLines(IEnumerable<string> lines) =>
        lines.Where(l => !l.StartsWith('#') && DateMention().IsMatch(l)).Distinct().ToList();

    public static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
