using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using FlashDock.Core;

namespace FlashDock.Studio.Serial;

internal enum InstrumentMode : byte
{
    Idle, UartA, UartB, Dual, I2cTrace, SpiTrace, Adc, I2cMaster, SpiMaster, I2cSensor, SpiSensor, Dac, Pwm
}

internal sealed record InstrumentSetup(InstrumentMode Mode, int Parameter, int Option, int Rate, byte[] Payload)
{
    internal byte[] Start()
    {
        bool empty = Payload.Length == 0;
        bool address = Parameter is >= 8 and <= 0x77;
        bool spi = Parameter is >= 0 and <= 3;
        bool slow = Rate is 10 or 25;
        bool valid = Mode switch
        {
            InstrumentMode.UartA or InstrumentMode.UartB or InstrumentMode.Dual =>
                Parameter is 1 or 2 && Option is 1 or 2 && Rate == 0 && empty,
            InstrumentMode.I2cTrace => Parameter == 0 && Option == 0 && Rate == 0 && empty,
            InstrumentMode.SpiTrace => spi && Option == 0 && Rate == 0 && empty,
            InstrumentMode.Adc => Parameter == 0 && Option == 0 && Rate is >= 1 and <= 1000 && empty,
            InstrumentMode.I2cMaster => address && Option is >= 0 and <= 16 && (!empty || Option > 0) && slow,
            InstrumentMode.SpiMaster => spi && Option == 0 && !empty && slow,
            InstrumentMode.I2cSensor => address && Option == 0 && !empty && Rate == 0,
            InstrumentMode.SpiSensor => spi && Option == 0 && !empty && Rate == 0,
            InstrumentMode.Dac => Parameter is >= 0 and <= 2 && Option == 0 && Rate is >= 1 and <= 500 &&
                                  Payload.Length == 2 && Payload[1] < 16,
            InstrumentMode.Pwm => Parameter == 0 && Option is >= 1 and <= 99 && Rate is >= 20 and <= 10000 && empty,
            _ => false
        };
        if (!valid || Payload.Length > 16) throw new FormatException("Check the selected mode, limits and payload (up to 16 bytes).");
        return [1,(byte)Mode,(byte)Parameter,(byte)Option,(byte)Rate,(byte)(Rate >> 8),..Payload];
    }
}

internal readonly record struct InstrumentPoint(uint Tick, byte Key, byte Value)
{
    internal decimal Microseconds => Tick / 10m;
    internal int Code => Key * 256 + Value;
}

internal sealed record InstrumentPage(byte Result, InstrumentMode Mode, bool Running, bool Fixture,
    bool More, uint Drops, InstrumentPoint[] Points)
{
    internal static InstrumentPage Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 8 or > 32 || (data.Length-8)%6 != 0 || data[0] > 6 ||
            data[1] > 12 || data[2] > 3 || data[3] > 1)
            throw new InvalidDataException("Invalid instrument reply.");
        var points = new InstrumentPoint[(data.Length-8)/6];
        for (int i=0; i<points.Length; ++i)
        {
            var record = data[(8+6*i)..];
            points[i] = new(BinaryPrimitives.ReadUInt32LittleEndian(record), record[4], record[5]);
        }
        return new(data[0],(InstrumentMode)data[1],(data[2]&1)!=0,(data[2]&2)!=0,data[3]!=0,
            BinaryPrimitives.ReadUInt32LittleEndian(data[4..]),points);
    }

    internal string? Error => Result switch
    {
        0 => null, 1 => "Settings rejected by the board.",
        2 => "Output locked. Requires fixture firmware and USER held during Start.",
        3 => "Another capture or LPUART1 lease is active.",
        4 => "Peripheral or bus fault. Check the fixture and bus idle state.",
        5 => "I²C NACK received.", _ => "Peripheral timed out."
    };
}

// One run per identified STM32 session. No retry of a potentially active transfer.
internal sealed class InstrumentClient(ReceiveWindow buffer)
{
    internal async Task<InstrumentPage> Request(byte[] payload, CancellationToken token)
    {
        if (payload[0] != 3 && (buffer.Armed || buffer.Repeating))
            throw new InvalidOperationException("Disable automatic replies and repeat first.");
        return InstrumentPage.Parse(await buffer.Bench.Request(buffer,9,payload,token));
    }

    internal async Task Run(InstrumentSetup setup, Action<InstrumentPage> update, CancellationToken stop,
        CancellationToken session)
    {
        var request = setup.Start();
        bool cleanup = true;
        buffer.InstrumentActive = true;
        try
        {
            var page = await Request(request,session);
            if (page.Result != 0 && page.Result <= 3) cleanup = false;
            if (page.Error != null && page.Result <= 3) throw new InvalidOperationException(page.Error);
            bool stopping = false;
            long deadline = Environment.TickCount64 + 60000;
            for (;;)
            {
                if (page.Mode != setup.Mode) throw new InvalidDataException("Instrument mode changed.");
                update(page);
                if (!page.Running && !page.More)
                {
                    cleanup = false;
                    if (page.Error != null) throw new InvalidOperationException(page.Error);
                    return;
                }
                if (Environment.TickCount64 >= deadline) throw new TimeoutException("Run exceeded one minute.");
                if (stop.IsCancellationRequested && !stopping)
                {
                    stopping = true;
                    page = await Request([3],session);
                    if (page.Running) throw new IOException("Stop was not acknowledged.");
                    continue;
                }
                if (!page.More && page.Points.Length == 0)
                    await Task.Delay(setup.Mode >= InstrumentMode.Dac ? 100 : 10,session);
                page = await Request([2],session);
            }
        }
        finally
        {
            buffer.InstrumentActive = false;
            if (cleanup && !session.IsCancellationRequested)
            {
                try { await Request([3],session); }
                catch (Exception ex) { throw new IOException("Stop unconfirmed. Wait for the board lease to expire.",ex); }
            }
        }
    }
}

