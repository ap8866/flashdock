using System.IO.Ports;
using FlashDock.Core;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using FlashDock.Studio.Serial;

namespace FlashDock.Studio;

public partial class DeviceManager : UserControl
{
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer paint = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private PortInfo[] available = [];
    private CancellationTokenSource? owner;
    private SerialConfig? active;
    private ReceiveWindow buffer = new();
    private bool scanning, closed, missing, connected;
    public ISerialBackend Backend { get; set; } = new SerialBackend();
    private Protocol? decoder;
    private bool shownArmed;
    internal Func<string, bool> Reserved { get; set; } = _ => false;
    internal Func<string> EditorText { get; set; } = () => "";
    internal event Action? StateChanged;
    internal string? OwnedPort => active?.Port.Name;
    internal bool Armed => buffer.Armed;
    internal string ConnectionLabel => active == null ? "Disconnected" :
        active.Port.Name + (connected ? " · Connected" : " · Opening") +
        (Armed ? " · AUTO" : "") + (Repeating ? " · REPEAT" : "") + (recording ? " · REC" : "");
    private bool Ready => owner is { IsCancellationRequested: false } && connected && !closed;

    public DeviceManager()
    {
        InitializeComponent();
        Baud.ItemsSource = new[] { 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600, 1000000 };
        Bits.ItemsSource = new[] { 7, 8 };
        Stops.ItemsSource = new[] { 1, 2 };
        ParityChoice.ItemsSource = new[] { Parity.None, Parity.Even, Parity.Odd };
        Flow.ItemsSource = new[] { "None", "RTS/CTS" };
        Defaults();
        poll.Tick += async (_, _) => await Refresh();
        paint.Tick += (_, _) => RenderBytes();
    }

    private void Defaults()
    {
        Baud.SelectedItem = 115200;
        Bits.SelectedItem = 8;
        ParityChoice.SelectedItem = Parity.None;
        Stops.SelectedItem = 1;
        Flow.SelectedIndex = 0;
    }

    private void DefaultsClick(object? sender, RoutedEventArgs e) => Defaults();
    private async void RefreshClick(object? sender, RoutedEventArgs e) => await Refresh();

    internal async void SetPageVisible(bool visible)
    {
        IsVisible = visible;
        if (visible)
        {
            poll.Start();
            RenderBytes(true);
            await Refresh();
        }
        else if (owner == null) poll.Stop();
    }

    internal void Shutdown()
    {
        closed = true;
        poll.Stop();
        paint.Stop();
        owner?.Cancel();
        buffer.SetArmed(false);
        buffer.StopPeriodic();
        // Writer flushes on its own thread, independent of the window dispatcher.
        (finishing ?? buffer.StopCaptureAsync()).GetAwaiter().GetResult();
    }

    private void Report(string message, bool error = false)
    {
        ConnectionStatus.Foreground = error ? Brushes.Firebrick : Brushes.DarkSlateGray;
        ConnectionStatus.Text = message;
    }

    private async Task Refresh()
    {
        if (scanning || closed) return;
        scanning = true;
        RefreshButton.IsEnabled = false;
        var before = owner;
        try
        {
            var ports = await Task.Run(Backend.Discover);
            if (closed || before != owner) return;
            if (active != null && !ports.Any(p => p.Name == active.Port.Name &&
                (p.InstanceId.Length == 0 || p.InstanceId == active.Port.InstanceId)))
            {
                missing = true;
                Stop();
            }
            if (!available.SequenceEqual(ports) || Ports.ItemsSource == null)
            {
                var old = Ports.SelectedItem as PortInfo;
                available = ports;
                Ports.ItemsSource = ports;
                Ports.SelectedItem = ports.FirstOrDefault(p => p == old);
                UpdateDetail();
                if (owner == null && old != null && Ports.SelectedItem == null)
                    Report("Selected device changed. Select a port again.", true);
            }
            if (owner == null && string.IsNullOrEmpty(ConnectionStatus.Text))
                Report("Disconnected. Ports refresh automatically. Nothing opens until you choose Connect.");
        }
        catch (Exception ex) { Report("Port scan failed. Refresh to retry. " + ex.Message, true); }
        finally
        {
            scanning = false;
            RefreshButton.IsEnabled = true;
        }
    }

    private void SelectedPortChanged(object? sender, SelectionChangedEventArgs e) => UpdateDetail();

    private void UpdateDetail()
    {
        if (owner != null) return;
        var port = Ports.SelectedItem as PortInfo;
        Toggle.IsEnabled = port != null;
        PortHelp.Text = port?.Label.Contains("JLink", StringComparison.OrdinalIgnoreCase) == true
            ? "J-Link exposes multiple ports. If the console stays silent, disconnect and try its other port."
            : "Both dev kits use 115200 baud, 8N1 and no flow control.";
        if (port == null)
            Detail.Text = available.Length == 0 ? "No ports found. Connect a debugger USB cable and refresh."
                : $"{available.Length} port(s) available. Select the Windows port for your device.";
        else
            Detail.Text = $"{port.Label}\n{port.Bus}   {port.Hardware}".TrimEnd();
        ToolTip.SetTip(Detail, port?.InstanceId is { Length: > 0 } id ? id : null);
    }

