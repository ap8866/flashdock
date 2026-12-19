using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlashDock.Core;

public sealed record BusHeader(string Format, string Transport, BusSettings Settings, string Source, DateTimeOffset StartedUtc);
public sealed record BusEntry(long TimeMs, string Direction, string Hex)
{
    public byte[] Bytes => Convert.FromHexString(Hex);
    public bool Tx => Direction == "TX";
}

public sealed record BusRecording(BusHeader Header, IReadOnlyList<BusEntry> Entries)
{
    public const int Limit = 32 * 1024 * 1024;
    public const int MaxEntries = 100000;
    public const string Format = "flashdock-bus-1";
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, MaxDepth = 4,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        IgnoreReadOnlyProperties = true, NumberHandling = JsonNumberHandling.Strict
    };

    private static void Add(List<BusEntry> rows, BusEntry? row)
    {
        if (row == null || row.TimeMs < (rows.Count == 0 ? 0 : rows[^1].TimeMs) ||
            row.TimeMs > 86_400_000 || row.Direction is not ("RX" or "TX") ||
            row.Hex.Length is < 2 or > 3028 || row.Hex.Length % 2 != 0 || !row.Hex.All(char.IsAsciiHexDigit))
            throw new FormatException($"Invalid event on line {rows.Count+2}.");
        rows.Add(row);
    }

    // CSV files have no bus metadata. Only use the explicitly selected profile and settings.
    public static BusRecording FromCsv(string text, BusProfile profile, BusSettings settings)
    {
        if (text.Length > Limit) throw new FormatException("Recording exceeds 32 MiB.");
        _ = new BusCodec(profile,settings);
        using var lines = new StringReader(text);
        if (lines.ReadLine()?.TrimStart('\uFEFF') != "time_ms,direction,hex")
            throw new FormatException("Expected time_ms,direction,hex. Open I²C logic samples in Signals & registers.");
        List<BusEntry> rows = [];
        while (lines.ReadLine() is { } line)
        {
            if (line.Length > 4600 || rows.Count == MaxEntries) throw new FormatException("Recording limits exceeded.");
            var fields = line.Split(',',4,StringSplitOptions.TrimEntries);
            if (fields.Length != 3 || !long.TryParse(fields[0],NumberStyles.None,CultureInfo.InvariantCulture,out long time))
                throw new FormatException($"Invalid CSV line {rows.Count+2}.");
            var groups = fields[2].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (groups.Length > 1 && groups.Any(g => g.Length != 2))
                throw new FormatException($"Expected two hex digits per byte on line {rows.Count+2}.");
            Add(rows,new(time,fields[1],string.Concat(groups)));
        }
        if (rows.Count == 0) throw new FormatException("The recording has no packets.");
        return new(new(Format,profile.Id,settings,"csv",DateTimeOffset.UnixEpoch),rows);
    }

    public static BusRecording Parse(string text, BusProfile profile)
    {
        if (text.Length > Limit) throw new FormatException("Recording exceeds 32 MiB.");
        using var lines = new StringReader(text);
        var header = JsonSerializer.Deserialize<BusHeader>(lines.ReadLine()?.TrimStart('\uFEFF') ?? "", Options);
        if (header == null || header.Format != Format || header.Transport != profile.Id ||
            header.Source is not ("simulation" or "loopback") ||
            new[] {header.Settings.First,header.Settings.Second,header.Settings.Third}.Any(s=>s.Length>64 || s.Any(char.IsControl)))
            throw new FormatException($"Choose a {profile.Name} Studio recording.");
        _ = new BusCodec(profile, header.Settings);
        List<BusEntry> rows = [];
        while (lines.ReadLine() is { } line)
        {
            if (line.Length > 4096 || rows.Count == MaxEntries) throw new FormatException("Recording limits exceeded.");
            var row = JsonSerializer.Deserialize<BusEntry>(line, Options);
            Add(rows,row);
        }
        if (rows.Count == 0) throw new FormatException("The recording has no packets.");
        return new(header, rows);
    }
}

public sealed class BusPlayback(BusRecording recording)
{
    public int Position { get; private set; }
    public bool Finished => Position >= recording.Entries.Count;
    public IEnumerable<BusEntry> Due(double elapsedMs, int budget = 128)
    {
        long first = recording.Entries[0].TimeMs;
        while (!Finished && budget-- > 0 && recording.Entries[Position].TimeMs - first <= elapsedMs)
            yield return recording.Entries[Position++];
    }
}
