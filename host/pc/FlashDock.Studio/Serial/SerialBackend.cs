using System.IO.Ports;
using System.Management;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FlashDock.Studio.Serial;

public sealed record PortInfo(string Name, string Label, string InstanceId = "")
{
    public string Bus => InstanceId.Split('\\')[0].ToUpperInvariant() switch
    {
        "USB" or "FTDIBUS" => "USB",
        "BTHENUM" or "BTHMODEM" => "Bluetooth",
        _ => "Serial"
    };

    public string Hardware
    {
        get
        {
            var id = Regex.Match(InstanceId, @"VID_([0-9A-F]{4})[&+]PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
            return id.Success ? $"VID {id.Groups[1].Value}   PID {id.Groups[2].Value}" : "";
        }
    }

    public override string ToString() => $"{Name}   ·   {Label}";
}

public sealed record SerialConfig(PortInfo Port, int Baud, int Bits, Parity Parity, StopBits Stop, Handshake Flow)
{
    public string Summary => $"{Port.Name}   ·   {Baud} baud   ·   {Bits}{Parity.ToString()[0]}{(int)Stop}   ·   " +
        (Flow == Handshake.None ? "No flow control" : "RTS/CTS");
}

public interface ISerialBackend
{
    PortInfo[] Discover();
    // Runs on one worker. Returning or throwing guarantees that the port has been released.
    void Listen(SerialConfig config, ReceiveWindow buffer, Action opened, CancellationToken stop);
}

public sealed class SerialBackend : ISerialBackend
{
    public PortInfo[] Discover()
    {
        var names = SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase);
        var ports = names.ToDictionary(x => x, x => new PortInfo(x, "Serial port"), StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows() && ports.Count > 0)
        {
            try { AddDetails(ports); }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or
                System.Runtime.InteropServices.COMException or System.Security.SecurityException or IOException)
            {
                // Enumeration still works on machines where Windows metadata is restricted.
            }
        }
        return ports.Values.OrderBy(p => p.Bus == "USB" ? 0 : 1)
            .ThenBy(p => p.Name.Length).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [SupportedOSPlatform("windows")]
    private static void AddDetails(Dictionary<string, PortInfo> ports)
    {
        using var search = new ManagementObjectSearcher(
            "SELECT Name,DeviceID FROM Win32_PnPEntity WHERE PNPClass='Ports' AND Present=True");
        using var results = search.Get();
        foreach (ManagementObject item in results)
        {
            using (item)
            {
                if (item["DeviceID"] is not string id || item["Name"] is not string label) continue;
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Enum\" + id + @"\Device Parameters");
                if (key?.GetValue("PortName") is not string name || !ports.ContainsKey(name)) continue;
                var suffix = $" ({name})";
                if (label.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) label = label[..^suffix.Length];
                ports[name] = new PortInfo(name, label, id);
            }
        }
    }

    public void Listen(SerialConfig config, ReceiveWindow buffer, Action opened, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (!Discover().Contains(config.Port))
            throw new IOException("Port details changed. Refresh and select the device again.");
        using var port = new SerialPort(config.Port.Name, config.Baud, config.Parity, config.Bits, config.Stop)
        {
            Handshake = config.Flow,
            ReadTimeout = 30,
            WriteTimeout = 1000,
            ReadBufferSize = 16384,
            DtrEnable = false
        };
        port.ErrorReceived += (_, error) => buffer.RecordError(error.EventType.ToString());
        stop.ThrowIfCancellationRequested();
        port.Open();
        stop.ThrowIfCancellationRequested();
        opened();
        var chunk = new byte[2048];
        while (!stop.IsCancellationRequested)
        {
            int timeout = buffer.InstrumentActive ? 3 : 30;
            if (port.ReadTimeout != timeout) port.ReadTimeout = timeout;
            buffer.Drain(bytes => port.Write(bytes, 0, bytes.Length), stop);
            try
            {
                var count = port.Read(chunk, 0, chunk.Length);
                if (count == 0) throw new IOException("The serial driver closed the stream.");
                buffer.Append(chunk.AsSpan(0, count));
            }
            catch (TimeoutException) { /* Idle is normal. Check cancellation between reads. */ }
        }
    }
}
