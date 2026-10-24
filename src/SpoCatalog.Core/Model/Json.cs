using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace SpoCatalog.Core.Model;

/// <summary>DB の JSON 列・控えファイルで共通に使う書式。日本語をエスケープせずに残す。</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidDataException("JSON が空です。");

    public static T Clone<T>(T value) => Deserialize<T>(Serialize(value));

    public static void WriteSnapshot(Snapshot snapshot, string path)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot, Options));
        if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            using var file = File.Create(path);
            using var gz = new GZipStream(file, CompressionLevel.SmallestSize);
            gz.Write(bytes);
        }
        else
        {
            File.WriteAllBytes(path, bytes);
        }
    }

    public static Snapshot ReadSnapshot(Stream stream, bool gzip)
    {
        using var input = gzip ? new GZipStream(stream, CompressionMode.Decompress) : stream;
        return JsonSerializer.Deserialize<Snapshot>(input, Options) ?? new Snapshot();
    }

    public static Snapshot ReadSnapshot(string path)
    {
        using var file = File.OpenRead(path);
        return ReadSnapshot(file, path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Core に埋め込んだ控え。無ければ null。</summary>
    public static Snapshot? ReadSeed()
    {
        using var stream = typeof(Json).Assembly.GetManifestResourceStream("SpoCatalog.seed-snapshot.json.gz");
        return stream is null ? null : ReadSnapshot(stream, gzip: true);
    }
}
