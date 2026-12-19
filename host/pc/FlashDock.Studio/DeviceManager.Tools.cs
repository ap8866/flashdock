using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlashDock.Studio.Serial;

namespace FlashDock.Studio;

public partial class DeviceManager
{
    internal bool Repeating => buffer.Repeating;
    private bool shownRepeat, recording, picking;
    private Task<string?>? finishing;
    private readonly Dictionary<string, byte[]> presets = new(StringComparer.OrdinalIgnoreCase);
    private SignalTrace[] traces = [];
    private static readonly FilePickerFileType PresetFormat = new("FlashDock presets") { Patterns = ["*.json"] };

    private byte[] PayloadBytes() =>
        SerialText.Encode(Payload.Text ?? "", SendMode.SelectedIndex, Ending.SelectedIndex);

    private void RepeatClick(object? sender, RoutedEventArgs e)
    {
        if (Repeating) buffer.StopPeriodic();
        else if (Ready && Instruments == null)
        {
            try
            {
                if (Interval.Value is not decimal period || period != decimal.Truncate(period))
                    throw new FormatException("Enter a whole number of milliseconds.");
                var bytes = PayloadBytes();
                buffer.StartPeriodic(bytes, (int)period);
                RepeatHint.Text = $"{bytes.Length} bytes every {period} ms on {OwnedPort}. Editing won't change this run.";
            }
            catch (FormatException ex) { Report(ex.Message, true); return; }
        }
        UpdateActions();
        Report(Repeating ? $"Periodic TX active on {OwnedPort}, including when paused or hidden." : "Periodic TX stopped.");
    }

