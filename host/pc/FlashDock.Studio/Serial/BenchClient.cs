using System.Buffers.Binary;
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

    internal static string DescribeStatus(ReadOnlySpan<byte> data, bool stm)
    {
        if (data.Length != 20 || data[0] != (stm ? 1 : 2) || data[1] != 1 ||
            (data[5] & 0x7F) != (stm ? 0x7F : 0x4F) || data[6] != 32 ||
            (stm ? data[7] is not (0 or 1 or 2 or 0xFF) : data[7] != 0xFE))
            throw new InvalidDataException("Unexpected status. Check the board and firmware version.");

        uint uptime = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        uint malformed = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        uint resets = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
        string monitor = data[7] switch
        {
            0 => "LPUART1 off", 1 => "LPUART1 RX 9600", 2 => "LPUART1 RX 115200",
            0xFF => "LPUART1 configuration fault", _ => "No LPUART1"
        };
        if ((data[5] & 0x80) != 0) monitor += " · GPIO available";
        return $"{(stm ? "STM32H563" : "nRF5340")} v{data[2]}.{data[3]}.{data[4]} · {uptime/1000} s up\n" +
            $"Echo, challenge, counter · {data[6]} B max\n{monitor}\nMalformed {malformed} · RX resets {resets}";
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
