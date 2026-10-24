using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace SpoCatalog.Core.Data;

/// <summary>
/// 接続先の決め方と LocalDB の専用インスタンスの用意。
/// 既定は (localdb)\SpoCatalog の SpoCatalog データベース。
/// 別の SQL Server を使うときは 環境変数 SPOCATALOG_CONNECTION か、実行ファイルの隣の connection.txt に接続文字列を書く。
/// </summary>
public static class LocalDb
{
    public const string InstanceName = "SpoCatalog";
    public const string DatabaseName = "SpoCatalog";
    public const string EnvVar = "SPOCATALOG_CONNECTION";
    public const string FileName = "connection.txt";

    public static string DefaultConnectionString(string database = DatabaseName) =>
        $@"Server=(localdb)\{InstanceName};Database={database};Integrated Security=true;TrustServerCertificate=true;Connect Timeout=60";

    /// <summary>コマンドライン &gt; 環境変数 &gt; connection.txt &gt; 既定 の順に決める。</summary>
    public static string Resolve(string? fromArgs, string baseDir)
    {
        if (!string.IsNullOrWhiteSpace(fromArgs)) return fromArgs.Trim();
        if (Environment.GetEnvironmentVariable(EnvVar) is { Length: > 0 } env) return env.Trim();
        var file = Path.Combine(baseDir, FileName);
        if (File.Exists(file))
        {
            var line = File.ReadAllLines(file).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
            if (line is not null) return line;
        }

        return DefaultConnectionString();
    }

    /// <summary>接続文字列が (localdb)\名前 を指していれば、そのインスタンスを作って起動する。</summary>
    public static void EnsureInstance(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        var server = builder.DataSource.Trim();
        const string prefix = @"(localdb)\";
        if (!server.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
        var name = server[prefix.Length..];
        if (name.Equals("MSSQLLocalDB", StringComparison.OrdinalIgnoreCase)) return;

        var info = Run("info");
        if (!info.Split('\n').Any(l => l.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Run($"create \"{name}\"");
        }

        Run($"start \"{name}\"");
    }

    private static string Run(string args)
    {
        var psi = new ProcessStartInfo("sqllocaldb", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        try
        {
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(60_000);
            return output;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "SQL Server Express LocalDB (sqllocaldb.exe) を起動できませんでした。LocalDB を入れるか、" +
                $"環境変数 {EnvVar} か {FileName} で別の SQL Server を指定してください。({ex.Message})", ex);
        }
    }
}
