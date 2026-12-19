using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlashDock.Core;

public enum SignalKind { Sine, Triangle, Square, Sawtooth, DC, PWM, GPIO, Encoder, Hall, MotorTester }

public sealed record SignalModel(SignalKind Kind = SignalKind.Sine, double FrequencyHz = 1000,
    double PeakToPeakV = 2, double OffsetV = 1.65, double PhaseDeg = 0, double DutyPercent = 50,
    double DeadTimeUs = 0, string Pattern = "01 02 04 08 10 20 40 80", double Rpm = 600,
    int CyclesPerRev = 100, int RateHz = 100000, int Samples = 400, int AdcBits = 12,
    double InitialRpm = 0, double AccelRpmPerSec = 3000, double GainPerSec = 20, int PolePairs = 4)
{
    [JsonIgnore] public bool Analogue => Kind < SignalKind.PWM;
    [JsonIgnore] public bool Motor => Kind is SignalKind.Encoder or SignalKind.Hall or SignalKind.MotorTester;
    [JsonIgnore] public double CycleHz => Motor ? Math.Abs(Rpm) * CyclesPerRev / 60 : FrequencyHz;

    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter<SignalKind>(allowIntegerValues:false) }
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static SignalModel Parse(string json)
    {
        if (json.Length > 4096) throw new FormatException("Preset exceeds 4096 characters.");
        var model = JsonSerializer.Deserialize<SignalModel>(json, Options) ?? throw new FormatException("Missing preset.");
        model.Validate();
        return model;
    }

    internal byte[] Validate()
    {
        static void Limit(double value, double min, double max, string field)
        {
            if (!double.IsFinite(value) || value < min || value > max)
                throw new FormatException($"{field} must be between {min} and {max}.");
        }
        if (!Enum.IsDefined(Kind)) throw new FormatException("Unknown source.");
        Limit(RateHz, 1, 10000000, "Sample rate");
        Limit(Samples, 16, 4096, "Sample count");
        if (AdcBits is not (8 or 10 or 12 or 16)) throw new FormatException("Choose 8, 10, 12 or 16 ADC bits.");
        Limit(FrequencyHz, 0.01, 1000000, "Frequency");
        Limit(PhaseDeg, -360, 360, "Phase");
        Limit(PeakToPeakV, 0, 3.3, "Peak-to-peak voltage");
        Limit(OffsetV, 0, 3.3, "Offset");
        if (Analogue && Kind != SignalKind.DC && (OffsetV < PeakToPeakV/2 || OffsetV + PeakToPeakV/2 > 3.3))
            throw new FormatException("Adjust amplitude or offset to keep the DAC within 0–3.3 V.");
        Limit(DutyPercent, 0, 100, "Duty");
        Limit(DeadTimeUs, 0, 1000000, "Dead time");
        if (Kind == SignalKind.PWM && DeadTimeUs > 0 && DeadTimeUs * FrequencyHz >= Math.Min(DutyPercent,100-DutyPercent)*10000)
            throw new FormatException("Dead time must be shorter than each PWM interval.");
        Limit(Rpm,-100000,100000,"RPM");
        Limit(InitialRpm,-100000,100000,"Initial RPM");
        Limit(AccelRpmPerSec,0.01,10000000,"Acceleration");
        Limit(GainPerSec,0.01,10000,"Speed gain");
        Limit(PolePairs,1,1000,"Pole pairs");
        Limit(CyclesPerRev,1,100000,"Cycles per revolution");
        if (Pattern is null || Pattern.Length > 256) throw new FormatException("Invalid GPIO pattern.");
        var bytes = Pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (bytes.Length is < 1 or > 64 || bytes.Any(b => b.Length != 2 || !b.All(char.IsAsciiHexDigit)))
            throw new FormatException("Enter 1–64 hex bytes separated by spaces.");
        return Convert.FromHexString(string.Concat(bytes));
    }

    // Integrate speed error feedback with a saturated acceleration command.
    // Once the error is small enough, speed converges exponentially.
    private (double Speed, double Revolutions) Shaft(double seconds)
    {
        double error = Rpm - InitialRpm;
        double acceleration = Math.Sign(error)*AccelRpmPerSec;
        double ramp = Math.Clamp(Math.Abs(error)/AccelRpmPerSec - 1/GainPerSec,0,seconds);
        double speed = InitialRpm + acceleration*ramp;
        double area = (InitialRpm + speed)*ramp/2;
        double tail = seconds-ramp;
        double decay = Math.Exp(-GainPerSec*tail);
        area += Rpm*tail + (speed-Rpm)*(1-decay)/GainPerSec;
        return (Rpm+(speed-Rpm)*decay,area/60);
    }

    public SignalFrame Capture(long start = 0)
    {
        var pattern = Validate();
        if (start is < 0 or > 1000000000) throw new FormatException("Restart the simulation at sample zero.");
        double rate = CycleHz;
        double duty = DutyPercent/100, delay = DeadTimeUs * rate / 1e6;
        // Reduce phase before conversion to double so exact sample boundaries stay on the new step.
        decimal ticks = Motor ? (decimal)Rpm * CyclesPerRev : (decimal)FrequencyHz;
        decimal divisor = RateHz * (Motor ? 60m : 1m);
        double inverseStart = (double)((decimal)DutyPercent/100 + (decimal)DeadTimeUs*(decimal)FrequencyHz/1000000);
        int fullScale = (1 << AdcBits) - 1;
        double[] volts = new double[Samples];
        int[] codes = new int[Samples];
        double[] speeds = Kind == SignalKind.MotorTester ? new double[Samples] : [];
        ReadOnlySpan<byte> hall = [1,5,4,6,2,3];
        ReadOnlySpan<byte> encoder = [1,3,2,0];
        for (int i = 0; i < Samples; i++)
        {
            if (Kind == SignalKind.MotorTester)
            {
                var (speed, turns) = Shaft((start+i)/(double)RateHz);
                speeds[i] = speed;
                double shaft = turns + PhaseDeg/360;
                int State(int steps, int multiplier)
                {
                    double position = shaft*multiplier;
                    return Math.Min(steps-1,(int)((position-Math.Floor(position))*steps));
                }
                codes[i] = encoder[State(4,CyclesPerRev)] | (hall[State(6,PolePairs)] << 2);
                volts[i] = (codes[i] & 1)*3.3;
                continue;
            }
            decimal cycles = (start+i) * ticks / divisor + (decimal)PhaseDeg/360;
            double p = (double)(cycles - decimal.Floor(cycles));
            if (Analogue)
            {
                double amplitude = Kind switch
                {
                    SignalKind.Sine => Math.Sin(2*Math.PI*p),
                    SignalKind.Triangle => 1 - 4*Math.Abs(p-0.5),
                    SignalKind.Square => p < duty ? 1 : -1,
                    SignalKind.Sawtooth => 2*p-1,
                    _ => 0
                };
                double dac = Math.Round((OffsetV + amplitude * PeakToPeakV/2) * 4095 / 3.3);
                codes[i] = (int)Math.Round(dac * fullScale / 4095);
                volts[i] = codes[i] * 3.3 / fullScale;
            }
            else
            {
                codes[i] = Kind switch
                {
                    SignalKind.PWM => p < duty ? (p >= delay ? 1 : 0) : (p >= inverseStart ? 2 : 0),
                    SignalKind.GPIO => pattern[(long)Math.Floor(cycles % pattern.Length + pattern.Length) % pattern.Length],
                    SignalKind.Encoder => encoder[Math.Min(3,(int)(4*p))],
                    _ => hall[Math.Min(5,(int)(6*p))]
                };
                volts[i] = (codes[i] & 1)*3.3;
            }
        }
        string[] labels = Kind switch
        {
            SignalKind.PWM => ["PWM","INV"],
            SignalKind.GPIO => ["D0","D1","D2","D3","D4","D5","D6","D7"],
            SignalKind.Encoder => ["A","B"],
            SignalKind.MotorTester => ["A","B","H1","H2","H3"],
            SignalKind.Hall => ["H1","H2","H3"],
            _ => []
        };
        double shortest = Kind switch
        {
            SignalKind.Encoder => 0.25,
            SignalKind.Hall => 1d/6,
            SignalKind.PWM when delay > 0 => Math.Min(delay, Math.Min(duty,1-duty)-delay),
            SignalKind.Square or SignalKind.PWM when duty is > 0 and < 1 => Math.Min(duty,1-duty),
            _ => 1
        };
        string warning = Kind == SignalKind.DC || rate == 0 ? "" :
            2*rate >= RateHz ? "Aliasing risk. Increase sample rate above twice the source frequency." :
            shortest*RateHz/rate < 2 ? "Short transitions may be missed. Increase the sample rate." : "";
        if (speeds.Length > 0)
        {
            double peak = Math.Max(Math.Abs(speeds[0]),Math.Abs(speeds[^1]));
            warning = peak*Math.Max(4*CyclesPerRev,6*PolePairs)/60 > RateHz/2d
                ? "Feedback transitions may be missed. Increase the sample rate." : "";
        }
        return new(this,start,labels,codes,volts,warning) { Speeds = speeds };
    }
}

