using FlashDock.Core;
using System.IO.Ports;
using System.Text;

namespace FlashDock.Studio.Serial;

internal sealed class ObserverLink(string address)
{
    internal ReceiveWindow Buffer { get; } = new();
    private readonly string target = BleAdvertisement.Target(address);
    private readonly StringBuilder pending = new();
    private long consumed;
    private bool requested;
    internal bool Active { get; private set; }
    internal bool Finished { get; private set; }
    internal uint Drops { get; private set; }
    internal int Invalid { get; private set; }

    internal void Listen(ISerialBackend backend, PortInfo port, CancellationToken stop)
    {
        if (port.Bus!="USB") throw new IOException("Choose the DK USB serial port.");
        backend.Listen(new(port,115200,8,Parity.None,StopBits.One,Handshake.None),Buffer,()=>{},stop);
    }

    internal void Poll(Action<BleAdvertisement> accept)
    {
        var data = Buffer.Read();
        if (data == null) return;
        long count = data.Total-consumed;
        consumed = data.Total;
        if (count>data.Bytes.Length || data.Errors>0)
            throw new IOException("Serial data lost. Check the USB link.");
        foreach (byte value in data.Bytes.AsSpan(data.Bytes.Length-(int)count))
        {
            if (value!='\n')
            {
                if (pending.Length<129) pending.Append((char)value);
                continue;
            }
            string line = pending.ToString().TrimEnd('\r');
            pending.Clear();
            if (line=="FD1 READY")
            {
                if (Active) { Finished=true; return; }
                if (!requested)
                {
                    if (!Buffer.EnqueueManual(Encoding.ASCII.GetBytes("FD1 "+target+"\n")))
                        throw new IOException("Failed to queue capture request.");
                    requested=true;
                }
            }
            else if (line.StartsWith("FD1 ACTIVE ",StringComparison.Ordinal))
            {
                var parts=line.Split(' ');
                if (parts.Length!=4 || parts[2]!=target || !uint.TryParse(parts[3],out var lost))
                    throw new IOException("Receiver busy or status invalid. Wait for its 60 s session to end.");
                Drops=lost;
                Active=true;
            }
            else if (line.StartsWith("FD1 ERROR ",StringComparison.Ordinal))
                throw new IOException("Receiver error. Check the observer firmware and radio image.");
            else if (line.StartsWith("FD1 ADV ",StringComparison.Ordinal))
            {
                try
                {
                    var adv=BleAdvertisement.Parse(line);
                    if (adv.Address==target && (requested || Active))
                    {
                        Active=true;
                        accept(adv);
                    }
                    else Invalid++;
                }
                catch (FormatException) { Invalid++; }
            }
        }
    }
}