    private void Stop()
    {
        if (owner == null) return;
        Toggle.IsEnabled = false;
        Toggle.Content = "Disconnecting…";
        owner.Cancel();
        buffer.SetArmed(false);
        buffer.StopPeriodic();
        UpdateActions();
    }

    private async void ToggleClick(object? sender, RoutedEventArgs e)
    {
        if (owner != null) { Stop(); return; }
        if (closed || Ports.SelectedItem is not PortInfo port) return;
        if (Reserved(port.Name))
        {
            Report($"{port.Name} is in use by another channel. Choose a different port.", true);
            return;
        }
        var config = new SerialConfig(port, (int)Baud.SelectedItem!, (int)Bits.SelectedItem!,
            (Parity)ParityChoice.SelectedItem!, (StopBits)(int)Stops.SelectedItem!,
            Flow.SelectedIndex == 1 ? Handshake.RequestToSend : Handshake.None);
        using var session = new CancellationTokenSource();
        var incoming = new ReceiveWindow();
        if (decoder != null) incoming.Configure(decoder);
        owner = session;
        active = config;
        missing = connected = false;
        Settings.IsEnabled = Framing.IsVisible = false;
        Toggle.Content = "Cancel";
        Report("Opening " + port.Name + "…");
        UpdateActions();
        poll.Start();
        string? failure = null;
        void Opened() => Dispatcher.UIThread.Post(() =>
        {
            if (closed || owner != session || session.IsCancellationRequested) return;
            connected = true;
            buffer = incoming;
            GpioView = null;
            Instruments = null;
            BenchPanel.IsEnabled = true;
            BenchActions.IsVisible = MonitorOptions.IsVisible = false;
            MonitorRate.SelectedIndex = 0;
            BenchStatus.Text = "Identify sends a request on " + OwnedPort + ".";
            Pause.IsChecked = false;
            SessionLabel.Text = config.Summary;
            Toggle.Content = "Disconnect";
            UpdateActions();
            Report("Connected to " + port.Name + ". Listening for incoming bytes.");
            RenderBytes(true);
            paint.Start();
        });
        try
        {
            await Task.Run(() => Backend.Listen(config, incoming, Opened, session.Token));
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        catch (UnauthorizedAccessException) { failure = "Port busy or access denied. Close other serial terminals and retry."; }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            incoming.SetArmed(false);
            incoming.StopPeriodic();
            bool lost = missing || !session.IsCancellationRequested;
            session.Cancel();
            if (lost && recording && incoming.CaptureError == null)
                incoming.RecordError("Port disconnected during recording.");
            await FinishRecording();
            paint.Stop();
            if (!IsVisible) poll.Stop();
            owner = null;
            active = null;
            if (!closed)
            {
                if (connected)
                {
                    RenderBytes(true);
                    SessionLabel.Text = "Last session   ·   " + config.Summary;
                }
                Toggle.Content = "Connect";
                Settings.IsEnabled = Framing.IsVisible = true;
                UpdateDetail();
                UpdateActions();
                Report(!lost ? "Disconnected. Preview retained." :
                    $"{port.Name} {(connected ? "disconnected" : "could not open")}. " +
                    (missing ? "Device removed. Reconnect and select it again." : failure ?? "Connection ended."), lost);
            }
        }
    }

    private void UpdateActions()
    {
        BenchPanel.IsVisible = Ready && active is { Baud: 115200, Bits: 8, Parity: Parity.None, Stop: StopBits.One, Flow: Handshake.None } &&
            (active.Port.InstanceId.StartsWith(@"USB\VID_0483&PID_374E", StringComparison.OrdinalIgnoreCase) ||
             active.Port.InstanceId.StartsWith(@"USB\VID_1366&PID_1051&MI_02", StringComparison.OrdinalIgnoreCase));
        shownRepeat = Repeating;
        RepeatButton.IsEnabled = Ready && Instruments == null;
        RepeatButton.Content = shownRepeat ? "Stop repeat" : "Repeat";
        Interval.IsEnabled = !shownRepeat;
        if (!shownRepeat) RepeatHint.Text = "Repeats a copy of the message until stopped.";
        RecordButton.IsEnabled = Ready && !picking && finishing == null;
        CaptureType.IsEnabled = !recording && !picking && finishing == null;
        RecordButton.Content = recording ? "Stop" : "Record";
        RenderPresets();
        shownArmed = Armed;
        SendButton.IsEnabled = Ready && Instruments == null;
        SendButton.Content = Ready ? $"Send {OwnedPort}" : "Send";
        DisableReplies.IsVisible = shownArmed;
        Review.IsVisible = !shownArmed;
        Review.IsEnabled = Ready && Instruments == null && decoder?.Replies.Any() == true;
        ReviewTitle.Text = "Automatic replies on " + OwnedPort;
        RuleHint.Text = shownArmed ? $"ARMED on {OwnedPort} · continues when hidden or paused" :
            decoder?.Replies.Any() == true ? "Replies off. Connect and review before arming." :
            "Replies off. Add replyHex to a message to define a response.";
        RuleHint.Foreground = shownArmed ? Brushes.Firebrick : Brushes.DarkSlateGray;
        StateChanged?.Invoke();
    }