    private void AddPresetClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var name = PresetName.Text?.Trim() ?? "";
            if (name.Length == 0 || name.Any(char.IsControl) || presets.ContainsKey(name) || presets.Count >= 16)
                throw new FormatException("Choose a unique name. Limit 16 presets per channel.");
            presets.Add(name, PayloadBytes());
            PresetName.Text = "";
            RenderPresets();
            Report("Added preset. Save set to reuse it after closing.");
        }
        catch (FormatException ex) { Report(ex.Message, true); }
    }

    private void RenderPresets()
    {
        PresetButtons.Children.Clear();
        foreach (var (name, data) in presets)
        {
            var row = new DockPanel();
            var remove = new Button { Content = "×", Margin = new(6,0,0,0) };
            DockPanel.SetDock(remove,Dock.Right);
            ToolTip.SetTip(remove,"Remove " + name);
            remove.Click += (_, _) => { presets.Remove(name); RenderPresets(); };
            var send = new Button { Content = "Send · " + name, IsEnabled = Ready && Instruments == null,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            ToolTip.SetTip(send, $"{OwnedPort} · " + SerialText.Render(data,ByteFormat.Hex));
            send.Click += (_, _) => { if (Ready) QueueManual(data); };
            row.Children.Add(remove);
            row.Children.Add(send);
            PresetButtons.Children.Add(row);
        }
    }

    private async void SavePresets(object? sender, RoutedEventArgs e)
    {
        if (presets.Count == 0) { Report("Add a preset first.",true); return; }
        try
        {
            var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            using var file = await storage.SaveFilePickerAsync(new()
            {
                SuggestedFileName = "messages.presets.json", FileTypeChoices = [PresetFormat]
            });
            if (file == null) return;
            var payload = presets.ToDictionary(k => k.Key, k => BitConverter.ToString(k.Value).Replace('-', ' '));
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await JsonSerializer.SerializeAsync(stream, payload, new JsonSerializerOptions { WriteIndented = true });
            Report("Preset set saved.");
        }
        catch (Exception ex) { Report("Could not save presets. " + ex.Message,true); }
    }

    private async void LoadPresets(object? sender, RoutedEventArgs e)
    {
        try
        {
            var selection = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Load named hex messages", FileTypeFilter = [PresetFormat], AllowMultiple = false
            });
            if (selection.Count == 0) return;
            using var file = selection[0];
            await using var stream = await file.OpenReadAsync();
            byte[] data = new byte[65537];
            int length = await stream.ReadAtLeastAsync(data,data.Length,false);
            if (length == data.Length) throw new FormatException("Preset file exceeds 64 KiB.");
            using var json = JsonDocument.Parse(data.AsMemory(0,length), new JsonDocumentOptions { AllowDuplicateProperties = false });
            Dictionary<string,byte[]> result = new(StringComparer.OrdinalIgnoreCase);
            foreach (var item in json.RootElement.EnumerateObject())
            {
                string key = item.Name.Trim();
                if (key.Length is 0 or > 24 || key.Any(char.IsControl) || result.Count >= 16)
                    throw new FormatException("Provide up to 16 names of 1–24 characters.");
                result.Add(key,SerialText.Encode(item.Value.GetString() ?? "",2,0));
            }
            if (result.Count == 0) throw new FormatException("Empty preset set.");
            presets.Clear();
            foreach (var item in result) presets.Add(item.Key,item.Value);
            RenderPresets();
            Report("Preset set loaded. Hover over a button to check its bytes before sending.");
        }
        catch (Exception ex) { Report("Invalid preset file. " + ex.Message,true); }
    }

    private async void RecordClick(object? sender, RoutedEventArgs e)
    {
        if (recording) { await FinishRecording(); return; }
        if (!Ready || picking || finishing != null) return;
        var session = owner;
        var format = (CaptureFormat)CaptureType.SelectedIndex;
        string ext = format == CaptureFormat.Csv ? "csv" : "bin";
        picking = true;
        RecordButton.IsEnabled = false;
        try
        {
            using var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Record " + OwnedPort, DefaultExtension = ext,
                SuggestedFileName = $"{OwnedPort}-{DateTime.Now:yyyyMMdd-HHmmss}.{ext}",
                FileTypeChoices = [new FilePickerFileType(ext.ToUpperInvariant()) { Patterns = ["*." + ext] }]
            });
            if (file == null || !Ready || owner != session) return;
            var stream = await file.OpenWriteAsync();
            try
            {
                if (!Ready || owner != session) { await stream.DisposeAsync(); return; }
                if (stream.CanSeek) stream.SetLength(0);
                buffer.StartCapture(stream,format);
            }
            catch { await stream.DisposeAsync(); throw; }
            recording = true;
            RecordingState.Text = "Recording · " + file.Name;
            RecordingState.Foreground = Brushes.DarkGreen;
            RecordingState.IsVisible = true;
        }
        catch (Exception ex) { Report("Recording failed. " + ex.Message,true); }
        finally { picking = false; UpdateActions(); }
    }

    private async Task FinishRecording()
    {
        if (finishing != null) { await finishing; return; }
        if (!recording) return;
        recording = false;
        finishing = buffer.StopCaptureAsync();
        UpdateActions();
        var error = await finishing;
        finishing = null;
        if (closed) return;
        RecordingState.Text = error ?? "Recording saved.";
        RecordingState.Foreground = error == null ? Brushes.DarkGreen : Brushes.Firebrick;
        UpdateActions();
    }

    private void AnalysisChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PlotPanel == null) return;
        PlotPanel.IsVisible = Signal.IsVisible = AnalysisMode.SelectedIndex == 1;
        LogPanel.IsVisible = !PlotPanel.IsVisible;
        RenderBytes(true);
    }

    private void UpdatePlot()
    {
        traces = buffer.Traces();
        var names = traces.Select(t => t.Label).ToArray();
        if (!Signal.Items.Cast<string>().SequenceEqual(names))
        {
            var old = Signal.SelectedItem as string;
            Signal.ItemsSource = names;
            Signal.SelectedIndex = names.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(names,old));
        }
        DrawSignal();
    }

    private void SignalChanged(object? sender, SelectionChangedEventArgs e) => DrawSignal();

    private void DrawSignal()
    {
        if (PlotScale == null) return;
        int i = Signal.SelectedIndex;
        SignalPoint[] points = i >= 0 && i < traces.Length ? traces[i].Samples : [];
        Graph.Update(points);
        PlotScale.Text = points.Length == 0 ? "Load a decoder with numeric fields and receive a matching frame."
            : $"Latest {points[^1].Value:G6}    ·    Min {points.Min(p=>p.Value):G6}    ·    Max {points.Max(p=>p.Value):G6}    ·    {points.Length} samples over {(points[^1].TimeMs-points[0].TimeMs)/1000d:0.###} s";
    }
}
