using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using FlashDock.Core;

namespace FlashDock.Studio;

// Socket opens only after explicit Start. Each datagram carries one whole frame.
internal sealed class LocalFeed : IDisposable
{
    private readonly Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly byte[] input = new byte[65535];
    internal LocalFeed(int port)
    {
        try
        {
            socket.ExclusiveAddressUse = true;
            socket.Blocking = false;
            socket.Bind(new IPEndPoint(IPAddress.Loopback,port));
        }
        catch { socket.Dispose(); throw; }
    }

    internal void Poll(Action<byte[],IPEndPoint> receive)
    {
        for (int i=0; i<32 && socket.Poll(0, SelectMode.SelectRead); i++)
        {
            EndPoint peer = new IPEndPoint(IPAddress.Any,0);
            int length = socket.ReceiveFrom(input,ref peer);
            if (peer is IPEndPoint sender && sender.Address.Equals(IPAddress.Loopback))
                receive(input[..length], sender);
        }
    }

    internal void Reply(byte[] data, IPEndPoint sender)
    {
        if (!sender.Address.Equals(IPAddress.Loopback) || sender.Equals(socket.LocalEndPoint))
            throw new InvalidOperationException("Invalid local reply destination.");
        if (socket.SendTo(data,sender) != data.Length) throw new IOException("Incomplete UDP write.");
    }
    public void Dispose() => socket.Dispose();
}

internal sealed class BusRecorder
{
    private readonly Channel<BusEntry> queue = Channel.CreateBounded<BusEntry>(512);
    private readonly Task writer;
    private readonly long origin;
    private volatile string? error;
    internal string? Error => error;

    internal BusRecorder(Stream stream, BusHeader header, long startMs)
    {
        origin = startMs;
        writer = Task.Run(async () =>
        {
            try
            {
                await using var target = stream;
                int size = 0, count = 0;
                async Task Line<T>(T value)
                {
                    var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, BusRecording.Options) + "\n");
                    size += bytes.Length;
                    if (size > BusRecording.Limit) throw new IOException("32 MiB file limit reached.");
                    await target.WriteAsync(bytes);
                }
                await Line(header);
                await foreach (var row in queue.Reader.ReadAllAsync())
                {
                    if (++count > BusRecording.MaxEntries || row.TimeMs > 86_400_000)
                        throw new IOException("Recording limit reached.");
                    await Line(row);
                }
                await target.FlushAsync();
            }
            catch (Exception ex) { error = ex.Message; queue.Writer.TryComplete(); }
        });
    }

    internal void Add(BusEntry row)
    {
        if (!queue.Writer.TryWrite(row with { TimeMs = row.TimeMs - origin }))
        {
            error ??= "Writer queue filled.";
            queue.Writer.TryComplete();
        }
    }

    internal Task Finish()
    {
        queue.Writer.TryComplete();
        return writer;
    }
}
