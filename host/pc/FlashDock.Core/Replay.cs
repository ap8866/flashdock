using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlashDock.Core;

public record Measurement(string Name, int Raw, decimal Value, string Unit)
{
    public override string ToString() => $"{Name} = {Value.ToString("G29", CultureInfo.InvariantCulture)} {Unit}".TrimEnd();
}

public record TraceRow(int? Block, string Source, string Kind, string Hex, string Message, Measurement[] Fields)
{
    [JsonIgnore] public string Position => Block?.ToString() ?? "End";
    [JsonIgnore] public string Direction => Source == "A" ? "A → B" : "B → A";
    [JsonIgnore] public string Description => Kind switch
    {
        "Gap" => "Unknown loss · partial frame cleared",
        "Tail" => "Incomplete at end",
        "Raw" => "Unmatched",
        _ => string.Join("  ·  ", Fields.Select(f => f.ToString()))
    };
    public int ByteCount => Hex.Length == 0 ? 0 : (Hex.Length + 1) / 3;
}

public sealed class Replay
{
    private readonly List<TraceRow> rows = [];
    public IReadOnlyList<TraceRow> Rows => rows;
    public string Input { get; }
    public Protocol Definition { get; }

    private Replay(Protocol definition, string input) => (Definition, Input) = (definition, input);

    public static Replay Run(Protocol definition, string input)
    {
        if (input.Length > 32768) throw new FormatException("Trace exceeds 32,768 characters.");
        var result = new Replay(definition, input);
        var a = new Receiver("A", result);
        var b = new Receiver("B", result);
        int block = 0, count = 0;
        using var lines = new StringReader(input);
        while (lines.ReadLine() is { } line)
        {
            block++;
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) continue;
            var receiver = tokens[0].ToUpperInvariant() switch
            {
                "A" => a, "B" => b, _ => null
            };
            if (receiver == null || tokens.Length == 1)
                throw new FormatException($"Line {block} needs A or B followed by hex bytes or GAP.");
            if (tokens.Length == 2 && tokens[1].Equals("GAP", StringComparison.OrdinalIgnoreCase))
            {
                receiver.Flush(block, "Gap");
                continue;
            }
            foreach (var t in tokens.AsSpan(1))
            {
                if (t.Length != 2 || !byte.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
                    throw new FormatException($"Line {block} needs two hex digits per byte.");
                if (++count > 4096) throw new FormatException("Limit replay to 4,096 bytes.");
                receiver.Push(value, block);
            }
        }
        a.Flush(null, "Tail");
        b.Flush(null, "Tail");
        return result;
    }

    private sealed class Receiver(string source, Replay replay)
    {
        private readonly FrameReader reader = new(replay.Definition);

        internal void Push(byte value, int block)
        {
            var frame = reader.Push(value, out var skipped);
            if (frame != null) Emit(block, "Frame", frame.Bytes, frame.Name, frame.Fields);
            else if (!reader.Rejected.IsEmpty) Emit(block, "Raw", reader.Rejected, "Invalid frame", []);
            else if (skipped.HasValue) Emit(block, "Raw", [skipped.Value], "Raw", []);
        }

        internal void Flush(int? block, string kind)
        {
            if (!reader.Pending.IsEmpty || kind == "Gap") Emit(block, kind, reader.Pending, kind, []);
            reader.Reset();
        }

        private void Emit(int? block, string kind, ReadOnlySpan<byte> data, string name, Measurement[] fields)
        {
            var rows = replay.rows;
            string hex = BitConverter.ToString(data.ToArray()).Replace('-', ' ');
            if (kind == "Raw" && rows.Count > 0 && rows[^1] is { Kind: "Raw", ByteCount: < 32 } last &&
                last.Block == block && last.Source == source)
            {
                rows[^1] = last with { Hex = last.Hex + " " + hex };
                return;
            }
            if (rows.Count >= 4096) throw new FormatException("Limit replay to 4,096 events.");
            rows.Add(new(block, source, kind, hex, name, fields));
        }
    }

    public string Export()
    {
        using var doc = JsonDocument.Parse(Definition.Json);
        return JsonSerializer.Serialize(new
        {
            format = "flashdock-studio-replay-1",
            definition = doc.RootElement,
            definitionJson = Definition.Json,
            definitionSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Definition.Json))),
            input = Input,
            events = rows
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    }
}
