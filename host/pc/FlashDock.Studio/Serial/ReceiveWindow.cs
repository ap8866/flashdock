using FlashDock.Core;
using System.Text;
using System.Globalization;

namespace FlashDock.Studio.Serial;

public enum ByteFormat { Utf8, Hex, Ascii, Decimal, Binary }

public static class SerialText
{
    public static byte[] Encode(string text, int mode, int ending)
    {
        if (text.Length > 4096) throw new FormatException("Send up to 1,024 bytes.");
        if (mode == 1 && text.Any(c => c > 127)) throw new FormatException("Use UTF-8 for non-ASCII characters.");
        if (mode == 2)
        {
            var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length is 0 or > 1024 || tokens.Any(t => t.Length != 2 || !t.All(char.IsAsciiHexDigit)))
                throw new FormatException("Enter 1–1,024 hex bytes separated by spaces, e.g. AA 01 00 55.");
            return Convert.FromHexString(string.Concat(tokens));
        }
        var bytes = Encoding.UTF8.GetBytes(text + (ending switch { 1 => "\n", 2 => "\r", 3 => "\r\n", _ => "" }));
        if (bytes.Length is 0 or > 1024) throw new FormatException("Enter 1–1,024 bytes including line endings.");
        return bytes;
    }

    public static string Render(byte[] bytes, ByteFormat format)
    {
        if (format == ByteFormat.Utf8) return Encoding.UTF8.GetString(bytes).Replace('\0','␀');
        var text = new StringBuilder(bytes.Length * 4);
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (format == ByteFormat.Ascii)
            {
                if (b is 9 or 10 or 13 or >= 32 and <= 126) text.Append((char)b);
                else text.Append("\\x").Append(b.ToString("X2"));
                continue;
            }
            if (i > 0) text.Append(i % (format == ByteFormat.Binary ? 4 : 12) == 0 ? "\n" : " ");
            text.Append(format switch
            {
                ByteFormat.Hex => b.ToString("X2"),
                ByteFormat.Decimal => b.ToString(CultureInfo.InvariantCulture),
                _ => Convert.ToString(b, 2).PadLeft(8,'0')
            });
        }
        return text.ToString();
    }
}

// One worker owns the COM handle. Each connection owns its parser, TX queue and previews.
public sealed class ReceiveWindow(Func<long>? clock = null)
{
    private readonly Func<long> nowMs = clock ?? (() => Environment.TickCount64);
    private sealed record WriteJob(byte[] Data, string Direction, long Due);
    private readonly Queue<Traffic> history = new();
    private readonly Dictionary<string, Queue<SignalPoint>> signals = new();
    private int historyBytes;
    private long historyOmitted;
    private TrafficRecorder? recorder;
    private byte[]? repeat;
    private long repeatDue;
    private int interval;
    public bool Repeating { get { lock (gate) return repeat != null; } }
    public string? CaptureError { get { lock (gate) return recorder?.Error; } }

    public void StartCapture(Stream target, CaptureFormat format)
    {
        lock (gate)
        {
            if (recorder != null) throw new InvalidOperationException("Recording already active.");
            recorder = new TrafficRecorder(target, format);
        }
    }

    public async Task<string?> StopCaptureAsync()
    {
        TrafficRecorder? old;
        lock (gate) { old = recorder; recorder = null; }
        if (old == null) return null;
        await old.FinishAsync().ConfigureAwait(false);
        return old.Error;
    }

    private void Track(string direction, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        var item = new Traffic(DateTimeOffset.Now, direction, data.ToArray());
        recorder?.Add(item);
        if (data.Length > Capacity)
        {
            historyOmitted += data.Length - Capacity;
            item = item with { Data = data[^Capacity..].ToArray() };
        }
        history.Enqueue(item);
        historyBytes += item.Data.Length;
        while (historyBytes > Capacity || history.Count > 512)
        {
            var removed = history.Dequeue();
            historyBytes -= removed.Data.Length;
            historyOmitted += removed.Data.Length;
        }
        changed = true;
    }

    public void StartPeriodic(byte[] data, int milliseconds)
    {
        if (milliseconds is < 100 or > 3600000 || data.Length is < 1 or > 1024)
            throw new FormatException("Use 100–3,600,000 ms and a non-empty payload up to 1,024 bytes.");
        lock (gate)
        {
            repeat = data.ToArray();
            interval = milliseconds;
            repeatDue = nowMs() + milliseconds;
            Log($"Periodic TX started · {milliseconds} ms");
        }
    }

    public void StopPeriodic()
    {
        lock (gate)
        {
            if (repeat == null) return;
            repeat = null;
            Log("Periodic TX stopped");
        }
    }

    public const int Capacity = 8192;
    private readonly byte[] ring = new byte[Capacity];
    private readonly object gate = new();
    private readonly Queue<string> events = new();
    private readonly List<WriteJob> pending = [];
    private long total, errors, sent, omitted;
    private string? lastError;
    private bool changed = true, armed;
    private FrameReader? reader;
    private Protocol? protocol;
    private long? previousReply;
    public bool Armed { get { lock (gate) return armed; } }

    private void Log(string message)
    {
        if (events.Count == 128) { events.Dequeue(); omitted++; }
        events.Enqueue($"{DateTime.Now:HH:mm:ss.fff}   {message}");
        changed = true;
    }

    public void Configure(Protocol? definition)
    {
        lock (gate)
        {
            SetArmed(false);
            signals.Clear();
            protocol = definition;
            reader = definition == null ? null : new FrameReader(definition);
            if (definition != null) Log("Decoder loaded · " + definition.Name);
            else Log("Decoder removed");
        }
    }

