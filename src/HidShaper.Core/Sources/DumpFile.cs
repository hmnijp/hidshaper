using System.Globalization;
using System.Text.Json;
using HidShaper.Core.Profiles.Json;

namespace HidShaper.Core.Sources;

public sealed record DumpHeader(int Schema, string Device, DateTimeOffset Start);

public sealed record DumpEntry(double T, byte[] Data);

/// <summary>
/// JSON Lines dump of raw source reports: an optional header line
/// <c>{"schema":1,"device":"...","start":"..."}</c> followed by
/// <c>{"t":1.234567,"data":"0100..."}</c> lines (<c>t</c> is seconds since start).
/// </summary>
public static class DumpFile
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions HeaderOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string FormatHeader(string device, DateTimeOffset start) =>
        JsonSerializer.Serialize(new DumpHeader(SchemaVersion, device, start), HeaderOptions);

    public static string FormatReport(double t, ReadOnlySpan<byte> data) =>
        string.Create(CultureInfo.InvariantCulture, $"{{\"t\":{t:0.000000},\"data\":\"{Convert.ToHexString(data).ToLowerInvariant()}\"}}");

    public sealed record DumpContent(DumpHeader? Header, IReadOnlyList<DumpEntry> Entries);

    public static DumpContent Read(string path)
    {
        DumpHeader? header = null;
        var entries = new List<DumpEntry>();
        var lineNo = 0;
        foreach (var raw in File.ReadLines(path))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0)
                continue;

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new FormatException("expected a JSON object");

                if (root.TryGetProperty("schema", out var schema))
                {
                    if (schema.GetInt32() != SchemaVersion)
                        throw new FormatException($"unsupported dump schema version {schema.GetInt32()} (expected {SchemaVersion})");
                    var device = root.TryGetProperty("device", out var dev) ? dev.GetString() ?? "" : "";
                    var start = root.TryGetProperty("start", out var st) ? st.GetDateTimeOffset() : default;
                    header = new DumpHeader(SchemaVersion, device, start);
                    continue;
                }

                if (!root.TryGetProperty("t", out var tEl) || !root.TryGetProperty("data", out var dataEl))
                    throw new FormatException("expected an object with 't' and 'data'");

                var t = tEl.GetDouble();
                var data = HexBytes.Parse(dataEl.GetString() ?? "").Bytes;
                if (data.Length == 0)
                    throw new FormatException("empty report");
                entries.Add(new DumpEntry(t, data));
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
            {
                throw new FormatException($"{path}:{lineNo}: {ex.Message}", ex);
            }
        }

        return new DumpContent(header, entries);
    }

    public static string FormatConsole(double t, ReadOnlySpan<byte> data) =>
        string.Create(CultureInfo.InvariantCulture, $"{t,10:0.000000}  {HexSpaced(data)}");

    private static string HexSpaced(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
            return "";
        var chars = new char[data.Length * 3 - 1];
        var pos = 0;
        for (var i = 0; i < data.Length; i++)
        {
            if (i > 0)
                chars[pos++] = ' ';
            var b = data[i];
            chars[pos++] = HexDigit(b >> 4);
            chars[pos++] = HexDigit(b & 0x0F);
        }

        return new string(chars);
    }

    private static char HexDigit(int v) => (char)(v < 10 ? '0' + v : 'a' + (v - 10));
}
