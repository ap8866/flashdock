using FlashDock.Studio.Serial;

internal sealed class SimulatedSerial : ISerialBackend
{
    internal static readonly PortInfo Probe = new("COM41", "Example probe", @"USB\VID_1234&PID_5678&MI_02\sample");
    internal volatile PortInfo[] Ports = [Probe];
    internal volatile bool Busy;
    internal volatile SerialConfig? OpenConfig;
    internal int Calls;
    internal readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> Writes = new();
    internal volatile ReceiveWindow? Buffer;
    public PortInfo[] Discover() => Ports;

    public void Listen(SerialConfig config, ReceiveWindow buffer, Action opened, CancellationToken stop)
    {
        Interlocked.Increment(ref Calls);
        if (Busy) throw new UnauthorizedAccessException();
        OpenConfig = config;
        Buffer = buffer;
        try
        {
            buffer.Append("Heartbeat: 123\r\n"u8);
            opened();
            while (!stop.WaitHandle.WaitOne(10)) buffer.Drain(Writes.Enqueue, stop);
        }
        finally { OpenConfig = null; }
    }
}
