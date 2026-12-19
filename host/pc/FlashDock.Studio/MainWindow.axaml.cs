using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FlashDock.Core;
using FlashDock.Studio.Serial;

namespace FlashDock.Studio;

public partial class MainWindow : Window
{
    private static readonly string[] Examples =
    [
        "A AA 01 07\nB 09 E6 55\nB AA 02 07 03 00 55\nA 09 E6 55",
        "A AA 01 07\nB AA 02 07\nA GAP\nB 03 00 55\nA 09 E6 55",
        "A AA 01 FF FF 9C 55\nB AA 01 07 09 E6 55"
    ];
    private Replay? current;
    private static readonly FilePickerFileType JsonType = new("JSON") { Patterns = ["*.json"] };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public MainWindow()
    {
        InitializeComponent();
        DevicesPage.EditorText = () => JsonEditor.Text ?? "";
        ToolsPage.BusRequested += OpenBus;
        ToolsPage.LabRequested += () =>
        {
            Navigate(Page.Stream, "lab");
            StreamHost.Content = lab ??= new SignalLab();
        };
        ToolsPage.I2cRequested += () => Navigate(Page.I2c);
        ToolsPage.DevicesRequested += () => Navigate(Page.Devices);
        DevicesPage.BadgeChanged += text =>
        {
            SerialBadge.Text = text;
            SerialBadge.IsVisible = busId == "" || text != "Disconnected";
        };
        Closed += (_, _) =>
        {
            observer?.Stop();
            lab?.Stop();
            foreach (var view in streams.Values) view.Shutdown();
            DevicesPage.Shutdown();
        };
        LoadExample();
        Navigate(Page.Tools);
    }

    private BleCapture? observer;
    private SignalLab? lab;
    private enum Page { Tools, Devices, Recording, Inspector, I2c, Stream }
    private readonly Dictionary<string,BusAnalyser> streams = [];
    private string busId = "";

    private void SelectBus(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        if (id == "advertising")
        {
            if (busId == id) return;
            Navigate(Page.Stream,id);
            StreamHost.Content = observer ??= new BleCapture();
        }
        else if (id == "signals") Navigate(Page.I2c);
        else if (busId != id) OpenBus(id);
    }

    private void OpenBus(string id)
    {
        Navigate(Page.Stream, id);
        if (!streams.TryGetValue(id, out var view))
        {
            view = new BusAnalyser();
            view.Setup(BusProfile.All.Single(p=>p.Id==id));
            streams.Add(id,view);
        }
        StreamHost.Content = view;
    }

    private void BusTabs(string id)
    {
        var tabs = id switch
        {
            "i2c" or "signals" => ("signals","Signals & registers","i2c","Live capture"),
            "ble" or "advertising" => ("ble","GATT values","advertising","Advertising sniffer"),
            "can" or "can-fd" => ("can","Classic CAN","can-fd","CAN FD"),
            "modbus-rtu" or "modbus-tcp" => ("modbus-rtu","RTU","modbus-tcp","TCP"),
            _ => ("","","","")
        };
        PrimaryBus.IsVisible = SecondaryBus.IsVisible = tabs.Item1.Length > 0;
        PrimaryBus.Tag = tabs.Item1;
        PrimaryBus.Content = tabs.Item2;
        SecondaryBus.Tag = tabs.Item3;
        SecondaryBus.Content = tabs.Item4;
        PrimaryBus.Classes.Set("selected",tabs.Item1 == id);
        SecondaryBus.Classes.Set("selected",tabs.Item3 == id);
    }

    private void LiveClick(object? sender, RoutedEventArgs e) => Navigate(Page.Devices);
    private void RecordingClick(object? sender, RoutedEventArgs e) => Navigate(Page.Recording);
    private void ProtocolClick(object? sender, RoutedEventArgs e) => Navigate(Page.Inspector);

    private void HomeClick(object? sender, RoutedEventArgs e) => Navigate(Page.Tools);

