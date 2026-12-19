using System.Globalization;
using System.Text.Json;

namespace FlashDock.Core;

public sealed record BusProfile(string Id, string Name, string Icon, string Description,
    string FirstLabel, string First, string SecondLabel, string Second, string ThirdLabel, string Third,
    string Request, string Pattern, string Reply, string Meaning)
{
    public static readonly BusProfile[] All =
    [
        new("i2c","I²C","I²C","Read registers, inspect bus signals and simulate a register device.",
            "7-bit address · hex","48","Clock · kHz","100","Read count","2",
            "00","00","09 E6","Register pointer"),
        new("spi","SPI","SPI","Inspect MOSI requests and MISO responses under one chip select.",
            "Chip select","0","Mode · 0–3","0","Clock · kHz","1000",
            "9F 00 00","9F ?? ??","EF 40 18","Read identification"),
        new("can","CAN","CAN","Inspect classic CAN data frames and match request and response IDs.",
            "Request ID · hex","7E0","Reply ID · hex","7E8","Rate · kbit/s","500",
            "02 01 0D","02 01 0D","03 41 0D {counter}","Vehicle speed"),
        new("can-fd","CAN FD","FD","Inspect extended payloads and validate CAN FD data lengths.",
            "Request ID · hex","18DA10F1","Reply ID · hex","18DAF110","Data rate · kbit/s","2000",
            "22 F1 90","22 F1 90","62 F1 90 46 4C 41 53 48 44 4F 43 4B","Read identifier"),
        new("ethernet","Ethernet","ETH","Inspect Ethernet II frames with MAC addresses and EtherType.",
            "EtherType · hex","88B5","Source MAC","02:00:00:00:00:01","Destination MAC","02:00:00:00:00:02",
            "AA 01 07 55","AA 01 ?? 55","AA 81 {2} 55","Lab request"),
        new("lin","LIN","LIN","Inspect protected IDs and validate classic or enhanced checksums.",
            "Identifier · hex","12","Baud","19200","Checksum · classic / enhanced","enhanced",
            "10 00","10 ??","50 {counter}","Node status"),
        new("modbus-rtu","Modbus RTU","RTU","Inspect unit addresses, function codes and Modbus CRCs.",
            "Unit · decimal","1","Baud","19200","Parity · N / E / O","E",
            "03 00 00 00 01","03 00 00 00 01","03 02 09 E6","Holding register 0"),
        new("modbus-tcp","Modbus TCP","TCP","Inspect MBAP headers, transaction IDs and Modbus function codes.",
            "Unit · decimal","1","Initial transaction ID","1","Service port · label","502",
            "03 00 00 00 01","03 00 00 00 01","03 02 09 E6","Holding register 0"),
        new("ble","BLE","BLE","Model GATT characteristic writes and notifications at the value level.",
            "Service UUID · hex","FFF0","Characteristic UUID · hex","FFF1","ATT MTU","23",
            "01 00","01 ??","81 {1} {counter}","Control value"),
        new("nfc","NFC","NFC","Inspect NFC Type 2 tag commands and simulated page responses.",
            "First page · hex","04","Last page · hex","27","Tag label","Bench tag",
            "30 04","30 04","46 6C 61 73 68 44 6F 63 6B 20 4E 46 43 00 00 00","Read four pages")
    ];

    public string Example => JsonSerializer.Serialize(new
    {
        version = 1, name = Name + " example", transport = Id,
        messages = new[] { new { name = Meaning, pattern = Pattern,
            fields = new[] { new { name = "First byte", offset = 0, type = "u8" } },
            replyHex = Reply, replyDelayMs = 100 } }
    }, new JsonSerializerOptions { WriteIndented = true });
}

public sealed record BusSettings(string First, string Second, string Third);
public sealed record Analysis(string Route, byte[] Payload, ushort Transaction = 0);

public sealed class BusCodec
{
    private readonly BusProfile profile;
    private readonly int first, second, third;
    private readonly byte[] source = [], destination = [];
    private readonly string label;
    public string Summary { get; }
    public BusSettings Settings { get; }

