using SpoCatalog.Core.Data;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

namespace SpoCatalog.App;

/// <summary>
/// 画面が共有する状態。定義の現在値は DB から一度に読み、検索や絞り込みはメモリ上で行う。
/// DB を書き換えたら <see cref="Reload"/> して各画面に <see cref="Changed"/> で知らせる。
/// </summary>
internal sealed class AppState(CatalogRepository repo, ILearnClient client)
{
    public CatalogRepository Repo { get; } = repo;
    public SyncService Sync { get; } = new(repo, client);
    public ILearnClient Client { get; } = client;
    public string ConnectionString => Repo.ConnectionString;

    public List<FeatureDef> Features { get; private set; } = [];
    public List<CmdletDef> Cmdlets { get; private set; } = [];
    public Dictionary<string, FeatureDef> FeatureByKey { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, CmdletDef> CmdletByName { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<(ItemKind, string), AdminNote> Notes { get; private set; } = [];
    public Dictionary<(ItemKind, string), int> LastChanged { get; private set; } = [];
    public List<VersionInfo> Versions { get; private set; } = [];
    public RunInfo? PendingRun { get; private set; }
    public RunInfo? LastRun { get; private set; }

    /// <summary>コマンドレット名 → それが出てくる機能。</summary>
    public Dictionary<string, List<FeatureDef>> FeaturesByCmdlet { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public VersionInfo? LatestVersion => Versions.FirstOrDefault();

    public event Action? Changed;

    public void Reload()
    {
        var snap = Repo.LoadCurrent();
        Features = snap.Features;
        Cmdlets = snap.Cmdlets;
        FeatureByKey = Features.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        CmdletByName = Cmdlets.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        FeaturesByCmdlet = Features.Where(f => !f.IsRemoved)
            .SelectMany(f => f.Cmdlets.Select(c => (c, f)))
            .GroupBy(x => x.c, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.f).ToList(), StringComparer.OrdinalIgnoreCase);
        Notes = Repo.GetNotes();
        LastChanged = Repo.GetLastChangedVersionNos();
        Versions = Repo.GetVersions();
        var runs = Repo.GetRuns(20);
        PendingRun = runs.FirstOrDefault(r => r.Status == RunStatus.Review);
        LastRun = runs.FirstOrDefault(r => r.Status is not RunStatus.Fetching);
    }

    /// <summary>把握状況だけ読み直す (定義の本文まで読み直すと重いので)。</summary>
    public void RefreshNotes()
    {
        Notes = Repo.GetNotes();
        Changed?.Invoke();
    }

    public void ReloadAndNotify()
    {
        Reload();
        Changed?.Invoke();
    }

    public AdminNote NoteOf(ItemKind kind, string key) =>
        Notes.TryGetValue((kind, key), out var n) ? n : new AdminNote { Kind = kind, Key = key };

    /// <summary>把握状況の表示 (要再確認を優先)。</summary>
    public string StatusText(ItemKind kind, string key)
    {
        var n = NoteOf(kind, key);
        return n.NeedsRecheck ? "要再確認" : Labels.Of(n.Status);
    }

    public bool ChangedInLatest(ItemKind kind, string key) =>
        LatestVersion is { } v && LastChanged.TryGetValue((kind, key), out var no) && no == v.VersionNo && v.Kind != VersionKind.Seed;
}
