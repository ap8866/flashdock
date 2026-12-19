using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FlashDock.Core;
using FlashDock.Studio.Serial;

namespace FlashDock.Studio;

public partial class BleCapture : UserControl
{
    private static readonly FilePickerFileType Format = new("FlashDock BLE") { Patterns = ["*.fdadv"] };
    private readonly ObservableCollection<BleAdvertisement> rows = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Stopwatch clock = new();
    private ObserverLink? link;
    private CancellationTokenSource? cancel;
    private Task? worker;
    private BleAdvertisement[]? replay;
    private string source = "";
    internal ISerialBackend Backend { get; set; } = new SerialBackend();

    public BleCapture()
    {
        InitializeComponent();
        Reports.ItemsSource = rows;
        timer.Tick += (_,_) => Tick();
    }

    private void Refresh(object? sender, RoutedEventArgs e)
    {
        try
        {
            Ports.ItemsSource = Backend.Discover().Where(p=>p.Bus=="USB").ToArray();
            Ports.SelectedIndex = -1;
            Status.Text = Ports.ItemCount==0 ? "No USB serial ports found." : "Select the observer DK port.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private void Busy(bool busy)
    {
        StartButton.IsEnabled = RefreshButton.IsEnabled = OpenFile.IsEnabled = Demo.IsEnabled =
            Ports.IsEnabled = Address.IsEnabled = !busy;
        SaveFile.IsEnabled = !busy && rows.Count>0;
        Detach.IsEnabled = busy;
    }

    private void Begin(string name)
    {
        source = name;
        rows.Clear();
        Fields.Text = "Waiting for a report.";
        Busy(true);
        clock.Restart();
        timer.Start();
    }

    private void Start(object? sender, RoutedEventArgs e)
    {
        if (Ports.SelectedItem is not PortInfo port) { Status.Text = "Refresh and select the observer USB port."; return; }
        if (worker is { IsCompleted:false }) { Status.Text = "Previous port is still closing."; return; }
        try
        {
            var session = new ObserverLink(Address.Text ?? "");
            var stop = new CancellationTokenSource();
            var backend = Backend;
            link = session;
            cancel = stop;
            worker = Task.Run(()=>session.Listen(backend,port,stop.Token));
            Begin("DK");
            Status.Text = "Waiting for the FlashDock observer banner…";
        }
        catch (FormatException ex) { Status.Text = ex.Message; }
    }

    private void Tick()
    {
        if (replay != null)
        {
            int budget = 128;
            while (rows.Count < replay.Length && budget-- > 0 &&
                unchecked(replay[rows.Count].TimeMs-replay[0].TimeMs)<=clock.ElapsedMilliseconds)
                Add(replay[rows.Count]);
            if (rows.Count==replay.Length) Stop();
            else Status.Text = $"{source}   •   {rows.Count} of {replay.Length} reports";
            return;
        }
        if (link == null) return;
        try
        {
            if (worker!.IsCompleted)
                throw new IOException(worker.Exception?.GetBaseException().Message ?? "Serial port closed.");
            link.Poll(Add);
            if (link.Finished || rows.Count==BleAdvertisement.Limit || clock.ElapsedMilliseconds>65000) Stop();
            else if (!link.Active && clock.ElapsedMilliseconds>5000)
                throw new IOException("No observer confirmation. Check the port and both DK images.");
            else if (link.Active) Status.Text = $"Live   •   {rows.Count} reports   •   {link.Drops} DK queue drops   •   {link.Invalid} rejected";
        }
        catch (Exception ex) { Stop(); Status.Text = ex.Message; }
    }

    private void Add(BleAdvertisement row)
    {
        if (rows.Count>=BleAdvertisement.Limit) return;
        rows.Add(row);
        if (rows.Count==1) Reports.SelectedIndex=0;
        if (Reports.SelectedIndex==rows.Count-2) Reports.SelectedIndex=rows.Count-1;
    }

    private void Selected(object? sender, SelectionChangedEventArgs e)
    {
        if (Reports.SelectedItem is BleAdvertisement row) Fields.Text = row.Fields;
    }

    private void Disconnect(object? sender, RoutedEventArgs e) => Stop();

    internal void Stop()
    {
        if (!timer.IsEnabled) return;
        timer.Stop();
        clock.Stop();
        if (cancel is { } stop)
        {
            stop.Cancel();
            _ = worker!.ContinueWith(task=>{ _ = task.Exception; stop.Dispose(); },TaskScheduler.Default);
        }
        Status.Text = $"{source} stopped   •   {rows.Count} reports" +
            (rows.Count==BleAdvertisement.Limit ? "   •   Capture limit reached" : "") +
            (link==null ? "" : $"   •   {link.Drops} DK queue drops   •   {link.Invalid} rejected");
        link = null;
        cancel = null;
        replay = null;
        Busy(false);
    }

    private void Simulate(object? sender, RoutedEventArgs e)
    {
        replay = Enumerable.Range(0,12).Select(i=>BleAdvertisement.Parse(
            $"FD1 ADV {1000+i*150} C0:00:00:00:00:01 1 {-50-i%5} 0 0201060A09466C617368446F636B05FFFFFF01{i:X2}")).ToArray();
        Begin("Synthetic demo");
    }

    private async void Open(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
            {
                Title="Open BLE recording", FileTypeFilter=[Format]
            });
            if (files.Count==0) return;
            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            var data = new byte[524289];
            int length = await stream.ReadAtLeastAsync(data,data.Length,false);
            string input = Encoding.ASCII.GetString(data,0,length);
            int header = input.IndexOf('\n');
            if (header<0 || input[..header].TrimEnd('\r') is not ("FDADV1 DEMO" or "FDADV1 DK"))
                throw new FormatException("Invalid BLE recording header.");
            var events = BleAdvertisement.Recording(input[(header+1)..]);
            if (!IsEffectivelyVisible || timer.IsEnabled) return;
            replay = events;
            Begin(input.StartsWith("FDADV1 DEMO",StringComparison.Ordinal) ? "Synthetic replay" : "DK replay");
        }
        catch (Exception ex) { Status.Text = "Recording unchanged. " + ex.Message; }
    }

    private async void Save(object? sender, RoutedEventArgs e)
    {
        string header = source.StartsWith("Synthetic",StringComparison.Ordinal) ? "FDADV1 DEMO" : "FDADV1 DK";
        var bytes = Encoding.ASCII.GetBytes(header+"\n"+string.Join("\n",rows.Select(r=>r.Wire)));
        try
        {
            using var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title="Save BLE recording", SuggestedFileName="advertising.fdadv",
                DefaultExtension="fdadv", FileTypeChoices=[Format]
            });
            if (file==null) return;
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await stream.WriteAsync(bytes);
            Status.Text = "Saved " + file.Name;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
