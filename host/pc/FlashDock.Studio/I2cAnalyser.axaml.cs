using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlashDock.Core;

namespace FlashDock.Studio;

public partial class I2cAnalyser : UserControl
{
    private static readonly FilePickerFileType Csv = new("Logic samples") { Patterns = ["*.csv"] };
    private readonly Avalonia.Threading.DispatcherTimer playback = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private I2cSimulator bus = new();
    private I2cCapture? simulation, imported;
    private int scanStart = -1;
    private string fileLabel = "Open a logic CSV to begin.";
    private bool Simulated => SourceMode.SelectedIndex == 0;
    private I2cCapture? Active => Simulated ? simulation : imported;
    private int Clock => Speed.SelectedIndex == 0 ? 100 : 400;

    public I2cAnalyser()
    {
        InitializeComponent();
        AddressFilter.Items.Add("All addresses");
        for (int i = 0; i <= 127; i++) AddressFilter.Items.Add($"0x{i:X2}");
        Filter.SelectedIndex = 0;
        SourceMode.SelectedIndex = 0;
        LoadDemo();
        playback.Tick += (_,_) =>
        {
            if (Transfers.SelectedIndex + 1 >= Transfers.ItemCount) StopPlayback();
            else ShowTransfer(Transfers.SelectedIndex+1);
        };
        PropertyChanged += (_,args) =>
        {
            if (args.Property == IsVisibleProperty && !IsVisible) StopPlayback();
        };
    }

    private void ShowTransfer(int index)
    {
        Transfers.SelectedIndex = index;
        Transfers.ScrollIntoView(Transfers.Items[index]!);
    }

    private void ReplaySignals(object? sender, RoutedEventArgs e)
    {
        if (playback.IsEnabled) { StopPlayback(); return; }
        if (Simulated || Transfers.ItemCount == 0) return;
        ShowTransfer(0);
        PlaySignals.Content = "Stop replay";
        playback.Start();
    }

    private void StopPlayback()
    {
        playback.Stop();
        PlaySignals.Content = "Replay transfers";
    }

    private void Notice(string message, bool error = false)
    {
        Status.Foreground = error ? Brushes.Firebrick : Brushes.DarkSlateGray;
        Status.Text = message;
    }