    private void Navigate(Page page, string id = "")
    {
        if (StreamHost.Content is BleCapture capture) capture.Stop();
        if (StreamHost.Content is SignalLab scope) scope.Stop();
        if (StreamHost.Content is BusAnalyser view) view.Stop();
        StreamHost.Content = null;
        StreamHost.IsVisible = page == Page.Stream;
        busId = page == Page.I2c ? "signals" : id;
        BusTabs(busId);
        bool home = page == Page.Tools, inspect = page == Page.Inspector, devices = page == Page.Devices;
        DevicesPage.SetPageVisible(devices);
        HomeTab.Classes.Set("selected", home);
        I2cPage.IsVisible = page == Page.I2c;
        BusHeading.IsVisible = busId != "";
        SerialBadge.IsVisible = busId == "" || SerialBadge.Text != "Disconnected";
        var title = busId == "advertising" ? "BLE" : busId == "lab" ? "Signal lab" : busId == "" ? "UART" : busId == "signals" ? "I²C" : BusProfile.All.Single(p=>p.Id == busId).Name;
        BusHeading.Text = "/  " + title;
        UartNav.IsVisible = !home && busId == "";
        LiveTab.Classes.Set("selected", devices);
        RecordingTab.Classes.Set("selected", page == Page.Recording);
        ProtocolTab.Classes.Set("selected", inspect);
        Title = "FlashDock Studio  •  " + (home ? "Tools" : busId == "lab" ? title : title + " analyser");
        ToolsPage.IsVisible = HomeHint.IsVisible = home;
        Workbench.IsVisible = Status.IsVisible = inspect || page == Page.Recording;
        Active.IsVisible = !inspect;
        Inspector.IsVisible = DraftActions.IsVisible = inspect;
        Analysis.IsVisible = ReplayActions.IsVisible = !inspect;
        if (inspect) ValidateDraft();
        else if (page == Page.Recording && current != null)
            Notice(JsonEditor.Text != current.Definition.Json || Trace.Text != current.Input
                ? "Unapplied changes. Results and exports still use the last replay."
                : "Local replay only. Block numbers mark decoding order. Export includes both directions.");
    }

    private void CheckDraft(object? sender, RoutedEventArgs e) => ValidateDraft();

    private void ValidateDraft()
    {
        Inspector.CheckDraft(JsonEditor.Text ?? "");
        SaveDraftButton.IsEnabled = Inspector.CheckedDraft != null;
        Notice("Check the byte layout here. In Live, choose Use editor draft to update a channel. In Recording, choose Apply to replay.");
    }

    private async void SaveDraft(object? sender, RoutedEventArgs e)
    {
        if (Inspector.CheckedDraft is { } draft && draft.Json == JsonEditor.Text)
            await Save("decoder.flashdock.json", () => draft.Json);
    }

    private void LoadExample()
    {
        current = null;
        Filter.SelectedIndex = Scenario.SelectedIndex = 0;
        JsonEditor.Text = DecoderExamples.Read();
        Trace.Text = Examples[0];
        ShowResult(Replay.Run(Protocol.Parse(JsonEditor.Text), Trace.Text));
    }

    private void Notice(string text, bool error = false)
    {
        Status.Foreground = error ? Brushes.Firebrick : Brushes.DarkSlateGray;
        Status.Text = text;
    }

    private void Reset(object? sender, RoutedEventArgs e)
    {
        LoadExample();
        if (Inspector.IsVisible) ValidateDraft();
    }

    private void ShowResult(Replay replay)
    {
        current = replay;
        Active.Text = $"Replay · {replay.Definition.Name} · {replay.Definition.SizeLabel}";
        RefreshRows();
        Notice(JsonEditor.Text == replay.Definition.Json
            ? "Local replay only. Block numbers mark decoding order. Export includes both directions."
            : "Replayed with the last applied decoder. The editor contains unapplied changes.");
    }

    private void RefreshRows()
    {
        if (current == null) return;
        var source = Filter.SelectedIndex switch { 1 => "A", 2 => "B", _ => null };
        var rows = current.Rows.Where(r => source == null || r.Source == source).ToArray();
        Events.ItemsSource = rows;
        Counts.Text = $"{rows.Sum(r => r.ByteCount)} bytes    ·    {rows.Count(r => r.Kind == "Frame")} frames    ·    {rows.Count(r => r.Kind == "Gap")} gaps";
    }

    private void FilterChanged(object? sender, SelectionChangedEventArgs e) => RefreshRows();

