namespace FlashDock.Core;

public record Frame(string Name, byte[] Bytes, Measurement[] Fields, byte[]? Reply, int DelayMs);

// One instance per RX stream. Incomplete prefixes survive serial reads, never gaps.
public sealed class FrameReader(Protocol protocol)
{
    private readonly byte[] window = new byte[64];
    private readonly byte[] counters = new byte[protocol.Messages.Count];
    private int used, rejected;
    public ReadOnlySpan<byte> Pending => window.AsSpan(0, used);
    public ReadOnlySpan<byte> Rejected => window.AsSpan(0, rejected);
    public void Reset()
    {
        used = rejected = 0;
        Array.Clear(counters);
    }

    private Frame? Reject()
    {
        rejected = used;
        used = 0;
        return null;
    }

    public Frame? Push(byte value, out byte? skipped)
    {
        skipped = null;
        rejected = 0;
        window[used++] = value;
        if (used < protocol.FrameSize) return null;
        for (int i = 0; i < protocol.Messages.Count; i++)
        {
            var message = protocol.Messages[i];
            if (!message.Matches(window)) continue;
            int size = protocol.FrameSize + (protocol.LengthOffset is int at ? window[at] : 0) +
                (protocol.Xor8 ? 1 : 0);
            if (size > window.Length) return Reject();
            if (used < size) return null;
            var bytes = window.AsSpan(0, size);
            if (protocol.Xor8 && Xor8(bytes) != 0) return Reject();
            used = 0;
            byte[]? reply = null;
            if (message.ReplyPlan is { } plan &&
                (message.ConditionOffset < 0 || window[message.ConditionOffset] == message.ConditionValue))
            {
                reply = new byte[plan.Length];
                for (int j = 0; j < plan.Length; j++)
                    reply[j] = plan[j] switch
                    {
                        Message.Counter => counters[i],
                        Message.Xor => Xor8(reply.AsSpan(0, j)),
                        < 0 => window[~plan[j]],
                        _ => (byte)plan[j]
                    };
                counters[i] = unchecked((byte)(counters[i] + 1));
            }
            return new(message.Name, bytes.ToArray(), message.Fields.Select(f => f.Read(window)).ToArray(), reply, message.DelayMs);
        }
        skipped = window[0];
        window.AsSpan(1, --used).CopyTo(window);
        return null;
    }

    public static byte Xor8(ReadOnlySpan<byte> bytes)
    {
        byte sum = 0;
        foreach (byte value in bytes) sum ^= value;
        return sum;
    }
}
