namespace FlashDock.Core;

// No hardware adapter. Every displayed byte is decoded back from two logic levels.
public sealed class I2cSimulator
{
    private readonly byte[] sensor = new byte[256];
    private readonly byte[] memory = new byte[256];
    private readonly List<I2cSample> samples = [];
    private decimal step, now;
    private const int Sensor = 0x48, Memory = 0x50;

    public I2cSimulator()
    {
        sensor[0] = 0x09;
        sensor[1] = 0xE6;
        sensor[0x0F] = 0x42;
        "FlashDock"u8.CopyTo(memory);
        Clear();
    }

    public void Clear()
    {
        samples.Clear();
        samples.Add(new(0, true, true));
        now = 0;
    }

    private void Prepare(int khz, int maxEdges)
    {
        if (khz is not (100 or 400)) throw new FormatException("Choose 100 or 400 kHz.");
        if (samples.Count + maxEdges > I2cCapture.MaxSamples)
            throw new FormatException("Simulation is full. Export or clear it before continuing.");
        step = 250m / khz;
    }

    private void Level(bool clock, bool data, int ticks = 1)
    {
        now += step * ticks;
        samples.Add(new(now, clock, data));
    }

    private void Start(int address, bool read, bool ack)
    {
        Level(true, false, 2);
        Level(false, false);
        Send((byte)(address * 2 + (read ? 1 : 0)), ack);
    }

    private void Bit(bool high)
    {
        Level(false, high);
        Level(true, high);
        Level(false, high, 2);
    }

    private void Send(byte value, bool ack)
    {
        for (int bit = 7; bit >= 0; --bit) Bit((value & (1 << bit)) != 0);
        Bit(!ack);
    }

    private void Stop()
    {
        Level(false, false);
        Level(true, false);
        Level(true, true, 2);
    }

    public const int ScanCount = 0x77 - 8 + 1;

    public I2cCapture Scan(int khz)
    {
        Prepare(khz, ScanCount * 32);
        for (int address = 8; address <= 0x77; address++)
        {
            Start(address, false, address is Sensor or Memory);
            Stop();
        }
        return I2cCapture.Decode(samples);
    }

    public I2cCapture Read(int address, int register, int count, int khz)
        => Transfer(address, register, count, null, khz);

    public I2cCapture Write(int address, int register, byte[] payload, int khz)
        => Transfer(address, register, payload.Length, payload, khz);

    private I2cCapture Transfer(int address, int register, int count, byte[]? write, int khz)
    {
        if (address is < 8 or > 0x77) throw new FormatException("Use a 7-bit address from 08 to 77 hex.");
        if (register is < 0 or > 255 || count is < 1 or > 32 || register + count > 256)
            throw new FormatException("Use 1–32 bytes within registers 00–FF.");
        Prepare(khz, 100 + 27 * count);
        var target = address switch { Sensor => sensor, Memory => memory, _ => null };
        Start(address, false, target != null);
        if (target != null)
        {
            Send((byte)register, true);
            if (write == null)
            {
                Level(false, true);
                Level(true, true);
                Start(address, true, true);
                for (int i = 0; i < count; ++i) Send(target[register + i], i < count - 1);
            }
            else
            {
                bool allowed = address == Memory || (register == 2 && count == 1);
                if (allowed)
                {
                    write.CopyTo(target, register);
                    foreach (byte value in write) Send(value, true);
                }
                else Send(write[0], false);
            }
        }
        Stop();
        return I2cCapture.Decode(samples);
    }
}
