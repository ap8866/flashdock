using System.Globalization;
using System.Text;

namespace FlashDock.Core;

public sealed record BleAdvertisement(uint TimeMs, string Address, string AddressType, int Rssi,
    string Event, string Hex, string Wire)
{
    public string Summary => $"{TimeMs,10} ms   {Address}  {AddressType,-6}  {Strength,9}  {Event,-15}  {Hex}";
    public string Strength => Rssi == 127 ? "unknown" : $"{Rssi} dBm";
    public string Fields
    {
        get
        {
            var bytes = Convert.FromHexString(Hex);
            var fields = new List<string>();
            for (int i=0; i<bytes.Length;)
            {
                int length = bytes[i++];
                if (length==0) break;
                if (length>bytes.Length-i) { fields.Add("Truncated advertising field"); break; }
                byte type = bytes[i];
                var value = bytes.AsSpan(i+1,length-1);
                string name = type switch
                {
                    1 => "Flags", 2 or 3 => "16-bit services", 6 or 7 => "128-bit services",
                    8 or 9 => "Name", 10 => "TX power", 22 => "Service data", 255 => "Manufacturer data",
                    _ => "Data"
                };
                string text = type is 8 or 9 ? new string(Encoding.UTF8.GetString(value)
                    .Select(c=>char.IsControl(c) ? ' ' : c).ToArray()) : Convert.ToHexString(value);
                fields.Add($"0x{type:X2}  {name}   {text}");
                i += length;
            }
            return fields.Count == 0 ? "No advertising fields" : string.Join("     •     ",fields);
        }
    }

    public static string Target(string address)
    {
        address = address.Trim().ToUpperInvariant();
        if (address.Length != 17 || address.Where((c,i)=>i%3==2 ? c!=':' : !char.IsAsciiHexDigit(c)).Any())
            throw new FormatException("Enter the test advertiser address as AA:BB:CC:DD:EE:FF.");
        return address;
    }

    public static BleAdvertisement Parse(string line)
    {
        string[] p = line.Split(' ');
        if (p.Length!=8 || p[0]!="FD1" || p[1]!="ADV" ||
            !uint.TryParse(p[2],NumberStyles.None,CultureInfo.InvariantCulture,out uint time) ||
            p[4] is not ("0" or "1") ||
            !int.TryParse(p[5],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int rssi) ||
            (rssi!=127 && (rssi < -127 || rssi > 20)) || p[6] is not ("0" or "1" or "2" or "3") ||
            (p[7]!="-" && (p[7].Length is 0 or >62 || p[7].Length%2!=0 || !p[7].All(char.IsAsciiHexDigit))))
            throw new FormatException("Invalid legacy advertising report.");
        string evt = p[6] switch { "0"=>"ADV_IND", "1"=>"ADV_DIRECT_IND", "2"=>"ADV_SCAN_IND", _=>"ADV_NONCONN_IND" };
        return new(time,Target(p[3]),p[4]=="0" ? "public" : "random",rssi,evt,p[7]=="-" ? "" : p[7],line);
    }

    public const int Limit = 4096;
    public static BleAdvertisement[] Recording(string input)
    {
        if (input.Length > 524288) throw new FormatException("Recording exceeds 512 KiB.");
        var rows = new List<BleAdvertisement>();
        using var reader = new StringReader(input);
        while (reader.ReadLine() is string line)
        {
            var row = Parse(line);
            if (rows.Count>=Limit || rows.Count>0 && (row.Address!=rows[0].Address ||
                unchecked(row.TimeMs-rows[0].TimeMs)>61000 || unchecked(row.TimeMs-rows[^1].TimeMs)>61000))
                throw new FormatException("Expected one ordered capture from one advertiser, up to 4096 reports.");
            rows.Add(row);
        }
        if (rows.Count==0) throw new FormatException("Empty recording.");
        return rows.ToArray();
    }
}
