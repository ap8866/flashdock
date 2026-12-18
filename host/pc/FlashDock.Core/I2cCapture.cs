using System.Globalization;
using System.Text;

namespace FlashDock.Core;

public readonly record struct I2cSample(decimal TimeUs, bool Scl, bool Sda);
public readonly record struct I2cByte(byte Value, bool Ack);

public sealed record I2cTransfer(int First, int Last, decimal TimeUs, decimal DurationUs,
    bool Restart, string End, I2cByte[] Bytes, int PartialBits)
{
    public int Address => Bytes.Length == 0 ? -1 : Bytes[0].Value >> 1;
    public string AddressHex => Address < 0 ? "—" : $"0x{Address:X2}";
    public bool Read => Bytes.Length > 0 && (Bytes[0].Value & 1) != 0;
    public string Direction => Address < 0 ? "—" : Read ? "Read" : "Write";
    public string Start => Restart ? "Sr" : "S";
    public string Time => TimeUs.ToString("0.###", CultureInfo.InvariantCulture);
    public string Hex => string.Join(" ", Bytes.Skip(1).Select(b => b.Value.ToString("X2")));
    public string Wire => string.Join("   ", Bytes.Select(b => $"{b.Value:X2} {(b.Ack ? "ACK" : "NACK")}"));
    public string Result
    {
        get
        {
            if (End == "Truncated" || PartialBits != 0 || Address < 0) return "Incomplete";
            if (Address is >= 0x78 and <= 0x7B) return "10-bit prefix";
            if (!Bytes[0].Ack) return "Address NACK";
            int nack = Array.FindIndex(Bytes, 1, b => !b.Ack);
            if (nack >= 0)
                return Read && nack == Bytes.Length - 1 ? "Read complete" : "Data NACK";
            return Read && Bytes.Length > 1 ? "No final NACK" : "ACK";
        }
    }

    public bool Success => Result is "ACK" or "Read complete";
}

public sealed class I2cCapture
{
    public const int MaxSamples = 100000;
    public const int MaxFileBytes = 4 * 1024 * 1024;
    private const string Header = "time_us,scl,sda";
    public IReadOnlyList<I2cSample> Samples { get; }
    public IReadOnlyList<I2cTransfer> Transfers { get; }

    private I2cCapture(I2cSample[] samples, List<I2cTransfer> transfers)
        => (Samples, Transfers) = (samples, transfers);

    public static I2cCapture Parse(string csv)
    {
        if (csv.Length > MaxFileBytes) throw new FormatException("CSV exceeds 4 MiB.");
        using var reader = new StringReader(csv);
        if (!string.Equals(reader.ReadLine()?.TrimStart('\uFEFF').Trim(), Header, StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Expected time_us,scl,sda as the first line.");
        List<I2cSample> samples = [];
        while (reader.ReadLine() is { } line)
        {
            if (samples.Count == MaxSamples) throw new FormatException("Limit CSV to 100,000 samples.");
            var fields = line.Split(',', 4, StringSplitOptions.TrimEntries);
            if (fields.Length != 3 || !decimal.TryParse(fields[0], NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal time) || time > 1_000_000_000_000m ||
                fields[1] is not ("0" or "1") || fields[2] is not ("0" or "1"))
                throw new FormatException($"Invalid time or logic level on row {samples.Count + 2}.");
            samples.Add(new(time, fields[1] == "1", fields[2] == "1"));
        }
        return Decode(samples);
    }

    public static string LogCsv(IEnumerable<I2cTransfer> rows)
    {
        var csv = new StringBuilder("time_us,start,address_7bit,direction,data_hex,wire_bytes,end,result\r\n");
        foreach (var row in rows)
            csv.Append($"{row.Time},{row.Start},{row.AddressHex},{row.Direction},{row.Hex},{row.Wire},{row.End},{row.Result}\r\n");
        return csv.ToString();
    }

    public string ToCsv()
    {
        var csv = new StringBuilder(Header + "\r\n");
        foreach (var s in Samples)
            csv.Append(s.TimeUs.ToString(CultureInfo.InvariantCulture)).Append(s.Scl ? ",1" : ",0")
               .Append(s.Sda ? ",1\r\n" : ",0\r\n");
        return csv.ToString();
    }

    public static I2cCapture Decode(IReadOnlyList<I2cSample> samples)
    {
        if (samples.Count is < 2 or > MaxSamples) throw new FormatException("Provide 2–100,000 samples.");
        List<I2cTransfer> rows = [];
        List<I2cByte> bytes = [];
        int first = -1, bits = 0, value = 0;
        bool restart = false, clocked = false;
        void Finish(int last, string end)
        {
            if (rows.Count >= 4096) throw new FormatException("Limit capture to 4,096 transfers.");
            rows.Add(new(first, last, samples[first].TimeUs, samples[last].TimeUs - samples[first].TimeUs,
                restart, end, bytes.ToArray(), bits));
            first = -1;
            bits = value = 0;
            bytes.Clear();
        }
        for (int i = 1; i < samples.Count; i++)
        {
            var a = samples[i - 1];
            var b = samples[i];
            if (b.TimeUs <= a.TimeUs) throw new FormatException($"Time must increase at sample {i + 1}.");
            if (a.Scl != b.Scl && a.Sda != b.Sda)
                throw new FormatException($"Ambiguous simultaneous edges at sample {i + 1}. Use a finer capture.");
            if (a.Scl && b.Scl && a.Sda != b.Sda)
            {
                bool active = first >= 0;
                if (active) Finish(i, b.Sda ? "Stop" : "Restart");
                if (!b.Sda)
                {
                    clocked = false;
                    first = i;
                    restart = active;
                }
            }
            // Commit a stable high phase on its falling edge. START/STOP setup isn't a bit.
            else if (first >= 0 && !a.Scl && b.Scl) clocked = true;
            else if (clocked && first >= 0 && a.Scl && !b.Scl)
            {
                clocked = false;
                if (bits < 8)
                {
                    value = (value << 1) | (a.Sda ? 1 : 0);
                    bits++;
                }
                else
                {
                    bytes.Add(new((byte)value, !a.Sda));
                    bits = value = 0;
                }
            }
        }
        if (first >= 0) Finish(samples.Count - 1, "Truncated");
        if (rows.Count == 0) throw new FormatException("No START found. Include idle samples before the transaction.");
        return new(samples.ToArray(), rows);
    }
}
