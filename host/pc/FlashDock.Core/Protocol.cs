using System.Text;
using System.Text.Json;

namespace FlashDock.Core;

public sealed record ByteLayout(int Offset, string Token, string? Field, string? Type,
    decimal? Scale, string? Unit);

internal sealed record Field(string Name, int Offset, string Type, decimal Scale, string Unit)
{
    internal int Width => Type.EndsWith('8') ? 1 : 2;

    internal Measurement Read(ReadOnlySpan<byte> bytes)
    {
        int raw = bytes[Offset];
        if (Width == 2)
        {
            int next = bytes[Offset + 1];
            raw = Type.EndsWith("le", StringComparison.Ordinal) ? raw | next << 8 : raw << 8 | next;
        }
        if (Type[0] == 'i')
            raw = Width == 1 ? unchecked((sbyte)raw) : unchecked((short)raw);
        return new(Name, raw, raw * Scale, Unit);
    }
}

internal sealed record Message(string Name, int[] Pattern, Field[] Fields, string? ReplyHex, int DelayMs, int[]? ReplyPlan,
    int ConditionOffset, byte ConditionValue)
{
    internal const int Counter = -100, Xor = -101;
    internal string Condition => ConditionOffset < 0 ? "" : $" if byte {ConditionOffset} = {ConditionValue:X2}";

    internal bool Matches(ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < Pattern.Length; i++)
            if (Pattern[i] >= 0 && Pattern[i] != bytes[i]) return false;
        return true;
    }
}

public sealed class Protocol
{
    public const int MaxBytes = 65536;
    public string Name { get; }
    public string Json { get; }
    public IEnumerable<string> Replies => Messages.Where(m => m.ReplyHex != null)
        .Select(m => $"{m.Name}   [{string.Join(" ", m.Pattern.Select(b => b < 0 ? "??" : b.ToString("X2")))}]{m.Condition} → {m.ReplyHex}   (+{m.DelayMs} ms)");
    public int FrameSize => Messages[0].Pattern.Length;
    public int? LengthOffset { get; }
    public bool Xor8 { get; }
    public string SizeLabel => LengthOffset == null ? $"{FrameSize + (Xor8 ? 1 : 0)} B" : $"{FrameSize} B header + payload" + (Xor8 ? " + XOR" : "");
    public IEnumerable<string> MessageNames => Messages.Select(m => m.Name);
    internal IReadOnlyList<Message> Messages { get; }

    // Present the compiled pattern and field boundaries without exposing mutable decoder state.
    public IEnumerable<ByteLayout> Layout(int messageIndex)
    {
        var message = Messages[messageIndex];
        for (int i = 0; i < message.Pattern.Length; i++)
        {
            var field = message.Fields.FirstOrDefault(f => i >= f.Offset && i < f.Offset + f.Width);
            int value = message.Pattern[i];
            yield return new(i, value < 0 ? "??" : value.ToString("X2"),
                field?.Name, field?.Type, field?.Scale, field?.Unit);
        }
    }

    private Protocol(string name, string json, List<Message> messages, int? lengthOffset, bool xor8)
        => (Name, Json, Messages, LengthOffset, Xor8) = (name, json, messages, lengthOffset, xor8);

