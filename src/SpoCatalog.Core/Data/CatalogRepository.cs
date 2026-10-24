using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using SpoCatalog.Core.Diff;
using SpoCatalog.Core.Learn;
using SpoCatalog.Core.Model;
using SpoCatalog.Core.Sync;

namespace SpoCatalog.Core.Data;

/// <summary>
/// SQL Server に定義・版・取得の記録・把握状況を保存する。
/// 定義の現在値 (Feature / Cmdlet) を書き換えるのは <see cref="ApplyRun"/>・<see cref="SaveManualEdit"/>・<see cref="Revert"/> だけで、
/// どれも 1 つの版 (DefinitionVersion) と、項目ごとの変わる前・後 (ItemHistory) を同じトランザクションで残す。
/// </summary>
public sealed partial class CatalogRepository(string connectionString)
{
    public string ConnectionString { get; } = connectionString;

    /// <summary>初期の取得元。SharePoint 管理の記事は SharePoint と OneDrive の目次 1 本にまとまっている。</summary>
    public static IReadOnlyList<SourceDef> DefaultSources { get; } =
    [
        new() { Name = "SharePoint と OneDrive (管理者向け)", Kind = SourceKind.Toc, Url = "https://learn.microsoft.com/en-us/sharepoint/toc.json", SortOrder = 1,
            Note = "SharePoint in Microsoft 365 の管理者向け記事の目次 (共有・サイト・SharePoint Advanced Management・Copilot・検索・移行など)" },
        new() { Name = "Microsoft 365 ドキュメント処理", Kind = SourceKind.Toc, Url = "https://learn.microsoft.com/en-us/microsoft-365/documentprocessing/toc.json", SortOrder = 2,
            Note = "SharePoint で使う従量課金の AI サービス (自動入力列・翻訳・電子署名・ドキュメント処理など。旧 Syntex / SharePoint Premium)" },
        new() { Name = "Microsoft 365 Archive", Kind = SourceKind.Toc, Url = "https://learn.microsoft.com/en-us/microsoft-365/archive/toc.json", SortOrder = 3,
            Note = "SharePoint サイトのアーカイブ (Microsoft 365 Archive)" },
        new() { Name = "Microsoft 365 Backup", Kind = SourceKind.Toc, Url = "https://learn.microsoft.com/en-us/microsoft-365/backup/toc.json", SortOrder = 4,
            Note = "SharePoint / OneDrive / Exchange のバックアップ (Microsoft 365 Backup)" },
        new() { Name = SourceDef.ModuleSourceName, Kind = SourceKind.Module, Url = CmdletParser.ModuleUrl, SortOrder = 9,
            Note = "Microsoft.Online.SharePoint.PowerShell のコマンドレット一覧と各ページ (構文・パラメーター)" },
    ];

    private SqlConnection Open()
    {
        var c = new SqlConnection(ConnectionString);
        c.Open();
        return c;
    }

    // ───────────────────────── データベースの用意

    /// <summary>
    /// 起動時に DB の用意で特別なことをしたときの説明 (残っていたファイルを接続し直した・退避して作り直した)。何もなければ null。
    /// </summary>
    public string? RecoveryMessage { get; private set; }

    /// <summary>データベースが無ければ作り、テーブルを用意し、取得元が空なら初期の取得元を入れる。</summary>
    public void EnsureCreated()
    {
        var builder = new SqlConnectionStringBuilder(ConnectionString);
        var database = builder.InitialCatalog;
        if (string.IsNullOrEmpty(database)) throw new InvalidOperationException("接続文字列に Database (Initial Catalog) がありません。");
        builder.InitialCatalog = "master";
        using (var master = new SqlConnection(builder.ConnectionString))
        {
            master.Open();
            if (Scalar<int>(master, null, "SELECT CASE WHEN DB_ID(@db) IS NULL THEN 0 ELSE 1 END", ("@db", database)) == 0)
                RecoveryMessage = CreateOrAttach(master, database);
        }

        using var c = Open();
        foreach (var batch in SchemaBatches())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = batch;
            cmd.ExecuteNonQuery();
        }