    private void SendModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Ending != null) Ending.IsEnabled = SendMode.SelectedIndex != 2;
    }

    private void SendClick(object? sender, RoutedEventArgs e)
    {
        if (!Ready) return;
        try
        {
            QueueManual(PayloadBytes());
        }
        catch (FormatException ex) { Report(ex.Message, true); }
    }

    private void QueueManual(byte[] bytes)
    {
        if (Instruments != null) return;
        if (!buffer.EnqueueManual(bytes)) Report("TX queue full. Nothing added.", true);
        else Report($"Queued {bytes.Length} bytes on {OwnedPort}. Check the terminal for completed writes.");
    }

    private void EnableClick(object? sender, RoutedEventArgs e)
    {
        Review.Flyout?.Hide();
        if (!Ready || Instruments != null || decoder?.Replies.Any() != true) return;
        buffer.SetArmed(true);
        UpdateActions();
        Report($"Automatic replies armed on {OwnedPort}.");
    }

    private void DisableClick(object? sender, RoutedEventArgs e)
    {
        buffer.SetArmed(false);
        UpdateActions();
        Report("Automatic replies off.");
    }

    private void DevKitClick(object? sender, RoutedEventArgs e) => Configure(DecoderExamples.Read("devkit.json"));
    private void Unload(object? sender, RoutedEventArgs e) => Configure(null);
    private void UseDraft(object? sender, RoutedEventArgs e) => Configure(EditorText());

    private async void LoadDecoder(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (TopLevel.GetTopLevel(this) is { } host &&
                await MainWindow.PickDecoder(host.StorageProvider) is { } json && !closed)
                Configure(json);
        }
        catch (Exception ex) { Report("Import failed. " + ex.Message, true); }
    }

    private void Configure(string? text)
    {
        buffer.SetArmed(false);
        UpdateActions();
        try
        {
            var next = text == null ? null : Protocol.Parse(text);
            if (owner != null && !Ready)
            {
                Report("Wait for the connection change before replacing the decoder.", true);
                return;
            }
            decoder = next;
            buffer.Configure(next);
            DecoderName.Text = next == null ? "No decoder loaded." : $"{next.Name} · {next.SizeLabel}";
            ReviewRules.Text = next == null ? "" : string.Join("\n\n", next.Replies);
            RemoveDecoder.IsVisible = next != null;
            Report(next == null ? "Decoder removed." : "Decoder applied to future bytes on this channel. Automatic replies off.");
            UpdateActions();
            RenderBytes(true);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Report("Decoder unchanged. Replies off. " + ex.Message, true);
        }
    }

    private void PauseChanged(object? sender, RoutedEventArgs e)
    {
        Display.IsEnabled = Pause.IsChecked != true;
        if (Display.IsEnabled) RenderBytes(true);
    }

    private void DisplayChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ConsoleView != null && Pause != null) RenderBytes(true);
    }

    private void ClearClick(object? sender, RoutedEventArgs e)
    {
        buffer.Clear();
        Pause.IsChecked = false;
        RenderBytes(true);
    }

    private void RenderBytes(bool force = false)
    {
        if (recording && buffer.CaptureError != null) _ = FinishRecording();
        if (shownArmed != Armed || shownRepeat != Repeating)
        {
            UpdateActions();
            Report("Scheduled output changed. Check the event log.", true);
        }
        if (!IsVisible || Pause.IsChecked == true || buffer.Read(force) is not { } view) return;
        var format = (ByteFormat)Display.SelectedIndex;
        ConsoleView.Text = StreamView.SelectedIndex == 1 ? view.Format(format) : view.Timeline(format);
        EventView.Text = view.Events;
        if (PlotPanel.IsVisible) UpdatePlot();
        EventLimit.Text = PlotPanel.IsVisible ? "" : view.Omitted == 0 ? "Latest 128 events" : $"{view.Omitted} older events omitted";
        RawScroll.ScrollToEnd();
        EventScroll.ScrollToEnd();
        var rolled = StreamView.SelectedIndex == 1 ? view.Total - view.Bytes.Length : view.OlderBytes;
        Counter.Text = $"RX {view.Total:N0} B  ·  TX {view.Sent:N0} B" + (rolled > 0 ? $" · {rolled:N0} older bytes omitted" : "") +
            (view.Errors > 0 ? $" · {view.Errors} errors ({view.LastError})" : "");
        Counter.Foreground = view.Errors == 0 ? Brushes.DarkSlateGray : Brushes.Firebrick;
    }
}