    public static Protocol Parse(string json, string transport = "uart-rx")
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new FormatException("Decoder exceeds 64 KiB.");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            MaxDepth = 12, AllowDuplicateProperties = false
        });
        var root = doc.RootElement;
        CheckKeys(root, "$", "version", "name", "transport", "messages", "lengthOffset", "checksum");
        if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out int v) || v != 1 || Text(root, "transport", 16) != transport)
            throw new FormatException($"Choose a version 1 {transport} decoder.");
        bool xor8 = root.TryGetProperty("checksum", out _);
        if (xor8 && Text(root, "checksum", 4) != "xor8") throw new FormatException("Use xor8 for checksum.");
        int? lengthOffset = null;
        if (root.TryGetProperty("lengthOffset", out var len))
        {
            if (len.ValueKind != JsonValueKind.Number || !len.TryGetInt32(out int index) || index < 0)
                throw new FormatException("lengthOffset must be a header byte index.");
            lengthOffset = index;
        }
        var messages = new List<Message>();
        foreach (var item in Entries(root, "messages", 32))
        {
            var path = $"messages[{messages.Count}]";
            CheckKeys(item, path, "name", "pattern", "fields", "replyHex", "replyDelayMs", "replyIf");
            var name = Text(item, "name", 48);
            var pattern = Text(item, "pattern", 191).Split(' ');
            var bytes = new int[pattern.Length];
            for (int i = 0; i < pattern.Length; i++)
            {
                var token = pattern[i];
                if (i > 0 && token == "??") bytes[i] = -1;
                else if (token.Length == 2 && token.All(char.IsAsciiHexDigitUpper))
                    bytes[i] = Convert.ToInt32(token, 16);
                else throw new FormatException($"{path}.pattern needs uppercase hex or ??, starting with a literal byte.");
            }
            if (lengthOffset >= bytes.Length || bytes.Length + (xor8 ? 1 : 0) + (lengthOffset.HasValue ? 1 : 0) > 64)
                throw new FormatException("Check lengthOffset and allow room for payload and checksum within 64 bytes.");
            foreach (var other in messages)
            {
                if (name == other.Name) throw new FormatException($"Duplicate message {name}.");
                if (other.Pattern.Length != bytes.Length) throw new FormatException("Use one common frame size.");
                if (bytes.Zip(other.Pattern).All(pair => pair.First < 0 || pair.Second < 0 || pair.First == pair.Second))
                    throw new FormatException($"Ambiguous patterns for {name} and {other.Name}.");
            }
            var fields = new List<Field>();
            if (item.TryGetProperty("fields", out _))
            {
                foreach (var entry in Entries(item, "fields", 16))
                {
                    var fp = $"{path}.fields[{fields.Count}]";
                    CheckKeys(entry, fp, "name", "offset", "type", "scale", "unit");
                    var type = Text(entry, "type", 5);
                    if (type is not ("i8" or "u8" or "i16be" or "i16le" or "u16be" or "u16le"))
                        throw new FormatException($"{fp}.type is unsupported.");
                    if (!entry.TryGetProperty("offset", out var o) || o.ValueKind != JsonValueKind.Number ||
                        !o.TryGetInt32(out var offset) || offset < 0 || offset >= bytes.Length)
                        throw new FormatException($"{fp}.offset is outside the frame.");
                    decimal scale = 1;
                    if (entry.TryGetProperty("scale", out var factor) &&
                        (factor.ValueKind != JsonValueKind.Number || !factor.TryGetDecimal(out scale)
                         || scale is < -1000000 or > 1000000))
                        throw new FormatException($"{fp}.scale must be between -1000000 and 1000000.");
                    var field = new Field(Text(entry, "name", 48), offset, type, scale,
                        entry.TryGetProperty("unit", out _) ? Text(entry, "unit", 16) : "");
                    if (offset + field.Width > bytes.Length || fields.Any(f => f.Name == field.Name ||
                        (offset < f.Offset + f.Width && f.Offset < offset + field.Width)))
                        throw new FormatException($"{fp} exceeds the frame, overlaps or repeats a field name.");
                    fields.Add(field);
                }
            }
            string? reply = null;
            int[]? plan = null;
            if (item.TryGetProperty("replyHex", out _))
            {
                reply = Text(item, "replyHex", 639);
                var tokens = reply.Split(' ');
                if (tokens.Length > 64) throw new FormatException($"{path}.replyHex exceeds 64 bytes.");
                plan = tokens.Select((token, position) =>
                {
                    if (token.Length == 2 && token.All(char.IsAsciiHexDigitUpper))
                        return Convert.ToInt32(token, 16);
                    if (token == "{counter}") return Message.Counter;
                    if (token == "{xor8}" && position == tokens.Length - 1) return Message.Xor;
                    // Negative slots reference zero-based request bytes. Literals are 0..255.
                    if (token.Length is 3 or 4 && token[0] == '{' && token[^1] == '}' &&
                        token[1..^1].All(char.IsAsciiDigit) && (token.Length == 3 || token[1] != '0') &&
                        int.TryParse(token[1..^1], out int index) && index < bytes.Length)
                        return ~index;
                    throw new FormatException($"{path}.replyHex needs uppercase hex or a valid request offset such as {{2}}.");
                }).ToArray();
            }
            int delay = 0;
            if (item.TryGetProperty("replyDelayMs", out var d) && (reply == null ||
                d.ValueKind != JsonValueKind.Number || !d.TryGetInt32(out delay) || delay is < 0 or > 60000))
                throw new FormatException($"{path}.replyDelayMs needs replyHex and an integer from 0 to 60000.");
            int condition = -1;
            byte equals = 0;
            if (item.TryGetProperty("replyIf", out var rule))
            {
                CheckKeys(rule, path + ".replyIf", "offset", "equals");
                if (reply == null || !rule.TryGetProperty("offset", out var at) || at.ValueKind != JsonValueKind.Number ||
                    !at.TryGetInt32(out condition) || condition < 0 || condition >= bytes.Length ||
                    !rule.TryGetProperty("equals", out var test) || test.ValueKind != JsonValueKind.Number ||
                    !test.TryGetByte(out equals))
                    throw new FormatException("replyIf needs replyHex, a header offset and a byte value.");
            }
            messages.Add(new(name, bytes, fields.ToArray(), reply, delay, plan, condition, equals));
        }
        return new(Text(root, "name", 64), json, messages, lengthOffset, xor8);
    }

    private static void CheckKeys(JsonElement item, string path, params string[] names)
    {
        if (item.ValueKind != JsonValueKind.Object) throw new FormatException($"{path} must be an object.");
        foreach (var p in item.EnumerateObject())
            if (!names.Contains(p.Name)) throw new FormatException($"Unknown property {path}.{p.Name}.");
    }

    private static string Text(JsonElement item, string key, int max)
    {
        if (!item.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { Length: > 0 } text || text.EnumerateRunes().Count() > max)
            throw new FormatException($"{key} must have 1–{max} characters.");
        return text;
    }

    private static JsonElement.ArrayEnumerator Entries(JsonElement item, string key, int max)
    {
        if (!item.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Array ||
            value.GetArrayLength() < 1 || value.GetArrayLength() > max)
            throw new FormatException($"{key} needs 1–{max} entries.");
        return value.EnumerateArray();
    }
}