internal sealed class InstrumentLog(InstrumentSetup setup)
{
    internal const int Limit = 32768;
    internal readonly List<InstrumentPoint> Points = [];
    internal uint Drops { get; private set; }
    internal InstrumentMode Mode => setup.Mode;

    internal void Append(InstrumentPage page)
    {
        if (page.Mode != Mode || Points.Count + page.Points.Length > Limit)
            throw new InvalidDataException("Capture changed or exceeded 32,768 records.");
        Drops = page.Drops;
        foreach (var p in page.Points)
        {
            if (Points.Count != 0 && Points[^1].Tick > p.Tick) throw new InvalidDataException("Board time moved backwards.");
            Points.Add(p);
        }
    }

    internal string Describe(InstrumentPoint point)
    {
        var (tick,key,value) = point;
        string label = Mode switch
        {
            <= InstrumentMode.Dual when key > 2 => $"UART {((key & 3)==1 ? "A" : "B")} error flags 0x{value:X2}",
            <= InstrumentMode.Dual => $"{(key==1 ? "A → B" : "B → A")}   {value:X2}   {(value is >=32 and <=126 ? (char)value : '·')}",
            InstrumentMode.I2cTrace => $"SCL {value>>1}   SDA {value&1}",
            InstrumentMode.SpiTrace => $"CS {value&1}   SCK {(value>>1)&1}   MOSI {(value>>3)&1}   MISO {(value>>2)&1}",
            InstrumentMode.Adc => $"ADC   {point.Code,4} / 4095",
            _ => $"{(key==1 ? "Controller → sensor" : "Sensor → controller")}   {value:X2}"
        };
        return FormattableString.Invariant($"{tick/10m,11:F1} µs   {label}");
    }

    internal string Decode()
    {
        if (Drops != 0) return "Incomplete capture. Decoding disabled after loss.";
        if (Mode == InstrumentMode.I2cTrace && Points.Count > 1)
        {
            var decoded = I2cCapture.Decode(Points.Select(p =>
                new I2cSample(p.Microseconds,(p.Value&2)!=0,(p.Value&1)!=0)).ToArray());
            return string.Join("\n", decoded.Transfers.Select(t =>
                $"{t.Time} µs   {t.AddressHex} {t.Direction}   {t.Hex}   {t.Result}"));
        }
        if (Mode != InstrumentMode.SpiTrace || Points.Count == 0) return "";
        StringBuilder text = new();
        int bits=0, mosi=0, miso=0;
        bool rising = setup.Parameter is 0 or 3;
        bool selected = false;
        int previous = Points[0].Value;
        foreach (var p in Points.Skip(1))
        {
            int state = p.Value;
            if ((state & 1)!=0)
            {
                if (bits != 0) text.AppendLine($"Partial word · {bits} bits");
                selected=false;
                bits=mosi=miso=0;
            }
            else if ((previous & 1)!=0) selected=true;
            else if (selected && ((state^previous)&2)!=0 && ((state&2)!=0)==rising)
            {
                mosi=(mosi<<1)|((state>>3)&1);
                miso=(miso<<1)|((state>>2)&1);
                if (++bits==8)
                {
                    text.AppendLine($"{p.Microseconds} µs   MOSI {mosi:X2}   MISO {miso:X2}");
                    bits=mosi=miso=0;
                }
            }
            previous=state;
        }
        if (selected) text.AppendLine("Truncated chip select");
        return text.ToString();
    }

    internal const string CsvHeader = "time_us,mode,key,value,drops";

    internal static string UartReplay(TextReader reader)
    {
        StringBuilder text = new();
        string? mode = null;
        decimal time = 0;
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split(',',5);
            if (fields.Length != 5 || fields[1] is not ("UartA" or "UartB" or "Dual") ||
                (mode != null && mode != fields[1]) || fields[4] != "0" ||
                !decimal.TryParse(fields[0],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var stamp) ||
                stamp < time || fields[2] is not ("1" or "2") ||
                (fields[1]=="UartA" && fields[2]!="1") || (fields[1]=="UartB" && fields[2]!="2") ||
                !byte.TryParse(fields[3],NumberStyles.None,CultureInfo.InvariantCulture,out var value))
                throw new FormatException("Select a complete UART capture without drops or line errors.");
            if (++count > 4096) throw new FormatException("Limit replay to 4,096 bytes.");
            mode = fields[1];
            time = stamp;
            text.Append(fields[2]=="1" ? "A " : "B ").Append(value.ToString("X2")).Append('\n');
        }
        if (count == 0) throw new FormatException("Empty recording.");
        return text.ToString();
    }

    internal string Export()
    {
        bool i2c = Mode == InstrumentMode.I2cTrace;
        var csv = new StringBuilder(i2c ? "time_us,scl,sda\n" : CsvHeader+"\n");
        foreach (var p in Points)
        {
            csv.Append(p.Microseconds.ToString(CultureInfo.InvariantCulture)).Append(',');
            if (i2c) csv.Append(p.Value>>1).Append(',').Append(p.Value&1);
            else csv.Append(Mode).Append(',').Append(p.Key).Append(',').Append(p.Value).Append(',').Append(Drops);
            csv.AppendLine();
        }
        return csv.ToString();
    }
}