        if (Scalar<int>(c, null, "SELECT COUNT(*) FROM dbo.Source") == 0)
        {
            // 既定の一覧そのものに Id を書き込まないよう、写しを入れる
            foreach (var s in DefaultSources) SaveSource(c, new SourceDef { Name = s.Name, Kind = s.Kind, Url = s.Url, Enabled = s.Enabled, SortOrder = s.SortOrder, Note = s.Note });
        }
    }

    /// <summary>
    /// データベースが登録されていないときに作る。
    /// LocalDB のインスタンスを作り直した (sqllocaldb delete / create など) あとは、登録だけが消えて
    /// 既定のデータ フォルダーに &lt;DB 名&gt;.mdf が残り、そのままでは CREATE DATABASE が「ファイルがある」で失敗する。
    /// その場合はまず残ったファイルを接続し直し (定義・履歴をそのまま使う)、接続できなければファイルを退避してから新しく作る。
    /// ファイルの有無はこのプログラムから見えるときだけ調べる (LocalDB や同じ PC の SQL Server)。
    /// </summary>
    private static string? CreateOrAttach(SqlConnection master, string database)
    {
        var quoted = "[" + database.Replace("]", "]]") + "]";
        var dataDir = Scalar<string>(master, null, "SELECT CAST(ISNULL(SERVERPROPERTY('InstanceDefaultDataPath'), '') AS NVARCHAR(4000))");
        var logDir = Scalar<string>(master, null, "SELECT CAST(ISNULL(SERVERPROPERTY('InstanceDefaultLogPath'), '') AS NVARCHAR(4000))");
        if (logDir.Length == 0) logDir = dataDir;
        var mdf = dataDir.Length > 0 ? Path.Combine(dataDir, database + ".mdf") : "";
        var ldf = logDir.Length > 0 ? Path.Combine(logDir, database + "_log.ldf") : "";
        string? message = null;

        if (mdf.Length > 0 && File.Exists(mdf))
        {
            try
            {
                var files = File.Exists(ldf)
                    ? $"(FILENAME = N'{Sql(mdf)}'), (FILENAME = N'{Sql(ldf)}') FOR ATTACH"
                    : $"(FILENAME = N'{Sql(mdf)}') FOR ATTACH_REBUILD_LOG";
                Exec(master, null, $"CREATE DATABASE {quoted} ON {files}");
                return $"データベースの登録が消えていたため、残っていたファイル {mdf} を接続し直しました (定義と履歴はそのまま使えます)。";
            }
            catch (SqlException ex)
            {
                // 壊れている・別の SQL Server が使っているなどで接続できない → 消さずに名前を変えて退避する
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var moved = new List<string>();
                foreach (var f in new[] { mdf, ldf }.Where(f => f.Length > 0 && File.Exists(f)))
                {
                    var to = f + $".退避-{stamp}";
                    File.Move(f, to);
                    moved.Add(to);
                }

                message = $"残っていたデータベース ファイルを接続できなかったため ({ex.Message})、{string.Join(" と ", moved)} に退避して新しく作りました。";
            }
        }
        else if (ldf.Length > 0 && File.Exists(ldf))
        {
            var to = ldf + $".退避-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(ldf, to);
            message = $"ログ ファイルだけが残っていたため {to} に退避して新しく作りました。";
        }

        Exec(master, null, $"CREATE DATABASE {quoted}");
        return message;
    }

    private static string Sql(string s) => s.Replace("'", "''");

    public static IEnumerable<string> SchemaBatches()
    {
        using var stream = typeof(CatalogRepository).Assembly.GetManifestResourceStream("SpoCatalog.Schema.sql")
                           ?? throw new InvalidOperationException("Schema.sql が埋め込まれていません。");
        using var reader = new StreamReader(stream);
        return GoLine().Split(reader.ReadToEnd()).Select(b => b.Trim()).Where(b => b.Length > 0).ToList();
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoLine();

    /// <summary>試験用: データベースごと消す。</summary>
    public void DropDatabase()
    {
        var builder = new SqlConnectionStringBuilder(ConnectionString);
        var database = builder.InitialCatalog;
        SqlConnection.ClearAllPools();
        builder.InitialCatalog = "master";
        using var master = new SqlConnection(builder.ConnectionString);
        master.Open();
        using var cmd = master.CreateCommand();
        cmd.CommandText = "IF DB_ID(@db) IS NOT NULL EXEC(N'ALTER DATABASE ' + @quoted + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + @quoted)";
        cmd.Parameters.AddWithValue("@db", database);
        cmd.Parameters.AddWithValue("@quoted", "[" + database.Replace("]", "]]") + "]");
        cmd.ExecuteNonQuery();
    }

    public string ServerDescription()
    {
        using var c = Open();
        return $"{c.DataSource} / {c.Database} (SQL Server {c.ServerVersion})";
    }

    // ───────────────────────── 取得元

    public List<SourceDef> GetSources()
    {
        using var c = Open();
        return Query(c, null, "SELECT SourceId, Name, Kind, Url, Enabled, SortOrder, Note FROM dbo.Source ORDER BY SortOrder, SourceId", r => new SourceDef
        {
            Id = r.GetInt32(0),
            Name = r.GetString(1),
            Kind = Enum.Parse<SourceKind>(r.GetString(2)),
            Url = r.GetString(3),
            Enabled = r.GetBoolean(4),
            SortOrder = r.GetInt32(5),
            Note = r.GetString(6),
        });
    }

    public void SaveSource(SourceDef s)
    {
        using var c = Open();
        SaveSource(c, s);
    }

    private static void SaveSource(SqlConnection c, SourceDef s)
    {
        if (string.IsNullOrWhiteSpace(s.Name)) throw new ArgumentException("取得元の名前が空です。");
        if (!Uri.TryCreate(s.Url, UriKind.Absolute, out var u) || !u.Host.Equals("learn.microsoft.com", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("取得元の URL は https://learn.microsoft.com/... にしてください。");
        var sql = s.Id == 0
            ? "INSERT INTO dbo.Source (Name, Kind, Url, Enabled, SortOrder, Note) VALUES (@n, @k, @u, @e, @o, @note); SELECT CAST(SCOPE_IDENTITY() AS INT)"
            : "UPDATE dbo.Source SET Name=@n, Kind=@k, Url=@u, Enabled=@e, SortOrder=@o, Note=@note WHERE SourceId=@id; SELECT @id";
        s.Id = Scalar<int>(c, null, sql, ("@n", s.Name), ("@k", s.Kind.ToString()), ("@u", s.Url), ("@e", s.Enabled), ("@o", s.SortOrder), ("@note", s.Note ?? ""), ("@id", s.Id));
    }

    public void DeleteSource(int id)
    {
        using var c = Open();
        Exec(c, null, "DELETE FROM dbo.Source WHERE SourceId=@id", ("@id", id));
    }

    // ───────────────────────── 現在値

    /// <summary>定義の現在値を全部読む (消えた扱いの項目も IsRemoved=true で含む)。</summary>
    public Snapshot LoadCurrent()
    {
        using var c = Open();
        var snap = new Snapshot
        {
            TakenAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            Features = Query(c, null, $"SELECT {FeatureColumns} FROM dbo.Feature ORDER BY SortOrder, FeatureKey", ReadFeature),
            Cmdlets = Query(c, null, $"SELECT {CmdletColumns} FROM dbo.Cmdlet ORDER BY CmdletName", ReadCmdlet),
        };
        var map = snap.Cmdlets.ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, p) in Query(c, null, "SELECT CmdletName, ParamName, ParamType, IsRequired, Description FROM dbo.CmdletParameter ORDER BY CmdletName, Seq",
                     r => (r.GetString(0), new ParamDef { Name = r.GetString(1), Type = r.GetString(2), Required = r.GetBoolean(3), Description = r.GetString(4) })))
        {
            if (map.TryGetValue(name, out var cm)) cm.Parameters.Add(p);
        }

        return snap;
    }

    public (int Features, int Cmdlets) CountCurrent()
    {
        using var c = Open();
        return (Scalar<int>(c, null, "SELECT COUNT(*) FROM dbo.Feature WHERE IsRemoved=0"),
                Scalar<int>(c, null, "SELECT COUNT(*) FROM dbo.Cmdlet WHERE IsRemoved=0"));
    }

    public FeatureDef? GetFeature(string key)
    {
        using var c = Open();
        return GetFeature(c, null, key);
    }

    private static FeatureDef? GetFeature(SqlConnection c, SqlTransaction? tx, string key) =>
        Query(c, tx, $"SELECT {FeatureColumns} FROM dbo.Feature WHERE FeatureKey=@k", ReadFeature, ("@k", key)).FirstOrDefault();

    public CmdletDef? GetCmdlet(string name)
    {
        using var c = Open();
        return GetCmdlet(c, null, name);
    }

    private static CmdletDef? GetCmdlet(SqlConnection c, SqlTransaction? tx, string name)
    {
        var cm = Query(c, tx, $"SELECT {CmdletColumns} FROM dbo.Cmdlet WHERE CmdletName=@k", ReadCmdlet, ("@k", name)).FirstOrDefault();
        if (cm is null) return null;
        cm.Parameters = Query(c, tx, "SELECT ParamName, ParamType, IsRequired, Description FROM dbo.CmdletParameter WHERE CmdletName=@k ORDER BY Seq",
            r => new ParamDef { Name = r.GetString(0), Type = r.GetString(1), Required = r.GetBoolean(2), Description = r.GetString(3) }, ("@k", name));
        return cm;
    }

    private const string FeatureColumns =
        "FeatureKey, SourceName, SortOrder, CategoryEn, CategoryJa, TitleEn, TitleJa, DescriptionEn, DescriptionJa, MsDate, UpdatedAt, GitCommit, " +
        "Topic, Service, Subservice, SectionsEnJson, SectionsJaJson, CmdletsJson, TagsJson, BodyEn, BodyJa, BodyHash, FinalUrl, TocOnly, " +
        "ManualFieldsJson, AdminSummary, IsRemoved";

    private static FeatureDef ReadFeature(SqlDataReader r) => new()
    {
        Key = r.GetString(0),
        SourceName = r.GetString(1),
        SortOrder = r.GetInt32(2),
        CategoryEn = r.GetString(3),
        CategoryJa = r.GetString(4),
        TitleEn = r.GetString(5),
        TitleJa = r.GetString(6),
        DescriptionEn = r.GetString(7),
        DescriptionJa = r.GetString(8),
        MsDate = NullStr(r, 9),
        UpdatedAt = NullStr(r, 10),
        GitCommit = NullStr(r, 11),
        Topic = NullStr(r, 12),
        Service = NullStr(r, 13),
        Subservice = NullStr(r, 14),
        SectionsEn = Json.Deserialize<List<string>>(r.GetString(15)),
        SectionsJa = Json.Deserialize<List<string>>(r.GetString(16)),
        Cmdlets = Json.Deserialize<List<string>>(r.GetString(17)),
        Tags = Json.Deserialize<List<string>>(r.GetString(18)),
        BodyEn = r.GetString(19),
        BodyJa = r.GetString(20),
        BodyHash = r.GetString(21),
        FinalUrl = NullStr(r, 22),
        TocOnly = r.GetBoolean(23),
        ManualFields = Json.Deserialize<List<string>>(r.GetString(24)),
        AdminSummary = r.GetString(25),
        IsRemoved = r.GetBoolean(26),
    };

    private const string CmdletColumns = "CmdletName, Url, Synopsis, Description, UpdatedAt, GitCommit, Syntax, TocOnly, AdminSummary, IsRemoved";

    private static CmdletDef ReadCmdlet(SqlDataReader r) => new()
    {
        Name = r.GetString(0),
        Url = r.GetString(1),
        Synopsis = r.GetString(2),
        Description = r.GetString(3),
        UpdatedAt = NullStr(r, 4),
        GitCommit = NullStr(r, 5),
        Syntax = r.GetString(6),
        TocOnly = r.GetBoolean(7),
        AdminSummary = r.GetString(8),
        IsRemoved = r.GetBoolean(9),
    };

    private static void UpsertFeature(SqlConnection c, SqlTransaction tx, FeatureDef f, int versionId, bool definitional, bool removed)
    {
        const string sql = """
            UPDATE dbo.Feature SET SourceName=@SourceName, SortOrder=@SortOrder, CategoryEn=@CategoryEn, CategoryJa=@CategoryJa,
                TitleEn=@TitleEn, TitleJa=@TitleJa, DescriptionEn=@DescriptionEn, DescriptionJa=@DescriptionJa, MsDate=@MsDate,
                UpdatedAt=@UpdatedAt, GitCommit=@GitCommit, Topic=@Topic, Service=@Service, Subservice=@Subservice,
                SectionsEnJson=@SectionsEnJson, SectionsJaJson=@SectionsJaJson, CmdletsJson=@CmdletsJson, TagsJson=@TagsJson,
                BodyEn=@BodyEn, BodyJa=@BodyJa, BodyHash=@BodyHash, FinalUrl=@FinalUrl, TocOnly=@TocOnly,
                ManualFieldsJson=@ManualFieldsJson, AdminSummary=@AdminSummary, IsRemoved=@IsRemoved,
                LastChangedVersionId = CASE WHEN @Definitional=1 THEN @VersionId ELSE LastChangedVersionId END,
                RemovedVersionId = CASE WHEN @IsRemoved=1 THEN @VersionId ELSE NULL END
            WHERE FeatureKey=@FeatureKey;
            IF @@ROWCOUNT = 0
            INSERT INTO dbo.Feature (FeatureKey, SourceName, SortOrder, CategoryEn, CategoryJa, TitleEn, TitleJa, DescriptionEn, DescriptionJa,
                MsDate, UpdatedAt, GitCommit, Topic, Service, Subservice, SectionsEnJson, SectionsJaJson, CmdletsJson, TagsJson,
                BodyEn, BodyJa, BodyHash, FinalUrl, TocOnly, ManualFieldsJson, AdminSummary, IsRemoved, FirstVersionId, LastChangedVersionId, RemovedVersionId)
            VALUES (@FeatureKey, @SourceName, @SortOrder, @CategoryEn, @CategoryJa, @TitleEn, @TitleJa, @DescriptionEn, @DescriptionJa,
                @MsDate, @UpdatedAt, @GitCommit, @Topic, @Service, @Subservice, @SectionsEnJson, @SectionsJaJson, @CmdletsJson, @TagsJson,
                @BodyEn, @BodyJa, @BodyHash, @FinalUrl, @TocOnly, @ManualFieldsJson, @AdminSummary, @IsRemoved, @VersionId, @VersionId,
                CASE WHEN @IsRemoved=1 THEN @VersionId ELSE NULL END);
            """;
        Exec(c, tx, sql,
            ("@FeatureKey", f.Key), ("@SourceName", f.SourceName), ("@SortOrder", f.SortOrder), ("@CategoryEn", f.CategoryEn), ("@CategoryJa", f.CategoryJa),
            ("@TitleEn", Cut(f.TitleEn, 500)), ("@TitleJa", Cut(f.TitleJa, 500)), ("@DescriptionEn", Cut(f.DescriptionEn, 4000)), ("@DescriptionJa", Cut(f.DescriptionJa, 4000)),
            ("@MsDate", f.MsDate), ("@UpdatedAt", f.UpdatedAt), ("@GitCommit", f.GitCommit), ("@Topic", f.Topic), ("@Service", f.Service), ("@Subservice", f.Subservice),
            ("@SectionsEnJson", Json.Serialize(f.SectionsEn)), ("@SectionsJaJson", Json.Serialize(f.SectionsJa)), ("@CmdletsJson", Json.Serialize(f.Cmdlets)),
            ("@TagsJson", Json.Serialize(f.Tags)), ("@BodyEn", f.BodyEn), ("@BodyJa", f.BodyJa), ("@BodyHash", f.BodyHash ?? ""), ("@FinalUrl", f.FinalUrl),
            ("@TocOnly", f.TocOnly), ("@ManualFieldsJson", Json.Serialize(f.ManualFields)), ("@AdminSummary", f.AdminSummary ?? ""), ("@IsRemoved", removed),
            ("@Definitional", definitional), ("@VersionId", versionId));
    }

    private static void UpsertCmdlet(SqlConnection c, SqlTransaction tx, CmdletDef d, int versionId, bool definitional, bool removed)
    {
        const string sql = """
            UPDATE dbo.Cmdlet SET Url=@Url, Synopsis=@Synopsis, Description=@Description, UpdatedAt=@UpdatedAt, GitCommit=@GitCommit,
                Syntax=@Syntax, ParameterCount=@ParameterCount, TocOnly=@TocOnly, AdminSummary=@AdminSummary, IsRemoved=@IsRemoved,
                LastChangedVersionId = CASE WHEN @Definitional=1 THEN @VersionId ELSE LastChangedVersionId END,
                RemovedVersionId = CASE WHEN @IsRemoved=1 THEN @VersionId ELSE NULL END
            WHERE CmdletName=@CmdletName;
            IF @@ROWCOUNT = 0
            INSERT INTO dbo.Cmdlet (CmdletName, Url, Synopsis, Description, UpdatedAt, GitCommit, Syntax, ParameterCount, TocOnly, AdminSummary,
                IsRemoved, FirstVersionId, LastChangedVersionId, RemovedVersionId)
            VALUES (@CmdletName, @Url, @Synopsis, @Description, @UpdatedAt, @GitCommit, @Syntax, @ParameterCount, @TocOnly, @AdminSummary,
                @IsRemoved, @VersionId, @VersionId, CASE WHEN @IsRemoved=1 THEN @VersionId ELSE NULL END);
            DELETE FROM dbo.CmdletParameter WHERE CmdletName=@CmdletName;
            """;
        Exec(c, tx, sql,
            ("@CmdletName", d.Name), ("@Url", d.Url), ("@Synopsis", Cut(d.Synopsis, 4000)), ("@Description", d.Description), ("@UpdatedAt", d.UpdatedAt),
            ("@GitCommit", d.GitCommit), ("@Syntax", d.Syntax), ("@ParameterCount", d.Parameters.Count), ("@TocOnly", d.TocOnly),
            ("@AdminSummary", d.AdminSummary ?? ""), ("@IsRemoved", removed), ("@Definitional", definitional), ("@VersionId", versionId));

        if (d.Parameters.Count == 0) return;
        var table = new DataTable();
        table.Columns.Add("CmdletName", typeof(string));
        table.Columns.Add("ParamName", typeof(string));
        table.Columns.Add("Seq", typeof(int));
        table.Columns.Add("ParamType", typeof(string));
        table.Columns.Add("IsRequired", typeof(bool));
        table.Columns.Add("Description", typeof(string));
        var seq = 0;
        foreach (var p in d.Parameters.DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            table.Rows.Add(d.Name, Cut(p.Name, 200), seq++, Cut(p.Type, 400), p.Required, p.Description);
        using var bulk = new SqlBulkCopy(c, SqlBulkCopyOptions.Default, tx) { DestinationTableName = "dbo.CmdletParameter" };
        foreach (DataColumn col in table.Columns) bulk.ColumnMappings.Add(col.ColumnName, col.ColumnName);
        bulk.WriteToServer(table);
    }

    // ───────────────────────── 取得の記録

    /// <summary>取得を始める。確認待ちの古い取得は「新しい取得あり」で閉じる (古い差分を後から反映して現在値を巻き戻さないため)。</summary>
    public int CreateRun(FetchOptions options, string user)
    {
        using var c = Open();
        Exec(c, null, "UPDATE dbo.UpdateRun SET RunStatus=@s, FinishedAt=ISNULL(FinishedAt, SYSDATETIME()) WHERE RunStatus IN ('Review', 'Fetching')",
            ("@s", RunStatus.Superseded.ToString()));
        return Scalar<int>(c, null,
            "INSERT INTO dbo.UpdateRun (StartedAt, RunStatus, CreatedBy, Options) VALUES (SYSDATETIME(), @s, @u, @o); SELECT CAST(SCOPE_IDENTITY() AS INT)",
            ("@s", RunStatus.Fetching.ToString()), ("@u", user), ("@o", options.Describe()));
    }

    /// <summary>取得結果と差分を保存し、確認待ちにする (差分が無ければ「変化なし」)。</summary>
    public RunStatus SaveFetched(int runId, FetchResult result, IReadOnlyList<ItemDiff> diffs)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();

        var log = new DataTable();
        log.Columns.Add("RunId", typeof(int));
        log.Columns.Add("Seq", typeof(int));
        log.Columns.Add("Url", typeof(string));
        log.Columns.Add("HttpStatus", typeof(int));
        log.Columns.Add("Error", typeof(string));
        log.Columns.Add("ElapsedMs", typeof(int));
        var seq = 0;
        foreach (var l in result.Log) log.Rows.Add(runId, seq++, Cut(l.Url, 1000), l.Status, l.Error is null ? DBNull.Value : Cut(l.Error, 1000), l.ElapsedMs);
        Bulk(c, tx, "dbo.FetchLog", log);

        var staged = new DataTable();
        foreach (var (name, type) in new (string, Type)[]
                 {
                     ("RunId", typeof(int)), ("ItemKind", typeof(string)), ("ItemKey", typeof(string)), ("ItemName", typeof(string)), ("ChangeType", typeof(string)),
                     ("IsMinor", typeof(bool)), ("FieldsJson", typeof(string)), ("BeforeJson", typeof(string)), ("AfterJson", typeof(string)), ("Selected", typeof(bool)),
                 })
        {
            staged.Columns.Add(name, type);
        }

        foreach (var d in diffs)
        {
            staged.Rows.Add(runId, d.Kind.ToString(), d.Key, Cut(d.Name, 500), d.Type.ToString(), d.IsMinor, Json.Serialize(d.Fields),
                (object?)d.BeforeJson ?? DBNull.Value, (object?)d.AfterJson ?? DBNull.Value, d.DefaultSelected);
        }

        Bulk(c, tx, "dbo.StagedChange", staged);

        var definitional = diffs.Count(d => d.DefaultSelected);
        var status = definitional > 0 || diffs.Any(d => d.Type == ChangeType.MetaOnly) ? RunStatus.Review : RunStatus.NoChange;
        var message = string.Join("\n", result.SourceErrors);
        if (status == RunStatus.NoChange) message = ("定義に変化はありませんでした。\n" + message).Trim();
        Exec(c, tx, """
            UPDATE dbo.UpdateRun SET RunStatus=@s, FinishedAt=SYSDATETIME(), Tried=@t, Succeeded=@ok, FailedCount=@ng, Message=@m WHERE RunId=@id
            """, ("@s", status.ToString()), ("@t", result.Tried), ("@ok", result.Succeeded), ("@ng", result.Failed), ("@m", message), ("@id", runId));
        tx.Commit();
        return status;
    }

    public void FailRun(int runId, RunStatus status, string message)
    {
        using var c = Open();
        Exec(c, null, "UPDATE dbo.UpdateRun SET RunStatus=@s, FinishedAt=SYSDATETIME(), Message=@m WHERE RunId=@id",
            ("@s", status.ToString()), ("@m", message), ("@id", runId));
    }

    public List<RunInfo> GetRuns(int limit = 200)
    {
        using var c = Open();
        return Query(c, null, $"SELECT TOP ({limit}) {RunColumns} FROM dbo.UpdateRun ORDER BY RunId DESC", ReadRun);
    }

    public RunInfo? GetRun(int runId)
    {
        using var c = Open();
        return Query(c, null, $"SELECT {RunColumns} FROM dbo.UpdateRun WHERE RunId=@id", ReadRun, ("@id", runId)).FirstOrDefault();
    }

    /// <summary>確認待ちの取得 (あれば最新の 1 件)。</summary>
    public RunInfo? GetPendingRun()
    {
        using var c = Open();
        return Query(c, null, $"SELECT TOP (1) {RunColumns} FROM dbo.UpdateRun WHERE RunStatus='Review' ORDER BY RunId DESC", ReadRun).FirstOrDefault();
    }

    private const string RunColumns =
        "RunId, StartedAt, FinishedAt, RunStatus, CreatedBy, Options, Tried, Succeeded, FailedCount, Message, VersionId, AppliedBy, AppliedAt";

    private static RunInfo ReadRun(SqlDataReader r) => new(
        r.GetInt32(0), r.GetDateTime(1), r.IsDBNull(2) ? null : r.GetDateTime(2), Enum.Parse<RunStatus>(r.GetString(3)), r.GetString(4), r.GetString(5),
        r.GetInt32(6), r.GetInt32(7), r.GetInt32(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetInt32(10), NullStr(r, 11),
        r.IsDBNull(12) ? null : r.GetDateTime(12));

    public List<FetchLogRow> GetFetchLog(int runId)
    {
        using var c = Open();
        return Query(c, null, "SELECT Seq, Url, HttpStatus, Error, ElapsedMs FROM dbo.FetchLog WHERE RunId=@id ORDER BY Seq",
            r => new FetchLogRow(r.GetInt32(0), r.GetString(1), r.GetInt32(2), NullStr(r, 3), r.GetInt32(4)), ("@id", runId));
    }

    public List<StagedRow> GetStaged(int runId, bool includeBodies = true)
    {
        using var c = Open();
        var cols = includeBodies ? "BeforeJson, AfterJson" : "NULL, NULL";
        return Query(c, null, $"SELECT StagedId, RunId, ItemKind, ItemKey, ItemName, ChangeType, FieldsJson, {cols}, Selected FROM dbo.StagedChange WHERE RunId=@id ORDER BY StagedId",
            r => new StagedRow(r.GetInt32(0), r.GetInt32(1), new ItemDiff
            {
                Kind = Enum.Parse<ItemKind>(r.GetString(2)),
                Key = r.GetString(3),
                Name = r.GetString(4),
                Type = Enum.Parse<ChangeType>(r.GetString(5)),
                Fields = Json.Deserialize<List<FieldChange>>(r.GetString(6)),
                BeforeJson = NullStr(r, 7),
                AfterJson = NullStr(r, 8),
            }, r.GetBoolean(9)), ("@id", runId));
    }

    /// <summary>確認待ちの差分 1 件の、項目全体の JSON (変わる前・後)。</summary>
    public (string? Before, string? After) GetStagedJson(int stagedId)
    {
        using var c = Open();
        return Query(c, null, "SELECT BeforeJson, AfterJson FROM dbo.StagedChange WHERE StagedId=@id", r => (NullStr(r, 0), NullStr(r, 1)), ("@id", stagedId)).FirstOrDefault();
    }

    public void SetSelected(int stagedId, bool selected)
    {
        using var c = Open();
        Exec(c, null, "UPDATE dbo.StagedChange SET Selected=@s WHERE StagedId=@id AND ChangeType NOT IN ('FetchFailed', 'MetaOnly')", ("@s", selected), ("@id", stagedId));
    }

    public void SetSelected(IEnumerable<int> stagedIds, bool selected)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var id in stagedIds)
            Exec(c, tx, "UPDATE dbo.StagedChange SET Selected=@s WHERE StagedId=@id AND ChangeType NOT IN ('FetchFailed', 'MetaOnly')", ("@s", selected), ("@id", id));
        tx.Commit();
    }

    public void DiscardRun(int runId, string user)
    {
        using var c = Open();
        Exec(c, null, "UPDATE dbo.UpdateRun SET RunStatus=@s, AppliedBy=@u, AppliedAt=SYSDATETIME() WHERE RunId=@id AND RunStatus='Review'",
            ("@s", RunStatus.Discarded.ToString()), ("@u", user), ("@id", runId));
    }

    // ───────────────────────── 反映

    /// <summary>
    /// 確認待ちの取得のうち、選んだ差分を現在値に反映して新しい版を作る。付随情報だけの差分は選ばなくても書き換える。
    /// 定義が 1 件も変わらなければ版は作らず null を返す。
    /// </summary>
    public VersionInfo? ApplyRun(int runId, string comment, string user, VersionKind kind = VersionKind.LearnSync)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var status = Scalar<string>(c, tx, "SELECT RunStatus FROM dbo.UpdateRun WITH (UPDLOCK) WHERE RunId=@id", ("@id", runId));
        if (status != nameof(RunStatus.Review))
            throw new InvalidOperationException($"この取得は「{Labels.Of(Enum.Parse<RunStatus>(status))}」のため反映できません。");

        var rows = Query(c, tx, """
            SELECT StagedId, ItemKind, ItemKey, ItemName, ChangeType, IsMinor, FieldsJson, BeforeJson, AfterJson
            FROM dbo.StagedChange WHERE RunId=@id AND (ChangeType='MetaOnly' OR (Selected=1 AND ChangeType<>'FetchFailed')) ORDER BY StagedId
            """, r => (Kind: Enum.Parse<ItemKind>(r.GetString(1)), Key: r.GetString(2), Name: r.GetString(3), Type: Enum.Parse<ChangeType>(r.GetString(4)),
                IsMinor: r.GetBoolean(5), Fields: r.GetString(6), Before: NullStr(r, 7), After: NullStr(r, 8)), ("@id", runId));

        var definitional = rows.Where(r => r.Type != ChangeType.MetaOnly).ToList();
        VersionInfo? version = null;
        var versionId = 0;
        if (definitional.Count > 0)
        {
            version = CreateVersion(c, tx, kind, runId, comment, user,
                definitional.Count(r => r.Type is ChangeType.Added or ChangeType.Restored),
                definitional.Count(r => r.Type == ChangeType.Changed),
                definitional.Count(r => r.Type == ChangeType.Removed));
            versionId = version.VersionId;
        }

        foreach (var row in rows)
        {
            var isDef = row.Type != ChangeType.MetaOnly;
            var removed = row.Type == ChangeType.Removed;
            string? beforeNow;
            string? afterNow;
            if (row.Kind == ItemKind.Feature)
            {
                var current = GetFeature(c, tx, row.Key);
                var def = removed ? current : row.After is null ? null : Json.Deserialize<FeatureDef>(row.After);
                if (def is null) continue;
                if (current is not null && !removed) KeepLocalFeatureFields(current, def);
                if (!isDef && current is null) continue;
                UpsertFeature(c, tx, def, isDef ? versionId : 0, isDef, removed);
                beforeNow = current is null ? null : Json.Serialize(current);
                afterNow = removed ? null : Json.Serialize(def);
            }
            else
            {
                var current = GetCmdlet(c, tx, row.Key);
                var def = removed ? current : row.After is null ? null : Json.Deserialize<CmdletDef>(row.After);
                if (def is null) continue;
                if (current is not null && !removed) def.AdminSummary = current.AdminSummary;
                if (!isDef && current is null) continue;
                UpsertCmdlet(c, tx, def, isDef ? versionId : 0, isDef, removed);
                beforeNow = current is null ? null : Json.Serialize(current);
                afterNow = removed ? null : Json.Serialize(def);
            }

            if (!isDef) continue;
            InsertHistory(c, tx, versionId, row.Kind, row.Key, row.Name, row.Type.ToString(), row.IsMinor, row.Fields, beforeNow, afterNow);
            MarkRecheck(c, tx, row.Kind, row.Key, version!.VersionNo, row.Type, Json.Deserialize<List<FieldChange>>(row.Fields), row.IsMinor);
        }

        Exec(c, tx, "UPDATE dbo.UpdateRun SET RunStatus=@s, VersionId=@v, AppliedBy=@u, AppliedAt=SYSDATETIME() WHERE RunId=@id",
            ("@s", RunStatus.Applied.ToString()), ("@v", version is null ? DBNull.Value : version.VersionId), ("@u", user), ("@id", runId));
        tx.Commit();
        return version;
    }

    /// <summary>取得してから反映するまでの間に手で直した値・補足を消さないよう、DB の今の値を引き継ぐ。</summary>
    private static void KeepLocalFeatureFields(FeatureDef current, FeatureDef def)
    {
        def.AdminSummary = current.AdminSummary;
        def.ManualFields = [.. current.ManualFields];
        foreach (var field in current.ManualFields) CopyEditable(current, def, field);
    }

    private static void CopyEditable(FeatureDef from, FeatureDef to, string field)
    {
        switch (field)
        {
            case "TitleJa": to.TitleJa = from.TitleJa; break;
            case "DescriptionJa": to.DescriptionJa = from.DescriptionJa; break;
            case "CategoryJa": to.CategoryJa = from.CategoryJa; break;
            case "Tags": to.Tags = [.. from.Tags]; break;
        }
    }

    private static string GetEditable(FeatureDef f, string field) => field switch
    {
        "TitleJa" => f.TitleJa,
        "DescriptionJa" => f.DescriptionJa,
        "CategoryJa" => f.CategoryJa,
        "Tags" => string.Join("・", f.Tags),
        _ => "",
    };

    /// <summary>確認済み・利用中・対象外にしていた項目が変わったら「要再確認」にする。日本語訳などの軽微な変化では印を付けない。</summary>
    private static void MarkRecheck(SqlConnection c, SqlTransaction tx, ItemKind kind, string key, int versionNo, ChangeType type, List<FieldChange> fields, bool minor)
    {
        if (minor && type == ChangeType.Changed) return;
        var what = type switch
        {
            ChangeType.Removed => "Learn の目次から消えました",
            ChangeType.Restored => "Learn に再び載りました",
            ChangeType.Added => "Learn に載りました",
            _ => string.Join("・", fields.Where(f => !f.Minor).Select(f => f.Label).Distinct()) + " が変わりました",
        };
        Exec(c, tx, """
            UPDATE dbo.AdminNote SET NeedsRecheck=1, RecheckReason=@r
            WHERE ItemKind=@k AND ItemKey=@key AND NoteStatus<>'Unreviewed'
            """, ("@r", Cut($"版 {versionNo}: {what}", 1000)), ("@k", kind.ToString()), ("@key", key));
    }

    private static VersionInfo CreateVersion(SqlConnection c, SqlTransaction tx, VersionKind kind, int? runId, string comment, string user, int added, int changed, int removed)
    {
        var no = Scalar<int>(c, tx, "SELECT ISNULL(MAX(VersionNo), 0) + 1 FROM dbo.DefinitionVersion WITH (UPDLOCK, HOLDLOCK)");
        var now = DateTime.Now;
        var id = Scalar<int>(c, tx, """
            INSERT INTO dbo.DefinitionVersion (VersionNo, CreatedAt, CreatedBy, VersionKind, RunId, Comment, AddedCount, ChangedCount, RemovedCount)
            VALUES (@no, @at, @by, @k, @run, @cm, @a, @c, @r); SELECT CAST(SCOPE_IDENTITY() AS INT)
            """, ("@no", no), ("@at", now), ("@by", user), ("@k", kind.ToString()), ("@run", runId), ("@cm", comment ?? ""), ("@a", added), ("@c", changed), ("@r", removed));
        return new VersionInfo(id, no, now, user, kind, runId, comment ?? "", added, changed, removed);
    }

    private static void InsertHistory(SqlConnection c, SqlTransaction tx, int versionId, ItemKind kind, string key, string name, string changeType, bool minor,
        string fieldsJson, string? before, string? after)
    {
        Exec(c, tx, """
            INSERT INTO dbo.ItemHistory (VersionId, ItemKind, ItemKey, ItemName, ChangeType, IsMinor, FieldsJson, BeforeJson, AfterJson)
            VALUES (@v, @k, @key, @n, @t, @m, @f, @b, @a)
            """, ("@v", versionId), ("@k", kind.ToString()), ("@key", key), ("@n", Cut(name, 500)), ("@t", changeType), ("@m", minor), ("@f", fieldsJson),
            ("@b", before), ("@a", after));
    }

    // ───────────────────────── 手動の編集・巻き戻し

    /// <summary>
    /// 機能の欄を手で直す。直した欄は ManualFields に入り、次に Learn から取ったときに上書きされない。
    /// <paramref name="releaseFields"/> に入れた欄は手動の印を外す (次の取得で Learn の値に戻る)。
    /// </summary>
    public VersionInfo? SaveManualEdit(string key, IReadOnlyDictionary<string, string> values, string adminSummary, IEnumerable<string> releaseFields, string comment, string user)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var current = GetFeature(c, tx, key) ?? throw new InvalidOperationException("機能が見つかりません: " + key);
        var after = current.Clone();
        var changes = new List<FieldChange>();
        foreach (var (field, value) in values)
        {
            var before = GetEditable(current, field);
            var v = value.Trim();
            if (before == v) continue;
            switch (field)
            {
                case "TitleJa": after.TitleJa = v; break;
                case "DescriptionJa": after.DescriptionJa = v; break;
                case "CategoryJa": after.CategoryJa = v; break;
                case "Tags": after.Tags = v.Split(['・', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList(); break;
                default: throw new ArgumentException("手で直せない欄です: " + field);
            }

            if (!after.ManualFields.Contains(field)) after.ManualFields.Add(field);
            changes.Add(new FieldChange { Field = field, Label = DiffEngine.FeatureFieldLabel(field) + " (手動)", Before = before, After = v, Minor = true });
        }

        foreach (var field in releaseFields)
        {
            if (after.ManualFields.Remove(field))
                changes.Add(new FieldChange { Field = "release:" + field, Label = DiffEngine.FeatureFieldLabel(field) + " の手動の印を外した", Before = "手動", After = "Learn の値に従う", Minor = true });
        }

        if ((current.AdminSummary ?? "") != (adminSummary ?? "").Trim())
        {
            after.AdminSummary = (adminSummary ?? "").Trim();
            changes.Add(new FieldChange { Field = "AdminSummary", Label = "管理者の補足", Before = current.AdminSummary ?? "", After = after.AdminSummary, Minor = true, Multiline = true });
        }

        if (changes.Count == 0)
        {
            tx.Rollback();
            return null;
        }

        var version = CreateVersion(c, tx, VersionKind.ManualEdit, null, comment, user, 0, 1, 0);
        UpsertFeature(c, tx, after, version.VersionId, true, current.IsRemoved);
        InsertHistory(c, tx, version.VersionId, ItemKind.Feature, key, after.DisplayTitle, "ManualEdit", true, Json.Serialize(changes), Json.Serialize(current), Json.Serialize(after));
        tx.Commit();
        return version;
    }

    /// <summary>コマンドレットの管理者の補足を直す。</summary>
    public VersionInfo? SaveCmdletSummary(string name, string adminSummary, string comment, string user)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var current = GetCmdlet(c, tx, name) ?? throw new InvalidOperationException("コマンドレットが見つかりません: " + name);
        var summary = (adminSummary ?? "").Trim();
        if (current.AdminSummary == summary)
        {
            tx.Rollback();
            return null;
        }

        var after = current.Clone();
        after.AdminSummary = summary;
        var changes = new List<FieldChange> { new() { Field = "AdminSummary", Label = "管理者の補足", Before = current.AdminSummary, After = summary, Minor = true, Multiline = true } };
        var version = CreateVersion(c, tx, VersionKind.ManualEdit, null, comment, user, 0, 1, 0);
        UpsertCmdlet(c, tx, after, version.VersionId, true, current.IsRemoved);
        InsertHistory(c, tx, version.VersionId, ItemKind.Cmdlet, name, name, "ManualEdit", true, Json.Serialize(changes), Json.Serialize(current), Json.Serialize(after));
        tx.Commit();
        return version;
    }

    /// <summary>履歴の 1 行を「変わる前」に戻す。追加だった行を戻すと、その項目は消えた扱いになる。新しい版として記録する。</summary>
    public VersionInfo Revert(long historyId, string comment, string user)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var h = Query(c, tx, "SELECT ItemKind, ItemKey, ItemName, BeforeJson FROM dbo.ItemHistory WHERE HistoryId=@id",
            r => (Kind: Enum.Parse<ItemKind>(r.GetString(0)), Key: r.GetString(1), Name: r.GetString(2), Before: NullStr(r, 3)), ("@id", historyId)).FirstOrDefault();
        if (h.Key is null) throw new InvalidOperationException("履歴が見つかりません。");

        var version = CreateVersion(c, tx, VersionKind.Revert, null, comment, user, 0, 1, 0);
        string? beforeNow;
        string? afterNow;
        var fields = new List<FieldChange>();
        if (h.Kind == ItemKind.Feature)
        {
            var current = GetFeature(c, tx, h.Key);
            var target = h.Before is null ? current : Json.Deserialize<FeatureDef>(h.Before);
            if (target is null) throw new InvalidOperationException("戻す先の値がありません。");
            var removed = h.Before is null;
            UpsertFeature(c, tx, target, version.VersionId, true, removed);
            beforeNow = current is null ? null : Json.Serialize(current);
            afterNow = removed ? null : Json.Serialize(target);
            fields.Add(new FieldChange { Field = "Revert", Label = removed ? "追加を取り消し (消えた扱いにする)" : $"履歴 {historyId} の変わる前に戻した", After = target.DisplayTitle });
        }
        else
        {
            var current = GetCmdlet(c, tx, h.Key);
            var target = h.Before is null ? current : Json.Deserialize<CmdletDef>(h.Before);
            if (target is null) throw new InvalidOperationException("戻す先の値がありません。");
            var removed = h.Before is null;
            UpsertCmdlet(c, tx, target, version.VersionId, true, removed);
            beforeNow = current is null ? null : Json.Serialize(current);
            afterNow = removed ? null : Json.Serialize(target);
            fields.Add(new FieldChange { Field = "Revert", Label = removed ? "追加を取り消し (消えた扱いにする)" : $"履歴 {historyId} の変わる前に戻した", After = target.Name });
        }

        InsertHistory(c, tx, version.VersionId, h.Kind, h.Key, h.Name, "Revert", false, Json.Serialize(fields), beforeNow, afterNow);
        tx.Commit();
        return version;
    }

    // ───────────────────────── 版と履歴

    public List<VersionInfo> GetVersions()
    {
        using var c = Open();
        return Query(c, null, "SELECT VersionId, VersionNo, CreatedAt, CreatedBy, VersionKind, RunId, Comment, AddedCount, ChangedCount, RemovedCount FROM dbo.DefinitionVersion ORDER BY VersionNo DESC",
            r => new VersionInfo(r.GetInt32(0), r.GetInt32(1), r.GetDateTime(2), r.GetString(3), Enum.Parse<VersionKind>(r.GetString(4)),
                r.IsDBNull(5) ? null : r.GetInt32(5), r.GetString(6), r.GetInt32(7), r.GetInt32(8), r.GetInt32(9)));
    }

    public List<HistoryRow> GetHistoryForVersion(int versionId, bool includeBodies = false) =>
        GetHistory("h.VersionId=@p", versionId, includeBodies);

    public List<HistoryRow> GetHistoryForItem(ItemKind kind, string key, bool includeBodies = false)
    {
        using var c = Open();
        return QueryHistory(c, "h.ItemKind=@k AND h.ItemKey=@p", key, includeBodies, ("@k", kind.ToString()));
    }

    public HistoryRow? GetHistoryRow(long historyId)
    {
        using var c = Open();
        return QueryHistory(c, "h.HistoryId=@p", historyId, true).FirstOrDefault();
    }

    private List<HistoryRow> GetHistory(string where, object p, bool includeBodies)
    {
        using var c = Open();
        return QueryHistory(c, where, p, includeBodies);
    }

    private static List<HistoryRow> QueryHistory(SqlConnection c, string where, object p, bool includeBodies, params (string, object?)[] extra)
    {
        var cols = includeBodies ? "h.BeforeJson, h.AfterJson" : "NULL, NULL";
        var args = new List<(string, object?)> { ("@p", p) };
        args.AddRange(extra);
        return Query(c, null, $"""
            SELECT h.HistoryId, h.VersionId, v.VersionNo, v.CreatedAt, v.CreatedBy, v.VersionKind, h.ItemKind, h.ItemKey, h.ItemName, h.ChangeType, h.IsMinor,
                   h.FieldsJson, {cols}
            FROM dbo.ItemHistory h JOIN dbo.DefinitionVersion v ON v.VersionId = h.VersionId
            WHERE {where} ORDER BY v.VersionNo DESC, h.HistoryId
            """, r => new HistoryRow(r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetDateTime(3), r.GetString(4), Enum.Parse<VersionKind>(r.GetString(5)),
                Enum.Parse<ItemKind>(r.GetString(6)), r.GetString(7), r.GetString(8), r.GetString(9), r.GetBoolean(10),
                Json.Deserialize<List<FieldChange>>(r.GetString(11)), NullStr(r, 12), NullStr(r, 13)), [.. args]);
    }

    /// <summary>項目ごとの「最後に変わった版の番号」。一覧で「最近変わった」を出すのに使う。</summary>
    public Dictionary<(ItemKind, string), int> GetLastChangedVersionNos()
    {
        using var c = Open();
        var map = new Dictionary<(ItemKind, string), int>();
        foreach (var (k, key, no) in Query(c, null, """
                     SELECT 'Feature', f.FeatureKey, v.VersionNo FROM dbo.Feature f JOIN dbo.DefinitionVersion v ON v.VersionId = f.LastChangedVersionId
                     UNION ALL
                     SELECT 'Cmdlet', m.CmdletName, v.VersionNo FROM dbo.Cmdlet m JOIN dbo.DefinitionVersion v ON v.VersionId = m.LastChangedVersionId
                     """, r => (Enum.Parse<ItemKind>(r.GetString(0)), r.GetString(1), r.GetInt32(2))))
        {
            map[(k, key)] = no;
        }

        return map;
    }

    // ───────────────────────── 把握状況

    public Dictionary<(ItemKind, string), AdminNote> GetNotes()
    {
        using var c = Open();
        return Query(c, null, $"SELECT {NoteColumns} FROM dbo.AdminNote", ReadNote).ToDictionary(n => (n.Kind, n.Key));
    }

    private const string NoteColumns = "ItemKind, ItemKey, NoteStatus, Importance, Memo, OwnSetting, NeedsRecheck, RecheckReason, ConfirmedAt, UpdatedAt, UpdatedBy";

    private static AdminNote ReadNote(SqlDataReader r) => new()
    {
        Kind = Enum.Parse<ItemKind>(r.GetString(0)),
        Key = r.GetString(1),
        Status = Enum.Parse<NoteStatus>(r.GetString(2)),
        Importance = Enum.Parse<Importance>(r.GetString(3)),
        Memo = r.GetString(4),
        OwnSetting = r.GetString(5),
        NeedsRecheck = r.GetBoolean(6),
        RecheckReason = r.GetString(7),
        ConfirmedAt = r.IsDBNull(8) ? null : r.GetDateTime(8),
        UpdatedAt = r.GetDateTime(9),
        UpdatedBy = r.GetString(10),
    };

    /// <summary>把握状況を保存する。状態を未確認以外にしたら「要再確認」の印は外れる (確認し直したとみなす)。</summary>
    public AdminNote SaveNote(AdminNote note, string user)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var before = Query(c, tx, $"SELECT {NoteColumns} FROM dbo.AdminNote WHERE ItemKind=@k AND ItemKey=@key", ReadNote,
            ("@k", note.Kind.ToString()), ("@key", note.Key)).FirstOrDefault();
        var after = note.Clone();
        after.UpdatedAt = DateTime.Now;
        after.UpdatedBy = user;
        var statusChanged = before is null || before.Status != after.Status;
        if (after.Status != NoteStatus.Unreviewed && (statusChanged || before?.NeedsRecheck == true && !after.NeedsRecheck))
        {
            after.ConfirmedAt = after.UpdatedAt;
        }

        if (!after.NeedsRecheck) after.RecheckReason = "";
        Exec(c, tx, """
            UPDATE dbo.AdminNote SET NoteStatus=@s, Importance=@i, Memo=@m, OwnSetting=@o, NeedsRecheck=@nr, RecheckReason=@rr, ConfirmedAt=@ca, UpdatedAt=@ua, UpdatedBy=@ub
            WHERE ItemKind=@k AND ItemKey=@key;
            IF @@ROWCOUNT = 0
            INSERT INTO dbo.AdminNote (ItemKind, ItemKey, NoteStatus, Importance, Memo, OwnSetting, NeedsRecheck, RecheckReason, ConfirmedAt, UpdatedAt, UpdatedBy)
            VALUES (@k, @key, @s, @i, @m, @o, @nr, @rr, @ca, @ua, @ub);
            INSERT INTO dbo.AdminNoteHistory (ItemKind, ItemKey, ChangedAt, ChangedBy, BeforeJson, AfterJson) VALUES (@k, @key, @ua, @ub, @bj, @aj);
            """, ("@k", after.Kind.ToString()), ("@key", after.Key), ("@s", after.Status.ToString()), ("@i", after.Importance.ToString()), ("@m", after.Memo ?? ""),
            ("@o", after.OwnSetting ?? ""), ("@nr", after.NeedsRecheck), ("@rr", Cut(after.RecheckReason ?? "", 1000)), ("@ca", after.ConfirmedAt), ("@ua", after.UpdatedAt),
            ("@ub", user), ("@bj", before is null ? null : Json.Serialize(before)), ("@aj", Json.Serialize(after)));
        tx.Commit();
        return after;
    }

    public List<NoteHistoryRow> GetNoteHistory(ItemKind kind, string key)
    {
        using var c = Open();
        return Query(c, null, "SELECT ChangedAt, ChangedBy, BeforeJson, AfterJson FROM dbo.AdminNoteHistory WHERE ItemKind=@k AND ItemKey=@key ORDER BY NoteHistoryId DESC",
            r => new NoteHistoryRow(r.GetDateTime(0), r.GetString(1), r.IsDBNull(2) ? null : Json.Deserialize<AdminNote>(r.GetString(2)), Json.Deserialize<AdminNote>(r.GetString(3))),
            ("@k", kind.ToString()), ("@key", key));
    }

    // ───────────────────────── 下回り

    private static string? NullStr(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static string Cut(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];

    private static SqlCommand Command(SqlConnection c, SqlTransaction? tx, string sql, (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.CommandTimeout = 300;
        foreach (var (name, value) in args)
        {
            var p = cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
            if (value is string s) p.Size = s.Length > 4000 ? -1 : 4000;
        }

        return cmd;
    }

    private static void Exec(SqlConnection c, SqlTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        cmd.ExecuteNonQuery();
    }

    private static T Scalar<T>(SqlConnection c, SqlTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T));
    }

    private static List<T> Query<T>(SqlConnection c, SqlTransaction? tx, string sql, Func<SqlDataReader, T> read, params (string, object?)[] args)
    {
        using var cmd = Command(c, tx, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(read(r));
        return list;
    }

    private static void Bulk(SqlConnection c, SqlTransaction tx, string table, DataTable data)
    {
        if (data.Rows.Count == 0) return;
        using var bulk = new SqlBulkCopy(c, SqlBulkCopyOptions.Default, tx) { DestinationTableName = table, BulkCopyTimeout = 600 };
        foreach (DataColumn col in data.Columns) bulk.ColumnMappings.Add(col.ColumnName, col.ColumnName);
        bulk.WriteToServer(data);
    }
}
