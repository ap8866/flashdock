using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FlashDock.Studio.Serial;
using static FlashDock.Studio.Serial.InstrumentMode;

namespace FlashDock.Studio;

public partial class InstrumentWindow : Window
{
    private static readonly string[] Names = [
        "UART · A", "UART · B", "UART · two directions", "I²C · passive trace", "SPI · passive trace",
        "ADC · sample", "I²C · controller", "SPI · controller", "I²C · register sensor",
        "SPI · repeating sensor", "DAC · waveform", "PWM · generator"
    ];
    private InstrumentClient client = null!;
    private CancellationToken session;
    private CancellationTokenSource? run;
    private bool fixture;
    private InstrumentLog? capture;
    private bool completed;
    private InstrumentMode Selected => (InstrumentMode)(Mode.SelectedIndex+1);

    public InstrumentWindow()
    {
        InitializeComponent();
        Mode.ItemsSource = Names;
        Mode.SelectionChanged += (_,_) => Configure();
        Mode.SelectedIndex = 0;
    }

    internal async Task Open(InstrumentClient link, string port, bool outputs, CancellationToken token)
    {
        client = link;
        session = token;
        fixture = outputs;
        Title = Heading.Text = $"STM32 instruments  ·  {port}";
        Access.Text = outputs ? "Fixture firmware · physical confirmation required for outputs" :
            "Passive firmware · external outputs locked";
        Configure();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Closed += (_,_) => { run?.Cancel(); closed.TrySetResult(); };
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { if (IsVisible) Close(); }));
        Show();
        await closed.Task;
        while (run != null && !token.IsCancellationRequested) await Task.Delay(20);
    }

    private void Configure()
    {
        var mode = Selected;
        bool uart = mode <= Dual;
        bool spi = mode is SpiTrace or SpiSensor or SpiMaster;
        bool controller = mode is I2cMaster or SpiMaster;
        bool active = mode >= I2cMaster;
        FirstGroup.IsVisible = spi || mode is UartA or Dual or Dac;
        SecondGroup.IsVisible = mode is UartB or Dual;
        FirstLabel.Text = uart ? "A · baud" : spi ? "Clock mode" : "Waveform";
        First.ItemsSource = uart ? new[]{"9600","115200"} : spi ? ["0","1","2","3"] : ["DC","Sine","Triangle"];
        Second.ItemsSource = new[]{"9600","115200"};
        First.SelectedIndex = Second.SelectedIndex = 0;
        AddressGroup.IsVisible = mode is I2cSensor or I2cMaster;
        RateGroup.IsVisible = controller || mode is Adc or Dac or Pwm;
        RateLabel.Text = controller ? "Clock ceiling · 10 or 25 kHz" :
            mode == Adc ? "Sample rate · 1–1000 Hz" : mode == Dac ? "Frequency · 1–500 Hz (AC)" : "Frequency · 20–10000 Hz";
        Rate.Text = controller ? "10" : mode == Dac ? "10" : "100";
        OptionGroup.IsVisible = mode is I2cMaster or Dac or Pwm;
        OptionLabel.Text = mode == Dac ? "Peak code · 0–4095" : mode == Pwm ? "Duty · 1–99 %" : "Bytes to read · 0–16";
        Option.Text = mode == Dac ? "2048" : mode == Pwm ? "50" : "2";
        PayloadGroup.IsVisible = controller || mode is I2cSensor or SpiSensor;
        PayloadLabel.Text = controller ? "Write · hex bytes" : "Sensor data · hex bytes";
        Payload.Text = controller ? spi ? "9F 00 00" : "00" : "09 E6";
        Route.Text = mode switch
        {
            UartA => "A · PB7 (LPUART1 RX)", UartB => "B · PC11 (UART4 RX)",
            Dual => "A · PB7    B · PC11",
            Adc => "PC0 · ADC1 channel 10", Dac => "PA5 · DAC1 output 2", Pwm => "PE9 · TIM1 channel 1",
            _ when spi => "PE11 CS · PE12 SCK\nPE13 MISO · PE14 MOSI",
            _ => "PF1 SCL · PF0 SDA"
        };
        Hint.Text = mode switch
        {
            <= Dual => "Receive only · 8N1. Tap each direction separately. The debugger link limits sustained throughput.",
            I2cTrace or SpiTrace => "One 20 ms polled capture. Short transitions may be missed. Decode requires a complete transfer.",
            Adc => "12-bit raw codes. The plot scales to the latest 512 samples. No voltage calibration.",
            I2cMaster => "Write, read or write then repeated START. Requires a single-controller bus and verified pull-ups.",
            SpiMaster => "One active-low chip select. 8-bit words, MSB first.",
            I2cSensor => "First write byte sets a register index. Reads and subsequent writes wrap through the initial data.",
            SpiSensor => "Preloaded response repeats continuously across chip selects. MSB first.",
            Dac => "DC or a 32-step waveform from zero to peak. No external load.",
            _ => "Active-high signal only. Never connect a motor directly."
        };
        Guard.Text = !active ? "Keep headers isolated until the fixture has been checked." :
            !fixture ? "Locked in the standard build. This mode drives pins." :
            "Verified fixture only. Hold USER when starting. Output ends on Stop or after 10 s.";
        Start.IsEnabled = !active || fixture;
        Start.Content = active ? "Start output" : "Start";
    }

    private static int Number(TextBox field) =>
        int.TryParse(field.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int value) ? value :
            throw new FormatException("Enter a whole number in each numeric field.");

    private InstrumentSetup ReadSetup()
    {
        var mode = Selected;
        int parameter = mode <= Dual ? First.SelectedIndex+1 : FirstGroup.IsVisible ? First.SelectedIndex : 0;
        if (AddressGroup.IsVisible) parameter = Convert.ToByte(Address.Text ?? "",16);
        int option = mode <= Dual ? Second.SelectedIndex+1 : OptionGroup.IsVisible ? Number(Option) : 0;
        int rate = RateGroup.IsVisible ? Number(Rate) : 0;
        byte[] bytes = PayloadGroup.IsVisible && !string.IsNullOrWhiteSpace(Payload.Text) ?
            SerialText.Encode(Payload.Text,2,0) : [];
        if (mode == Dac)
        {
            if (option > 4095) throw new FormatException("Peak must be 0–4095.");
            bytes = [(byte)option,(byte)(option>>8)];
            option = 0;
        }
        return new(mode,parameter,option,rate,bytes);
    }

    private async void StartClick(object? sender, RoutedEventArgs e)
    {
        if (run != null || !Start.IsEnabled || session.IsCancellationRequested) return;
        try
        {
            var setup = ReadSetup();
            setup.Start();
            run = new();
            Settings.IsEnabled = Start.IsEnabled = Save.IsEnabled = false;
            Stop.IsEnabled = true;
            Status.Text = "Running · 10 s maximum on the board, then buffered data is read.";
            Source.Text = Names[(int)setup.Mode-1];
            Footer.Text = setup.Mode switch
            {
                <= Dual => "Save CSV for UART replay with a JSON decoder. Replay accepts up to 4,096 bytes without loss.",
                I2cTrace => "Save CSV to reopen in the I²C analyser. Export contains raw edges only.",
                _ => "Newest records first · last 160 shown. CSV includes all records from this run."
            };
            completed = false;
            capture = new(setup);
            RenderLog();
            long nextPaint = 0;
            await client.Run(setup, page =>
            {
                if (!IsVisible) throw new OperationCanceledException();
                capture.Append(page);
                if (Environment.TickCount64 < nextPaint) return;
                nextPaint = Environment.TickCount64+100;
                RenderLog();
                if (!page.Running && page.More) Status.Text = "Reading buffered data…";
            },run.Token,session);
            completed = true;
            Status.Text = run.IsCancellationRequested ? "Stopped · buffered data read." :
                capture.Drops > 0 ? "Incomplete · reduce input activity or sample rate." : "Complete";
        }
        catch (OperationCanceledException) { Status.Text = "Disconnected"; }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            if (run != null)
            {
                run.Dispose();
                run = null;
                Stop.IsEnabled = false;
                Settings.IsEnabled = Start.IsEnabled = true;
                Save.IsEnabled = capture?.Points.Count > 0 && (completed || capture.Mode > Dual) &&
                    (capture.Mode != I2cTrace || (completed && capture.Drops == 0));
                RenderLog(true);
            }
        }
    }

    private void RenderLog(bool done=false)
    {
        if (capture == null) return;
        var points = capture.Points;
        Counts.Text = $"{points.Count:N0} records   ·   {capture.Drops:N0} drops";
        PlotBox.IsVisible = capture.Mode == Adc;
        if (PlotBox.IsVisible)
            Plot.Update(points.TakeLast(512).Select(p => new SignalPoint(p.Tick/10000,p.Code)).ToArray());
        var lines = points.TakeLast(160).Reverse().Select(capture.Describe);
        string text = string.Join("\n",lines);
        if (done && completed && capture.Mode is I2cTrace or SpiTrace)
        {
            try
            {
                string decoded = capture.Decode();
                text = (decoded.Length == 0 ? "No complete transfer" : decoded) + "\n\nRaw edges · newest first\n" + text;
            }
            catch (FormatException ex) { text = ex.Message+"\n"+text; }
        }
        Events.Text = text.Length > 0 ? text : capture.Mode >= Dac ?
            "Output command · no physical readback" : "No samples";
    }

    private void StopClick(object? sender, RoutedEventArgs e) => run?.Cancel();

    private async void SaveClick(object? sender, RoutedEventArgs e)
    {
        if (capture == null || run != null) return;
        var saved = capture;
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                SuggestedFileName = $"{saved.Mode}.csv", DefaultExtension = "csv",
                FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
            });
            if (file == null) return;
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(saved.Export());
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