    public void SetArmed(bool enabled)
    {
        lock (gate)
        {
            if (enabled && protocol?.Replies.Any() != true)
                throw new InvalidOperationException("Load a definition with replyHex first.");
            if (armed == enabled) return;
            armed = enabled;
            previousReply = null;
            reader?.Reset();
            pending.RemoveAll(j => j.Direction == "TX auto");
            Log(enabled ? "Automatic replies armed" : "Automatic replies off");
        }
    }

    internal volatile bool InstrumentActive;
    internal BenchClient Bench { get; } = new();

    internal void CancelManual(byte[] bytes)
    {
        lock (gate) pending.RemoveAll(j => ReferenceEquals(j.Data, bytes));
    }

    public bool EnqueueManual(byte[] bytes) => bytes.Length is > 0 and <= 1024 && QueueManual(bytes.ToArray());

    internal bool QueueManual(byte[] bytes)
    {
        lock (gate)
        {
            if (pending.Count >= 8 || bytes.Length is 0 or > 1024) return false;
            pending.Add(new(bytes,"TX",nowMs()));
            return true;
        }
    }

    // Only the serial worker calls this. Never replay a failed or uncertain write.
    public void Drain(Action<byte[]> write, CancellationToken stop)
    {
        for (int i = 0; i < 8; i++)
        {
            WriteJob job;
            lock (gate)
            {
                if (stop.IsCancellationRequested) return;
                long now = nowMs();
                int index = pending.FindIndex(j => j.Due <= now);
                if (index >= 0)
                {
                    job = pending[index];
                    pending.RemoveAt(index);
                }
                else if (repeat != null && repeatDue <= now)
                {
                    job = new(repeat, "TX timer", now);
                    // Skip missed periods instead of sending a catch-up burst.
                    repeatDue += ((now - repeatDue) / interval + 1) * interval;
                }
                else return;
            }
            stop.ThrowIfCancellationRequested();
            try { write(job.Data); }
            catch
            {
                RecordError("TX failed, delivery unknown");
                throw;
            }
            lock (gate)
            {
                sent += job.Data.Length;
                Track(job.Direction, job.Data);
                Log(job.Direction + "   " + BitConverter.ToString(job.Data).Replace('-', ' '));
            }
        }
    }

    public void Append(ReadOnlySpan<byte> bytes)
    {
        lock (gate)
        {
            Track("RX", bytes);
            Bench.Observe(bytes);
            if (reader != null)
            {
                foreach (var b in bytes)
                {
                    if (reader.Push(b, out _) is not { } frame)
                    {
                        if (!reader.Rejected.IsEmpty) Log("Invalid frame length or checksum. No reply.");
                        continue;
                    }
                    Log($"RX   {frame.Name}   {BitConverter.ToString(frame.Bytes).Replace('-',' ')}   " +
                        string.Join(" · ", frame.Fields.Select(f => f.ToString())));
                    long now = nowMs();
                    foreach (var field in frame.Fields)
                    {
                        var key = $"{frame.Name} / {field.Name} {field.Unit}".TrimEnd();
                        if (!signals.TryGetValue(key, out var points)) signals[key] = points = new();
                        if (points.Count >= 512) points.Dequeue();
                        points.Enqueue(new(now, field.Value));
                    }
                    if (!armed || frame.Reply == null) continue;
                    if ((previousReply.HasValue && now - previousReply.Value < 100) || pending.Count >= 8)
                    {
                        RecordError("Reply rate or queue limit. Check for echo.");
                        continue;
                    }
                    previousReply = now;
                    pending.Add(new(frame.Reply,"TX auto",now + frame.DelayMs));
                }
            }
            total += bytes.Length;
            if (bytes.Length > Capacity) bytes = bytes[^Capacity..];
            int start = (int)((total - bytes.Length) % Capacity);
            int first = Math.Min(bytes.Length, Capacity - start);
            bytes[..first].CopyTo(ring.AsSpan(start));
            bytes[first..].CopyTo(ring);
            changed = true;
        }
    }

    public void RecordError(string reason)
    {
        lock (gate)
        {
            errors++;
            recorder?.Fail(reason);
            StopPeriodic();
            signals.Clear();
            lastError = reason;
            SetArmed(false);
            reader?.Reset();
            Log("Error · " + reason);
        }
    }

    public SignalTrace[] Traces()
    {
        lock (gate) return signals.Select(s => new SignalTrace(s.Key, s.Value.ToArray())).ToArray();
    }

    public Snapshot? Read(bool force = false)
    {
        lock (gate)
        {
            if (!changed && !force) return null;
            int n = (int)Math.Min(total, Capacity);
            var data = new byte[n];
            int start = (int)((total - n) % Capacity);
            int first = Math.Min(n, Capacity - start);
            ring.AsSpan(start, first).CopyTo(data);
            ring.AsSpan(0, n - first).CopyTo(data.AsSpan(first));
            changed = false;
            return new Snapshot(total, data, errors, lastError, sent, string.Join("\n",events), omitted, history.ToArray(), historyOmitted);
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            total = errors = sent = omitted = 0;
            lastError = null;
            events.Clear();
            signals.Clear();
            history.Clear();
            historyBytes = 0;
            historyOmitted = 0;
            changed = true;
        }
    }

    public record Snapshot(long Total, byte[] Bytes, long Errors, string? LastError, long Sent, string Events, long Omitted, Traffic[] History, long OlderBytes)
    {
        public string Timeline(ByteFormat format) => string.Join("\n", History.Select(item => item.Line(format)));
        public string Format(ByteFormat format) => SerialText.Render(Bytes, format);
    }
}
