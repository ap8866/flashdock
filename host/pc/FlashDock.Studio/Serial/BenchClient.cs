using FlashDock.Core;

namespace FlashDock.Studio.Serial;

// A transaction always belongs to a single connection. Never issue discovery writes on open.
internal sealed class BenchClient
{
    private static readonly Protocol Definition = Protocol.Parse(DecoderExamples.Read("bench.json"));
    private readonly object gate = new();
    private readonly FrameReader reader = new(Definition);
    private TaskCompletionSource<byte[]>? pending;
    private byte sequence, opcode;

    internal static byte[] Packet(byte command, byte id, byte[] payload)
    {
        if (payload.Length > 32) throw new ArgumentOutOfRangeException(nameof(payload));
        byte[] bytes = [0xA5, command, id, (byte)payload.Length, ..payload, 0];
        bytes[^1] = FrameReader.Xor8(bytes);
        return bytes;
    }

    internal async Task<byte[]> Request(ReceiveWindow buffer, byte command, byte[] payload, CancellationToken stop)
    {
        byte[] packet;
        TaskCompletionSource<byte[]> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (pending != null) throw new InvalidOperationException("Another device command is pending.");
            packet = Packet(command, ++sequence, payload);
            opcode = (byte)(command | 0x80);
            reader.Reset();
            pending = response;
        }
        try
        {
            stop.ThrowIfCancellationRequested();
            if (!buffer.QueueManual(packet)) throw new InvalidOperationException("TX queue full.");
            return await response.Task.WaitAsync(TimeSpan.FromSeconds(2), stop);
        }
        finally
        {
            lock (gate) pending = null;
            buffer.CancelManual(packet);
        }
    }

    internal void Observe(ReadOnlySpan<byte> bytes)
    {
        lock (gate)
        {
            if (pending == null) return;
            foreach (byte value in bytes)
                if (reader.Push(value, out _) is { Bytes: var frame } && frame[1] == opcode && frame[2] == sequence)
                    pending.TrySetResult(frame[4..^1]);
        }
    }
}