    private void ExampleChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (current == null || Scenario.SelectedIndex is < 0 or >= 3) return;
        Trace.Text = Examples[Scenario.SelectedIndex];
        Run(sender, e);
    }

    private void DraftChanged(object? sender, TextChangedEventArgs e)
    {
        if (current == null) return;
        if (Inspector.CheckedDraft?.Json == JsonEditor.Text) return;
        Inspector.InvalidateDraft();
        SaveDraftButton.IsEnabled = false;
        if (Inspector.IsVisible)
        {
            Notice("Check the draft before saving. UART replay is unchanged.");
            return;
        }
        if (JsonEditor.Text != current.Definition.Json)
            Notice("Decoder draft changed. Apply to validate. Save applied uses the last accepted decoder.");
    }

    private void InputChanged(object? sender, TextChangedEventArgs e)
    {
        if (current == null || Trace.Text == current.Input) return;
        if (Scenario.SelectedIndex is >= 0 and < 3 && Trace.Text != Examples[Scenario.SelectedIndex])
            Scenario.SelectedIndex = 3;
        Notice("Input changed. Replay to update the table and export.");
    }

    private async void LoadRecording(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Open UART recording (up to 4,096 data bytes)",
                FileTypeFilter = [new FilePickerFileType("Studio recording") { Patterns = ["*.csv", "*.bin"] }]
            });
            if (files.Count == 0) return;
            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            var data = new byte[TrafficRecorder.MaxFileBytes + 1];
            int length = await stream.ReadAtLeastAsync(data, data.Length, false);
            var input = TrafficRecorder.ReadTrace(file.Name, data.AsSpan(0, length));
            var result = Replay.Run(current!.Definition, input);
            Trace.Text = input;
            Scenario.SelectedIndex = 3;
            Filter.SelectedIndex = 0;
            ShowResult(result);
            Notice($"Loaded {file.Name} with {result.Definition.Name}. CSV uses A for RX and B for TX. Binary uses A. Live ports are unchanged.");
        }
        catch (Exception ex) { Notice("Recording unchanged. " + ex.Message, true); }
    }

    private async void Run(object? sender, RoutedEventArgs e) => await Evaluate(false);
    private async void Apply(object? sender, RoutedEventArgs e) => await Evaluate(true);

    private async Task Evaluate(bool apply)
    {
        if (current is not { } last || !IsEnabled) return;
        string input = Trace.Text ?? "", draft = JsonEditor.Text ?? "";
        IsEnabled = false;
        try
        {
            var result = await Task.Run(() => Replay.Run(apply ? Protocol.Parse(draft) : last.Definition, input));
            ShowResult(result);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            Notice("Previous results retained. " + ex.Message, true);
        }
        finally { IsEnabled = true; }
    }

    internal static async Task<string?> PickDecoder(IStorageProvider storage)
    {
        var selection = await storage.OpenFilePickerAsync(new()
        {
            Title = "Open a v1 decoder", FileTypeFilter = [JsonType], AllowMultiple = false
        });
        if (selection.Count == 0) return null;
        using var file = selection[0];
        await using var stream = await file.OpenReadAsync();
        var bytes = new byte[Protocol.MaxBytes + 1];
        int n = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false);
        if (n > Protocol.MaxBytes) throw new FormatException("Decoder exceeds 64 KiB.");
        return Utf8.GetString(bytes, 0, n).TrimStart('\uFEFF');
    }

    private async void Import(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (await PickDecoder(StorageProvider) is not { } json) return;
            JsonEditor.Text = json;
            if (Inspector.IsVisible) ValidateDraft();
            else Notice("Loaded into the editor. Choose Apply to replay to validate and run.");
        }
        catch (Exception ex) { Notice("Import failed. " + ex.Message, true); }
    }

    private async void SaveDefinition(object? sender, RoutedEventArgs e)
    {
        if (current is { } result) await Save("decoder.flashdock.json", () => result.Definition.Json);
    }

    private async void SaveReplay(object? sender, RoutedEventArgs e)
    {
        if (current is { } result) await Save("flashdock-replay.json", result.Export);
    }

    private async Task Save(string name, Func<string> contents)
    {
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                SuggestedFileName = name, FileTypeChoices = [JsonType], DefaultExtension = "json"
            });
            if (file == null) return;
            var bytes = await Task.Run(() => Utf8.GetBytes(contents()));
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await stream.WriteAsync(bytes);
            }
            Notice("Saved " + file.Name);
        }
        catch (Exception ex) { Notice("Save failed. " + ex.Message, true); }
    }
}
