using System.Text;
using System.Threading.Channels;
using System.Globalization;

namespace FlashDock.Studio.Serial;

public enum CaptureFormat { Csv, RxBinary, TxBinary }

public record Traffic(DateTimeOffset Time, string Direction, byte[] Data)
{
    public string Line(ByteFormat format)
    {
        string payload = SerialText.Render(Data, format);
        if (format is ByteFormat.Utf8 or ByteFormat.Ascii)
            payload = payload.Replace("\r", "\\r").Replace("\n", "\\n");
        else payload = payload.Replace("\n"," ");
        return $"{Time.LocalDateTime:HH:mm:ss.fff}   {Direction,-9} {payload}";
    }
}

// The serial worker never waits on disk. A full queue ends capture visibly.
public sealed class TrafficRecorder
{
    public const int MaxFileBytes = 256 * 1024;
    private const string Header = "utc,direction,length,hex";

    // Recording replay feeds only the offline parser. Binary files carry no direction metadata.
    public static string ReadTrace(string name, ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxFileBytes) throw new FormatException("Select a capture up to 256 KiB.");
        if (data.IsEmpty) throw new FormatException("Empty recording.");
        if (name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            if (data.Length > 4096) throw new FormatException("Limit replay to 4,096 bytes.");
            return "A " + BitConverter.ToString(data.ToArray()).Replace('-', ' ');
        }
        using var reader = new StringReader(Encoding.UTF8.GetString(data));
        string? header = reader.ReadLine();
        if (header == InstrumentLog.CsvHeader) return InstrumentLog.UartReplay(reader);
        if (header != Header) throw new FormatException("Select a Studio CSV or binary (.bin) recording.");
        var trace = new StringBuilder();
        int count = 0, row = 1;
        while (reader.ReadLine() is { } line)
        {
            row++;
            var parts = line.Split(',', 4);
            if (parts.Length != 4 ||
                !DateTime.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _) ||
                !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int length) ||
                length < 1 || length > 4096 || parts[3].Length != length * 3 - 1 ||
                parts[3].Split(' ').Any(t => t.Length != 2 || !t.All(char.IsAsciiHexDigit)))
                throw new FormatException($"Invalid recording row {row}.");
            count += length;
            if (count > 4096) throw new FormatException("Limit replay to 4,096 bytes.");
            trace.Append(parts[1] switch
            {
                "RX" => "A ",
                "TX" or "TX auto" or "TX timer" => "B ",
                _ => throw new FormatException($"Unknown direction on row {row}.")
            }).Append(parts[3]).Append('\n');
        }
        if (count == 0) throw new FormatException("Empty recording.");
        return trace.ToString();
    }

    private readonly Channel<Traffic> queue = Channel.CreateBounded<Traffic>(512);
    private readonly Task writer;
    private volatile string? error;
    public string? Error => error;

    public TrafficRecorder(Stream stream, CaptureFormat format)
    {
        writer = Task.Run(async () =>
        {
            try
            {
                await using var target = stream;
                if (format == CaptureFormat.Csv)
                    await target.WriteAsync(Encoding.UTF8.GetBytes(Header + "\r\n"));
                await foreach (var item in queue.Reader.ReadAllAsync())
                {
                    if (format == CaptureFormat.Csv)
                    {
                        string time = item.Time.UtcDateTime.ToString("O",CultureInfo.InvariantCulture);
                        var hex = BitConverter.ToString(item.Data).Replace('-', ' ');
                        await target.WriteAsync(Encoding.UTF8.GetBytes($"{time},{item.Direction},{item.Data.Length},{hex}\r\n"));
                    }
                    else if ((item.Direction == "RX") == (format == CaptureFormat.RxBinary))
                        await target.WriteAsync(item.Data);
                }
                await target.FlushAsync();
            }
            catch (Exception ex)
            {
                error = "Recording incomplete. " + ex.Message;
                queue.Writer.TryComplete();
            }
        });
    }

    public void Add(Traffic item)
    {
        if (error == null && !queue.Writer.TryWrite(item)) Fail("Writer queue filled.");
    }

    public void Fail(string reason)
    {
        error ??= "Recording incomplete. " + reason;
        queue.Writer.TryComplete();
    }

    public Task FinishAsync()
    {
        queue.Writer.TryComplete();
        return writer;
    }
}

public record SignalPoint(long TimeMs, decimal Value);
public record SignalTrace(string Label, SignalPoint[] Samples);