    private void SourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Controller == null) return;
        Controller.IsVisible = ClearButton.IsVisible = Simulated;
        FileHelp.IsVisible = !Simulated;
        ScanFilter.IsVisible = Simulated && scanStart >= 0;
        AddressFilter.SelectedIndex = 0;
        SourceInfo.Text = Simulated ? "Offline · no board or pins in use" : fileLabel;
        Filter.SelectedIndex = 0;
        Refresh();
        Notice(Simulated ? "Virtual devices only. Click a device to fill in its address and register."
            : "Select a transfer to inspect raw bytes and ACK bits.");
    }

    private void Refresh()
    {
        StopPlayback();
        var all = Active?.Transfers ?? [];
        var shown = all.Where((t, i) => Filter.SelectedIndex switch
        {
            1 => t.Success, 2 => t.Read, 3 => t.Address >= 0 && !t.Read, 4 => !t.Success,
            5 => i >= scanStart && i < scanStart + I2cSimulator.ScanCount && t.Success, _ => true
        }).Where(t => AddressFilter.SelectedIndex <= 0 || t.Address == AddressFilter.SelectedIndex - 1).ToArray();
        Transfers.ItemsSource = shown;
        Export.IsEnabled = Active != null;
        PlaySignals.IsEnabled = !Simulated && shown.Length > 0;
        ExportLog.IsEnabled = shown.Length > 0;
        Summary.Text = Filter.SelectedIndex == 5 && AddressFilter.SelectedIndex == 0 ? $"{shown.Length} devices acknowledged out of {I2cSimulator.ScanCount} addresses"
            : $"{shown.Length} of {all.Count} transfers    ·    {all.Count(t => t.Success)} successful    ·    Issues {all.Count(t => !t.Success)}";
        if (shown.Length > 0)
        {
            Transfers.SelectedIndex = shown.Length - 1;
            Transfers.ScrollIntoView(shown[^1]);
        }
        ShowSelection();
    }

    private void FilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Transfers != null) Refresh();
    }

    private void SelectTransfer(object? sender, SelectionChangedEventArgs e) => ShowSelection();

    private void ShowSelection()
    {
        var row = Transfers.SelectedItem as I2cTransfer;
        Wave.Show(Active, row);
        Detail.Text = row == null ? "Select a transfer" :
            $"{(row.Restart ? "Repeated START" : "START")}   ·   {row.AddressHex} {row.Direction}   ·   {row.End}   ·   {row.DurationUs:0.###} µs";
        Wire.Text = row == null ? "" : row.Wire + (row.PartialBits > 0 ? $"   + {row.PartialBits} partial bits" : "");
    }

    private static int Hex(TextBox input, string name)
    {
        string text = input.Text?.Trim() ?? "";
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (text.Length is < 1 or > 2 || !byte.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            throw new FormatException($"Enter {name} as one or two hex digits.");
        return b;
    }

    private void Run(Func<I2cCapture> operation, bool scan = false)
    {
        if (!Simulated) return;
        try
        {
            simulation = operation();
            if (scan)
            {
                scanStart = simulation.Transfers.Count - I2cSimulator.ScanCount;
                ScanFilter.IsVisible = true;
            }
            AddressFilter.SelectedIndex = 0;
            Filter.SelectedIndex = scan ? 5 : 0;
            Refresh();
            var row = simulation.Transfers[^1];
            if (scan)
            {
                var addresses = simulation.Transfers.TakeLast(I2cSimulator.ScanCount).Where(t => t.Success).Select(t => t.AddressHex);
                Discovery.Text = "Found " + string.Join(" and ", addresses);
                Notice("Scanned 112 addresses. Choose All transfers to see unanswered probes.");
            }
            else
            {
                string message = $"{row.AddressHex} {row.Direction}   ·   {row.Result}   ·   {row.Hex}";
                if (row.Read && row.Address == 0x48 && Hex(Register, "register") == 0 && row.Bytes.Length >= 3)
                    message += $"   ·   {(short)(row.Bytes[1].Value * 256 + row.Bytes[2].Value) / 100m:0.00} °C";
                Notice(message, !row.Success);
            }
        }
        catch (FormatException ex) { Notice(ex.Message, true); }
    }

    private void Scan(object? sender, RoutedEventArgs e) => Run(() => bus.Scan(Clock), true);

    private void Read(object? sender, RoutedEventArgs e) => Run(() =>
    {
        if (Count.Value is not decimal n || n != decimal.Truncate(n) || n is < 1 or > 32)
            throw new FormatException("Read 1–32 whole bytes.");
        return bus.Read(Hex(TargetAddress, "address"), Hex(Register, "register"), (int)n, Clock);
    });

    private void Write(object? sender, RoutedEventArgs e) => Run(() =>
    {
        var tokens = (Payload.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is < 1 or > 32 || tokens.Any(t => t.Length != 2 || !t.All(char.IsAsciiHexDigit)))
            throw new FormatException("Write 1–32 hex bytes separated by spaces, e.g. 01 FF.");
        return bus.Write(Hex(TargetAddress, "address"), Hex(Register, "register"),
            Convert.FromHexString(string.Concat(tokens)), Clock);
    });

    private void Sensor(object? sender, RoutedEventArgs e) => SetSensor();

    private void SetSensor()
    {
        TargetAddress.Text = "48";
        Register.Text = "00";
        Count.Value = 2;
    }

    private void Memory(object? sender, RoutedEventArgs e)
    {
        TargetAddress.Text = "50";
        Register.Text = "00";
        Count.Value = 9;
    }

    private void Clear(object? sender, RoutedEventArgs e)
    {
        bus.Clear();
        AddressFilter.SelectedIndex = 0;
        scanStart = -1;
        ScanFilter.IsVisible = false;
        Filter.SelectedIndex = 0;
        simulation = null;
        Refresh();
        Notice("Log cleared. Simulated register values retained.");
    }

    private void ResetBus(object? sender, RoutedEventArgs e) => LoadDemo();

    private void LoadDemo()
    {
        bus = new();
        scanStart = -1;
        ScanFilter.IsVisible = false;
        SetSensor();
        Discovery.Text = "Scan 0x08–0x77 to find devices.";
        Payload.Text = "01";
        Run(() => bus.Read(0x48, 0, 2, Clock));
    }

    private async void OpenCsv(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Open I2C logic samples", FileTypeFilter = [Csv]
            });
            if (files.Count == 0) return;
            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            var bytes = new byte[I2cCapture.MaxFileBytes + 1];
            int length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false);
            if (length == bytes.Length) throw new FormatException("CSV exceeds 4 MiB.");
            imported = await Task.Run(() => I2cCapture.Parse(new UTF8Encoding(false, true).GetString(bytes, 0, length)));
            fileLabel = file.Name;
            SourceMode.SelectedIndex = 1;
            SourceInfo.Text = fileLabel;
            AddressFilter.SelectedIndex = 0;
            Filter.SelectedIndex = 0;
            Refresh();
            Notice($"Decoded {imported.Samples.Count} logic samples. Simulation is unchanged.");
        }
        catch (Exception ex) { Notice("Capture unchanged. " + ex.Message, true); }
    }

    private async void SaveCsv(object? sender, RoutedEventArgs e)
    {
        if (Active is not { } capture) return;
        var rows = sender == ExportLog ? Transfers.Items.Cast<I2cTransfer>().ToArray() : null;
        try
        {
            using var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = rows == null ? "Save I2C logic samples" : "Save I2C transfer log",
                SuggestedFileName = rows == null ? "i2c-signals.csv" : "i2c-log.csv",
                DefaultExtension = "csv", FileTypeChoices = [Csv]
            });
            if (file == null) return;
            var bytes = await Task.Run(() => Encoding.UTF8.GetBytes(rows == null ? capture.ToCsv() : I2cCapture.LogCsv(rows)));
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(bytes);
            }
            Notice((rows == null ? "Saved all signal samples to " : "Saved visible transfers to ") + file.Name);
        }
        catch (Exception ex) { Notice("Save failed. " + ex.Message, true); }
    }
}