    public BusCodec(BusProfile profile, BusSettings settings)
    {
        this.profile = profile;
        Settings = settings;
        string a = settings.First.Trim(), b = settings.Second.Trim(), c = settings.Third.Trim();
        int Number(string name, string text, int min, int max, bool hex = false)
        {
            if (hex && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
            if (!int.TryParse(text, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                || n < min || n > max) throw new FormatException($"Check {name}. Allowed range " +
                    (hex ? $"{min:X}–{max:X} hex." : $"{min}–{max}."));
            return n;
        }
        int A(int min, int max, bool hex = false) => Number(profile.FirstLabel,a,min,max,hex);
        int B(int min, int max, bool hex = false) => Number(profile.SecondLabel,b,min,max,hex);
        int C(int min, int max, bool hex = false) => Number(profile.ThirdLabel,c,min,max,hex);
        label = c;
        switch (profile.Id)
        {
            case "i2c":
                first = A(8,119,true); second = B(1,1000); third = C(1,64);
                Summary = $"0x{first:X2} · {second} kHz · read {third} B"; break;
            case "spi":
                first = A(0,15); second = B(0,3); third = C(1,50000);
                Summary = $"CS{first} · CPOL {second >> 1} CPHA {second & 1} · {third} kHz"; break;
            case "can": case "can-fd":
                first = A(0,0x1FFFFFFF,true); second = B(0,0x1FFFFFFF,true);
                third = C(1,profile.Id == "can" ? 1000 : 8000);
                Summary = $"0x{first:X} → 0x{second:X} · {third} kbit/s"; break;
            case "ethernet":
                first = A(0x600,0xFFFF,true);
                source = Mac(b); destination = Mac(c);
                Summary = $"{b} → {c} · 0x{first:X4}"; break;
            case "lin":
                first = A(0,61,true); second = B(1000,20000);
                label = c.ToLowerInvariant();
                if (label is not ("enhanced" or "classic") || first >= 60 && label != "classic")
                    throw new FormatException("Use enhanced or classic. IDs 3C and 3D require classic.");
                Summary = $"ID {first:X2} · {second} baud · {label}"; break;
            case "modbus-rtu":
                first = A(1,247); second = B(300,1000000);
                label = c.ToUpperInvariant();
                if (label is not ("N" or "E" or "O")) throw new FormatException("Use parity N, E or O.");
                Summary = $"Unit {first} · {second} baud · parity {label}"; break;
            case "modbus-tcp":
                first = A(0,255); second = B(0,65535); third = C(1,65535);
                Summary = $"Unit {first} · start {second} · port label {third}"; break;
            case "ble":
                first = A(1,65535,true); second = B(1,65535,true); third = C(23,517);
                Summary = $"GATT {first:X4}/{second:X4} · MTU {third}"; break;
            case "nfc":
                first = A(0,252,true); second = B(first+3,255,true);
                if (c.Length is 0 or > 32 || c.Any(char.IsControl)) throw new FormatException("Choose a short tag label.");
                Summary = $"{c} · pages {first:X2}–{second:X2}"; break;
            default: throw new FormatException("Unknown bus.");
        }
    }

    private static byte[] Mac(string value)
    {
        var parts = value.Split(':');
        if (parts.Length != 6 || parts.Any(p => p.Length != 2 || !p.All(char.IsAsciiHexDigit)))
            throw new FormatException("MAC addresses need six hex bytes separated by colons.");
        return Convert.FromHexString(string.Concat(parts));
    }

    public static byte[] ParseHex(string text)
    {
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is 0 or > 1500 || tokens.Any(t => t.Length != 2 || !t.All(char.IsAsciiHexDigit)))
            throw new FormatException("Use 1–1500 spaced hex bytes, e.g. 01 FF.");
        return Convert.FromHexString(string.Concat(tokens));
    }

    public static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = (ushort)((crc >> 1) ^ ((crc & 1) != 0 ? 0xA001 : 0));
        }
        return crc;
    }

    private byte Pid => (byte)(first | (((first ^ (first >> 1) ^ (first >> 2) ^ (first >> 4)) & 1) << 6)
        | ((1 ^ (first >> 1) ^ (first >> 3) ^ (first >> 4) ^ (first >> 5)) & 1) << 7);

    private byte LinSum(ReadOnlySpan<byte> data)
    {
        int sum = label == "enhanced" ? Pid : 0;
        foreach (var b in data) { sum += b; if (sum > 255) sum -= 255; }
        return (byte)~sum;
    }

    public ushort InitialTransaction => (ushort)second;

    // Model transaction bytes, not electrical or radio symbols.
    public byte[] Encode(byte[] payload, bool tx, ushort transaction = 0)
    {
        int n = payload.Length;
        int id = tx ? second : first;
        if (n == 0) throw new FormatException("Empty payload.");
        switch (profile.Id)
        {
            case "i2c":
                if (n > 64 || tx && n != third) throw new FormatException($"I²C expects a {third}-byte read response.");
                return [(byte)((first << 1) | (tx ? 1 : 0)), ..payload];
            case "spi":
                if (n > 64) throw new FormatException("SPI is limited to 64 bytes.");
                return payload;
            case "can": case "can-fd":
                if (n > 8 && (profile.Id == "can" || n is not (12 or 16 or 20 or 24 or 32 or 48 or 64)))
                    throw new FormatException("CAN allows 1–8 bytes. FD also accepts 12, 16, 20, 24, 32, 48 or 64.");
                return [(byte)(id >> 24),(byte)(id >> 16),(byte)(id >> 8),(byte)id,..payload];
            case "ethernet":
                if (n > 1500) throw new FormatException("Ethernet payload exceeds 1500 bytes.");
                return [..(tx ? source : destination),..(tx ? destination : source),(byte)(first >> 8),(byte)first,..payload];
            case "lin":
                if (n > 8) throw new FormatException("LIN allows 1–8 bytes.");
                return [Pid,..payload,LinSum(payload)];
            case "modbus-rtu":
                if (n > 253) throw new FormatException("Modbus PDU exceeds 253 bytes.");
                byte[] frame = [(byte)first,..payload];
                ushort crc = Crc(frame);
                return [..frame,(byte)crc,(byte)(crc >> 8)];
            case "modbus-tcp":
                if (n > 253) throw new FormatException("Modbus PDU exceeds 253 bytes.");
                return [(byte)(transaction >> 8),(byte)transaction,0,0,0,(byte)(n+1),(byte)first,..payload];
            case "ble":
                if (n > third - 3) throw new FormatException("Value exceeds the ATT MTU minus 3.");
                return payload;
            case "nfc":
                if (n > 64 || !tx && payload[0] == 0x30 && (n != 2 || payload[1] < first || payload[1]+3 > second))
                    throw new FormatException("Check NFC command size and the four-page range for READ.");
                return payload;
            default: throw new FormatException("Unknown bus.");
        }
    }

    public Analysis Decode(byte[] packet, bool tx)
    {
        var (header, trailer) = profile.Id switch
        {
            "i2c" => (1,0), "can" or "can-fd" => (4,0), "ethernet" => (14,0),
            "lin" => (1,1), "modbus-rtu" => (1,2), "modbus-tcp" => (7,0), _ => (0,0)
        };
        if (packet.Length <= header + trailer) throw new FormatException("Short frame.");
        byte[] data = packet[header..(packet.Length-trailer)];
        ushort transaction = profile.Id == "modbus-tcp" ? (ushort)(packet[0]*256+packet[1]) : (ushort)0;
        if (!packet.AsSpan().SequenceEqual(Encode(data,tx,transaction)))
            throw new FormatException("Unexpected address, length, header or checksum.");
        var route = profile.Id switch
        {
            "i2c" => $"0x{first:X2} {(tx ? "Read" : "Write")}",
            "spi" => $"CS{first} {(tx ? "MISO" : "MOSI")} · mode {second}",
            "can" or "can-fd" => $"0x{(tx ? second : first):X} · {data.Length} B",
            "ethernet" => $"Type 0x{first:X4}",
            "lin" => $"PID {Pid:X2} · checksum OK",
            "modbus-rtu" => $"Unit {first} · FC {data[0]:X2} · CRC OK",
            "modbus-tcp" => $"#{transaction} · Unit {first} · FC {data[0]:X2}",
            "ble" => $"{second:X4} · {(tx ? "Notify" : "Write")}",
            _ => tx ? "Tag response" : data[0] == 0x30 ? $"Read page {data[1]:X2}" : $"Command {data[0]:X2}"
        };
        return new(route,data,transaction);
    }
}