public sealed record SignalFrame(SignalModel Model, long Start, string[] Labels, int[] Codes, double[] Volts, string Warning)
{
    public double[] Speeds { get; init; } = [];

    public int Edge(int channel, bool rising, int after = 0)
    {
        if ((uint)channel >= Labels.Length || (uint)after >= Codes.Length)
            throw new FormatException("Choose a digital channel and a valid sample.");
        int mask = 1 << channel;
        for (int i=after+1; i<Codes.Length; i++)
            if (((Codes[i]^Codes[i-1]) & mask) != 0 && ((Codes[i]&mask)!=0) == rising) return i;
        return -1;
    }

    public double Rms => Math.Sqrt(Volts.Average(v => v*v));
    public double HighPercent => 100d*Volts.Count(v=>v>=1.65)/Volts.Length;
    public double? MeasuredHz
    {
        get
        {
            double lo = Volts.Min(), hi = Volts.Max();
            if (hi == lo) return null;
            double threshold = (hi+lo)/2;
            int first = -1, last = -1, count = 0;
            for (int i = 1; i < Volts.Length; i++)
                if (Volts[i-1] < threshold && Volts[i] >= threshold)
                {
                    if (first < 0) first = i;
                    last = i;
                    count++;
                }
            return count < 2 ? null : (double)Model.RateHz*(count-1)/(last-first);
        }
    }

    public string Csv()
    {
        var output = new StringBuilder(Model.Analogue ? "time_s,adc_code,volts" : "time_s,"+string.Join(',',Labels));
        if (Speeds.Length > 0) output.Append(",rpm");
        for (int i=0; i<Codes.Length; i++)
        {
            output.AppendLine().Append(((Start+i)/(double)Model.RateHz).ToString("R",CultureInfo.InvariantCulture));
            if (Model.Analogue) output.Append(',').Append(Codes[i]).Append(',').Append(Volts[i].ToString("R",CultureInfo.InvariantCulture));
            else for (int bit=0; bit<Labels.Length; bit++) output.Append(',').Append((Codes[i]>>bit)&1);
            if (Speeds.Length > 0) output.Append(',').Append(Speeds[i].ToString("R",CultureInfo.InvariantCulture));
        }
        return output.ToString();
    }
}
