using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using FlashDock.Core;

namespace FlashDock.Studio;

public partial class SignalLab : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private SignalFrame frame = new SignalModel().Capture();
    private bool loading;
    private static readonly int[] Bits = [8,10,12,16];

    public SignalLab()
    {
        InitializeComponent();
        SourceKind.ItemsSource = new[] { "Sine", "Triangle", "Square", "Sawtooth", "DC level",
            "Complementary PWM", "GPIO pattern", "Quadrature encoder", "Hall feedback", "Motor controller tester" };
        Trace.Picked += Pick;
        Script.Text = Example;
        Script.TextChanging += (_,_) =>
        {
            Results.ItemsSource = null;
            if (TestPanel.IsVisible) Notice("Sequence edited. Run tests to refresh results.");
        };
        Resolution.ItemsSource = Bits;
        SourceKind.SelectionChanged += (_,_) => { if (!loading) Defaults(); };
        timer.Tick += (_,_) =>
        {
            long next = frame.Start + Math.Max(1,frame.Model.Samples/10);
            if (next > 1000000000) { Stop(); return; }
            Display(frame.Model.Capture(next));
        };
        LoadModel(frame.Model);
    }

    private void Defaults()
    {
        var kind = (SignalKind)SourceKind.SelectedIndex;
        LoadModel(kind switch
        {
            SignalKind.MotorTester => new(kind, CyclesPerRev:8, RateHz:4000, Samples:1600),
            SignalKind.PWM => new(kind, DutyPercent:40, DeadTimeUs:50),
            SignalKind.Hall => new(kind, CyclesPerRev:4, RateHz:4000),
            SignalKind.GPIO => new(kind, RateHz:20000),
            _ => new(kind)
        });
    }

    private void LoadModel(SignalModel m, SignalFrame? result = null)
    {
        Stop();
        loading = true;
        SourceKind.SelectedIndex = (int)m.Kind;
        Resolution.SelectedItem = m.AdcBits;
        void Set(TextBox box, double value) => box.Text = value.ToString("R",CultureInfo.InvariantCulture);
        Set(Frequency,m.FrequencyHz);
        Set(Phase,m.PhaseDeg);
        Set(Amplitude,m.PeakToPeakV);
        Set(Offset,m.OffsetV);
        Set(Duty,m.DutyPercent);
        Set(DeadTime,m.DeadTimeUs);
        Set(Speed,m.Rpm);
        Set(Initial,m.InitialRpm);
        Set(Acceleration,m.AccelRpmPerSec);
        Set(Gain,m.GainPerSec);
        Set(Pairs,m.PolePairs);
        Controller.IsVisible = m.Kind == SignalKind.MotorTester;
        Digital.IsVisible = !m.Analogue;
        Set(Cycles,m.CyclesPerRev);
        Set(Rate,m.RateHz);
        Set(CountBox,m.Samples);
        Bytes.Text = m.Pattern;
        FrequencyRow.IsVisible = !m.Motor && m.Kind != SignalKind.DC;
        PhaseRow.IsVisible = m.Kind is not (SignalKind.DC or SignalKind.GPIO);
        AmplitudeRow.IsVisible = m.Analogue && m.Kind != SignalKind.DC;
        ResolutionRow.IsVisible = OffsetRow.IsVisible = m.Analogue;
        DutyRow.IsVisible = m.Kind is SignalKind.Square or SignalKind.PWM;
        DeadTimeRow.IsVisible = m.Kind == SignalKind.PWM;
        SpeedRow.IsVisible = CyclesRow.IsVisible = m.Motor;
        BytesRow.IsVisible = m.Kind == SignalKind.GPIO;
        SourceHelp.Text = m.Kind switch
        {
            SignalKind.MotorTester => "Speed is the target. Gain scales speed error to acceleration. A/B and Hall channels follow one shaft.",
            SignalKind.GPIO => "One byte per clock tick. D0 is the least significant bit.",
            SignalKind.PWM => "Dead time delays each rising edge. Both outputs are low during the gap.",
            SignalKind.Hall => "Cycles per revolution sets pole pairs. Negative RPM reverses the sequence.",
            SignalKind.Encoder => "Enter A cycles per revolution. Negative RPM reverses direction.",
            _ => "Ideal 12-bit DAC to ADC loopback, 0 to 3.3 V. Use Single or Run to apply edits."
        };
        loading = false;
        Trace.First = Trace.Second = null;
        Display(result ?? m.Capture());
        Channel.ItemsSource = frame.Labels;
        Channel.SelectedIndex = m.Analogue ? -1 : 0;
    }

    private SignalModel ReadModel()
    {
        static double Number(TextBox field) =>
            double.TryParse(field.Text?.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double n)
            ? n : throw new FormatException("Enter a number in each numeric field.");
        static int Whole(TextBox field) => int.TryParse(field.Text,out int n) ? n :
            throw new FormatException("Sample rate, count and cycles per revolution must be integers.");
        return new((SignalKind)SourceKind.SelectedIndex,Number(Frequency),Number(Amplitude),Number(Offset),
            Number(Phase),Number(Duty),Number(DeadTime),Bytes.Text ?? "",Number(Speed),Whole(Cycles),
            Whole(Rate),Whole(CountBox),Bits[Resolution.SelectedIndex],
            Number(Initial),Number(Acceleration),Number(Gain),Whole(Pairs));
    }

    private void Display(SignalFrame value)
    {
        frame = value;
        var m = frame.Model;
        if (Trace.First >= frame.Codes.Length || Trace.Second >= frame.Codes.Length)
            Trace.First = Trace.Second = null;
        Trace.Update(frame);
        UpdateTiming();
        PlotTitle.Text = m.Analogue ? "Oscilloscope  /  V" : "Logic analyser";
        double ms = 100d*m.Samples/m.RateHz;
        TimeScale.Text = ms < 1 ? $"{1000*ms:G4} µs / div" : $"{ms:G4} ms / div";
        string hz = frame.MeasuredHz is double f ? $"{f:G5} Hz" : "Need two rising edges";
        Readout.Text = m.Analogue ?
            $"Min {frame.Volts.Min():F3} V     Max {frame.Volts.Max():F3} V     RMS {frame.Rms:F3} V     {hz}" :
            $"{frame.Labels[0]}    •    {frame.HighPercent:F2}% high     •     {hz}";
        Details.Text = $"{m.Kind}   /   {m.RateHz:N0} samples/s   /   {m.Samples} samples   /   Start {frame.Start/(double)m.RateHz:G6} s";
        if (m.Motor)
        {
            Details.Text += $"   /   Set {m.Rpm:G5} RPM";
            if (frame.Speeds.Length > 0)
                Readout.Text = $"Shaft {frame.Speeds[0]:F1} → {frame.Speeds[^1]:F1} RPM     Error {m.Rpm-frame.Speeds[^1]:F1} RPM";
            else if (frame.MeasuredHz is double measured)
                Details.Text += $"   /   Sampled speed {60*measured/m.CyclesPerRev:G5} RPM";
        }
        if (frame.Warning.Length > 0) Notice(frame.Warning,true);
        else Notice(timer.IsEnabled ? "Running. Each update advances one division. Stop to freeze this window." :
            "Paused. Single applies settings from time zero. Run advances the simulation.");
    }

    private void Notice(string text, bool warning = false)
    {
        Feedback.Text = text;
        Feedback.Foreground = warning ? Brushes.DarkRed : Brushes.DarkSlateGray;
    }

    internal void Stop()
    {
        timer.Stop();
        SettingsPanel.IsEnabled = !PresetPanel.IsVisible && !TestPanel.IsVisible;
        RunButton.Content = "Run";
        Display(frame);
    }

    private void Single(object? sender, RoutedEventArgs e)
    {
        Stop();
        try { Display(ReadModel().Capture()); }
        catch (FormatException error) { Notice(error.Message + " Previous trace retained.",true); }
    }

    private void ToggleRun(object? sender, RoutedEventArgs e)
    {
        if (timer.IsEnabled) { Stop(); return; }
        try
        {
            var model = ReadModel();
            var next = model.Capture(model == frame.Model ? frame.Start : 0);
            timer.Start();
            SettingsPanel.IsEnabled = false;
            RunButton.Content = "Stop";
            Display(next);
        }
        catch (FormatException error) { Notice(error.Message,true); }
    }

    private void ResetSource(object? sender, RoutedEventArgs e) => Defaults();

    private void TogglePreset(object? sender, RoutedEventArgs e)
    {
        Stop();
        ShowPreset(!PresetPanel.IsVisible);
        if (PresetPanel.IsVisible)
        {
            Preset.Text = frame.Model.ToJson();
            Notice("Edit or paste a generator preset. Apply replaces the controls and restarts at sample zero.");
        }
    }

    private void ShowPreset(bool show)
    {
        TestsButton.IsEnabled = !show;
        PresetPanel.IsVisible = show;
        SettingsPanel.IsEnabled = RunButton.IsEnabled = SingleButton.IsEnabled = CsvButton.IsEnabled = !show;
    }

    private void ApplyPreset(object? sender, RoutedEventArgs e)
    {
        try
        {
            LoadModel(SignalModel.Parse(Preset.Text ?? ""));
            ShowPreset(false);
        }
        catch (Exception error) when (error is JsonException or FormatException) { Notice(error.Message,true); }
    }

    private const string Example = """
        [
          {
            "Name": "Accelerate",
            "Signal": { "Kind": "MotorTester", "Rpm": 600,
              "CyclesPerRev": 8, "RateHz": 4000, "Samples": 1600 },
            "Metric": "ErrorRpm", "Min": 0, "Max": 2
          },
          {
            "Name": "PWM with dead time",
            "Signal": { "Kind": "PWM", "DutyPercent": 40,
              "DeadTimeUs": 50 },
            "Metric": "HighPercent", "Min": 34.9, "Max": 35.1
          }
        ]
        """;

    private void ToggleTests(object? sender, RoutedEventArgs e)
    {
        Stop();
        TestPanel.IsVisible = !TestPanel.IsVisible;
        SettingsPanel.IsEnabled = PresetButton.IsEnabled = RunButton.IsEnabled =
            SingleButton.IsEnabled = CsvButton.IsEnabled = !TestPanel.IsVisible;
        if (TestPanel.IsVisible) Notice("Each step runs an independent simulated capture. Select a result to inspect its trace.");
    }

    private void RunTests(object? sender, RoutedEventArgs e)
    {
        Results.ItemsSource = null;
        try
        {
            var results = SignalTests.Run(Script.Text ?? "");
            Results.ItemsSource = results;
            int failed = Array.FindIndex(results,r => !r.Passed);
            Results.SelectedIndex = Math.Max(0,failed);
            Notice($"{results.Count(r=>r.Passed)} of {results.Length} passed. Select a result and choose Inspect trace.",failed >= 0);
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { Notice(ex.Message,true); }
    }

    private void Inspect(object? sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not SignalResult item) { Notice("Run tests and select a result.",true); return; }
        ToggleTests(sender,e);
        LoadModel(item.Frame.Model,item.Frame);
        Notice(item.ToString(),!item.Passed);
    }

    private void Trigger(object? sender, RoutedEventArgs e)
    {
        Stop();
        try
        {
            var model = ReadModel();
            int channel = Channel.SelectedIndex;
            bool rising = Slope.SelectedIndex == 0;
            int pre = model.Samples/4;
            for (int window=0; window<8; window++)
            {
                var chunk = model.Capture(window*(model.Samples-1));
                int edge = chunk.Edge(channel,rising);
                if (edge < 0) continue;
                long sample = chunk.Start+edge;
                long start = Math.Max(0,sample-pre);
                Trace.First = (int)(sample-start);
                Trace.Second = null;
                Display(model.Capture(start));
                Notice($"Triggered on {frame.Labels[channel]} at sample {sample}. " + frame.Warning, frame.Warning.Length>0);
                return;
            }
            Notice("No matching edge in eight windows from time zero. Previous trace retained.",true);
        }
        catch (FormatException error) { Notice(error.Message,true); }
    }

    private void Pick(int index)
    {
        if (timer.IsEnabled) Stop();
        if (Trace.First == null || Trace.Second != null)
        {
            Trace.First = index;
            Trace.Second = null;
        }
        else Trace.Second = index;
        UpdateTiming();
    }

    private void ClearCursors(object? sender, RoutedEventArgs e)
    {
        Trace.First = Trace.Second = null;
        UpdateTiming();
    }

    private void UpdateTiming()
    {
        Trace.InvalidateVisual();
        double Time(int i) => (frame.Start+i)*1e6/frame.Model.RateHz;
        if (Trace.First is not int a)
        {
            Timing.Text = "Click the trace twice to measure time between samples.";
            return;
        }
        Timing.Text = $"1   {Time(a):G10} µs";
        if (Trace.Second is not int b) { Timing.Text += "    •    Click to set cursor 2"; return; }
        int count = Math.Abs(b-a);
        Timing.Text += $"    2   {Time(b):G10} µs    Δ {count*1e6/frame.Model.RateHz:G6} µs";
        if (count > 0) Timing.Text += $"    1/Δ {(double)frame.Model.RateHz/count:G5} Hz";
    }

    private static readonly FilePickerFileType TestsType = new("JSON") { Patterns = ["*.json"] };

    private async void OpenTests(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Open signal sequence", FileTypeFilter = [TestsType]
            });
            if (files.Count == 0) return;
            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream,new UTF8Encoding(false,true));
            var buffer = new char[32769];
            int length = await reader.ReadBlockAsync(buffer.AsMemory());
            string json = new(buffer,0,length);
            SignalTests.Validate(json);
            Script.Text = json;
            Results.ItemsSource = null;
            Notice("Loaded " + file.Name + ". Choose Run tests to evaluate.");
        }
        catch (Exception ex) { Notice("Sequence unchanged. " + ex.Message,true); }
    }

    private async void SaveTests(object? sender, RoutedEventArgs e)
    {
        string json = Script.Text ?? "";
        try { SignalTests.Validate(json); }
        catch (Exception ex) when (ex is FormatException or JsonException) { Notice(ex.Message,true); return; }
        await Save("Save signal sequence","sequence.json",TestsType,json);
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        Stop();
        await Save("Export signal samples","signal.csv",new("CSV") { Patterns = ["*.csv"] },frame.Csv());
    }

    private async Task Save(string title, string name, FilePickerFileType type, string contents)
    {
        try
        {
            using var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = title, SuggestedFileName = name, DefaultExtension = name.Split('.')[1],
                FileTypeChoices = [type]
            });
            if (file is null) return;
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(contents));
            }
            Notice("Saved " + file.Name);
        }
        catch (Exception error) { Notice("Export failed. " + error.Message,true); }
    }
}
