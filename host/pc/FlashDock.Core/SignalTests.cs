using System.Text.Json;

namespace FlashDock.Core;

public sealed record SignalResult(string Name, SignalFrame Frame, string Metric, double? Actual,
    double Min, double Max)
{
    public bool Passed => Actual is double n && n >= Min && n <= Max && Frame.Warning.Length == 0;
    public override string ToString() =>
        $"{(Passed ? "PASS" : "FAIL")}   {Name}   •   {Metric} {Actual?.ToString("G6") ?? "unavailable"}   [{Min:G6}, {Max:G6}]" +
        (Frame.Warning.Length == 0 ? "" : "   ⚠ sampling");
}

public static class SignalTests
{
    private sealed class Step
    {
        public required string Name { get; init; }
        public required SignalModel Signal { get; init; }
        public long StartSample { get; init; }
        public required string Metric { get; init; }
        public required double Min { get; init; }
        public required double Max { get; init; }
    }

    public static void Validate(string json) => Parse(json);

    private static Step[] Parse(string json)
    {
        if (json.Length > 32768) throw new FormatException("Limit test sequences to 32,768 characters.");
        var steps = JsonSerializer.Deserialize<Step[]>(json,SignalModel.Options);
        if (steps is not { Length: >= 1 and <= 32 }) throw new FormatException("Enter 1–32 test steps.");
        for (int i=0; i<steps.Length; i++)
        {
            var step = steps[i];
            if (step == null || string.IsNullOrWhiteSpace(step.Name) || step.Name.Length > 60 ||
                step.Name.Any(char.IsControl) || step.Signal is null || !double.IsFinite(step.Min) ||
                !double.IsFinite(step.Max) || step.Min > step.Max || step.StartSample is < 0 or > 1000000000)
                throw new FormatException($"Invalid name, source, start sample or range in step {i+1}.");
            step.Signal.Validate();
            _ = Measure(step,null);
        }
        return steps;
    }

    private static double? Measure(Step step, SignalFrame? frame) => step.Metric switch
    {
        "FrequencyHz" => frame?.MeasuredHz,
        "HighPercent" when !step.Signal.Analogue => frame?.HighPercent,
        "RmsV" when step.Signal.Analogue => frame?.Rms,
        "MinV" when step.Signal.Analogue => frame?.Volts.Min(),
        "MaxV" when step.Signal.Analogue => frame?.Volts.Max(),
        "FinalRpm" when step.Signal.Kind == SignalKind.MotorTester => frame?.Speeds[^1],
        "ErrorRpm" when step.Signal.Kind == SignalKind.MotorTester =>
            frame == null ? null : Math.Abs(step.Signal.Rpm-frame.Speeds[^1]),
        _ => throw new FormatException($"Unknown or incompatible metric for {step.Name}.")
    };

    public static SignalResult[] Run(string json)
    {
        var results = new List<SignalResult>();
        foreach (var step in Parse(json))
        {
            var frame = step.Signal.Capture(step.StartSample);
            var value = Measure(step,frame);
            results.Add(new(step.Name,frame,step.Metric,value,step.Min,step.Max));
        }
        return results.ToArray();
    }
}
