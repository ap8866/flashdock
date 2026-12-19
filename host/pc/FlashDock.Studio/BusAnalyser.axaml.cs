using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FlashDock.Core;
using FlashDock.Studio.Serial;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Text;

namespace FlashDock.Studio;

public sealed record PacketRow(BusEntry Entry, string Channel, byte[] Payload, string Description, ByteFormat Format)
{
    public long Time => Entry.TimeMs;
    public string Direction => Entry.Direction;
    public string Preview => SerialText.Render(Payload,Format).Replace('\n',' ');
}

public partial class BusAnalyser : UserControl
{
    private readonly ObservableCollection<PacketRow> rows = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly Stopwatch clock = new();
    private readonly PriorityQueue<(byte[] Bytes, IPEndPoint? Peer),long> pending = new();
    private BusProfile profile = null!;
    private Protocol definition = null!;
    private FrameReader reader = null!;
    private BusCodec codec = null!;
    private LocalFeed? feed;
    private BusRecording? recording;
    private BusPlayback? replay;
    private BusRecorder? recorder;
    private Task? flushing;
    private bool live, armed, paused, picking;
    private byte[] request = [];
    private int period, generation;
    private long next, rx, tx, invalid, lastTrigger, lastSend;
    private ushort transaction;
    private double playbackTime;
    private long lastTime;
    private static readonly FilePickerFileType LogType = new("FlashDock bus log") { Patterns = ["*.fdlog"] };
    private ByteFormat Format => Display.SelectedIndex switch
    {
        1 => ByteFormat.Ascii, 2 => ByteFormat.Decimal, 3 => ByteFormat.Binary, _ => ByteFormat.Hex
    };

    public BusAnalyser()
    {
        InitializeComponent();
        Rows.ItemsSource = rows;
        Display.SelectedIndex = 0;
        timer.Tick += Tick;
    }

    internal void Setup(BusProfile bus)
    {
        profile = bus;
        Info.Text = bus.Description;
        LabelA.Text = bus.FirstLabel;
        LabelB.Text = bus.SecondLabel;
        LabelC.Text = bus.ThirdLabel;
        Restore(null,new RoutedEventArgs());
        Editor.Text = bus.Example;
        definition = Protocol.Parse(Editor.Text,bus.Id);
        reader = new(definition);
        codec = Settings();
        Route.Text = codec.Summary;
        SettingsClick(null,new RoutedEventArgs());
        Update();
        Notice("Start live to monitor software packets. Review the JSON before arming any responses.");
    }

    private BusCodec Settings() => new(profile, new(FieldA.Text ?? "",FieldB.Text ?? "",FieldC.Text ?? ""));

    private void Restore(object? sender, RoutedEventArgs e)
    {
        FieldA.Text = profile.First;
        FieldB.Text = profile.Second;
        FieldC.Text = profile.Third;
        Request.Text = profile.Request;
        Period.Value = 750;
        Port.Value = 41400 + Array.IndexOf(BusProfile.All,profile);
    }

    private void Update()
    {
        bool playing = replay != null;
        bool busy = picking || flushing != null;
        RunButton.Content = live ? "Stop live" : playing ? "Stop replay" : "Start live";
        RunButton.IsEnabled = live || playing || !busy;
        Source.IsEnabled = Parameters.IsEnabled = Defaults.IsEnabled = !live && !playing && !busy;
        RecordButton.IsEnabled = live && !busy;
        RecordButton.Content = recorder == null ? "Record" : "Stop recording";
        OpenButton.IsEnabled = !live && !playing && !busy;
        ReplayButton.IsEnabled = !live && recording != null && !busy;
        ReplayButton.Content = playing ? (paused ? "Resume" : "Pause") : "Replay";
        Arm.IsVisible = !armed;
        Arm.IsEnabled = live && Editor.Text == definition.Json && definition.Replies.Any();
        Disarm.IsVisible = armed;
        ApplyButton.IsEnabled = !playing;
        Decoder.Text = definition.Name + (Editor.Text != definition.Json ? " · draft changed" : armed ? " · replies armed" : " · replies off");
        Decoder.Foreground = armed ? Brushes.Firebrick : Brushes.DarkSlateGray;
        State.Text = playing ? (paused ? "Paused" : "Replay") :
            live ? (recorder != null ? "● REC" : feed == null ? "Simulating" : "UDP live") + (armed ? " · ARMED" : "") :
            flushing != null ? "Saving…" : "Stopped";
        State.Foreground = armed || recorder != null ? Brushes.Firebrick : Brushes.DarkSlateGray;
        ReplyList.Text = string.Join("\n\n",definition.Replies);
        ArmInfo.Text = feed == null ? "Reply in the simulator only" : $"Send replies to local UDP senders on {profile.Name}";
    }

    private void Notice(string text, bool error = false)
    {
        Status.Text = text;
        Status.Foreground = error ? Brushes.Firebrick : Brushes.DarkSlateGray;
    }

    private void SourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Local == null) return;
        Local.IsVisible = !(Simulation.IsVisible = Source.SelectedIndex == 0);
    }

    private void SettingsClick(object? sender, RoutedEventArgs e) => ShowEditor(false);
    private void RulesClick(object? sender, RoutedEventArgs e) => ShowEditor(true);
    private void ShowEditor(bool show)
    {
        Rules.IsVisible = show;
        Options.IsVisible = !show;
        SettingsTab.Classes.Set("primary",!show);
        RulesTab.Classes.Set("primary",show);
    }

    private void DraftChanged(object? sender, TextChangedEventArgs e)
    {
        if (definition == null) return;
        if (Editor.Text != definition.Json && armed) DisarmClick(sender,e);
        Update();
    }

    private void Example(object? sender, RoutedEventArgs e) => Editor.Text = profile.Example;

    private void Apply(object? sender, RoutedEventArgs e)
    {
        if (replay != null) return;
        SetArmed(false);
        try
        {
            definition = Protocol.Parse(Editor.Text ?? "",profile.Id);
            reader = new(definition);
            Notice("Applied to future packets. Replies remain off.");
        }
        catch (Exception ex) { Notice("Previous definition retained. " + ex.Message,true); }
        Update();
    }

    private async void Import(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (await MainWindow.PickDecoder(TopLevel.GetTopLevel(this)!.StorageProvider) is { } text)
            {
                SetArmed(false);
                Editor.Text = text;
                Notice("Review your draft, then choose Apply JSON.");
            }
        }
        catch (Exception ex) { Notice(ex.Message,true); }
    }

    private async void SaveDefinition(object? sender, RoutedEventArgs e)
    {
        string json = definition.Json;
        try
        {
            using var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Save applied protocol", SuggestedFileName = profile.Id+".flashdock.json", DefaultExtension = "json"
            });
            if (file == null) return;
            await using var target = await file.OpenWriteAsync();
            if (target.CanSeek) target.SetLength(0);
            await target.WriteAsync(Encoding.UTF8.GetBytes(json));
            Notice("Saved applied JSON.");
        }
        catch (Exception ex) { Notice(ex.Message,true); }
    }

    private void SetArmed(bool value)
    {
        armed = value;
        reader.Reset();
        pending.Clear();
        lastTrigger = lastSend = -100;
        Arm.Flyout?.Hide();
        Update();
    }

    private void ArmClick(object? sender, RoutedEventArgs e)
    {
        if (!live || !Arm.IsEnabled || Editor.Text != definition.Json) return;
        SetArmed(true);
        Notice("Armed. Stop or disarm to cancel queued replies.");
    }

    private void DisarmClick(object? sender, RoutedEventArgs e)
    {
        SetArmed(false);
        Notice("Replies off. Queued responses cancelled.");
    }

    private static int Integer(NumericUpDown field, int min, int max)
    {
        if (field.Value is not decimal value || value != decimal.Truncate(value) || value < min || value > max)
            throw new FormatException($"Choose a whole number from {min} to {max}.");
        return (int)value;
    }

    private void ToggleLive(object? sender, RoutedEventArgs e)
    {
        if (live || replay != null) { Stop(); return; }
        if (picking || flushing != null) return;
        try
        {
            var nextCodec = Settings();
            if (Source.SelectedIndex == 0)
            {
                request = BusCodec.ParseHex(Request.Text ?? "");
                period = Integer(Period,100,60000);
                nextCodec.Encode(request,false);
            }
            else feed = new LocalFeed(Integer(Port,1024,65535));
            codec = nextCodec;
            generation++;
            live = true;
            transaction = codec.InitialTransaction;
            next = 0;
            Begin();
            Notice(feed == null ? "Simulating incoming requests. No hardware connection." :
                $"Listening only on 127.0.0.1 port {Port.Value}. One frame per datagram.");
        }
        catch (Exception ex) { Stop(); Notice(ex.Message,true); }
    }

    private void Begin()
    {
        ClearView();
        SetArmed(false);
        Route.Text = codec.Summary;
        clock.Restart();
        timer.Start();
    }

    internal void Stop()
    {
        generation++;
        timer.Stop();
        clock.Stop();
        feed?.Dispose();
        feed = null;
        replay = null;
        live = paused = false;
        SetArmed(false);
        if (recorder != null) _ = FinishRecording();
        else Notice("Stopped. Replies off. The last view is retained.");
    }

    internal void Shutdown()
    {
        Stop();
        flushing?.GetAwaiter().GetResult();
    }

    private void Tick(object? sender, EventArgs e)
    {
        long now = clock.ElapsedMilliseconds;
        try
        {
            if (replay != null)
            {
                if (paused) return;
                playbackTime += (now - lastTime) * (Speed.SelectedIndex switch { 0 => 0.25, 2 => 2, 3 => 5, _ => 1 });
                lastTime = now;
                foreach (var row in replay.Due(playbackTime)) Show(row,null);
                if (replay.Finished) { Stop(); Notice("Replay complete. No packets were sent."); }
            }
            else if (live)
            {
                if (feed != null) feed.Poll((data,peer) => Incoming(data,now,peer));
                else if (now >= next)
                {
                    next = now + period;
                    Incoming(codec.Encode(request,false,transaction++),now,null);
                }
                if (armed && now - lastSend >= 100 && pending.TryPeek(out var job,out long due) && due <= now)
                {
                    pending.Dequeue();
                    if (job.Peer != null) feed!.Reply(job.Bytes,job.Peer);
                    lastSend = now;
                    Show(new(now,"TX",Convert.ToHexString(job.Bytes)),null);
                }
                if (recorder?.Error != null) _ = FinishRecording();
            }
            UpdateCounts();
        }
        catch (Exception ex) { Stop(); Notice("Stream stopped. " + ex.Message,true); }
    }

    private void Incoming(byte[] data,long now,IPEndPoint? peer)
    {
        if (data.Length is < 1 or > 1514)
        {
            invalid++;
            Notice("Dropped empty or oversized datagram.",true);
            return;
        }
        Show(new(now,"RX",Convert.ToHexString(data)),peer);
    }

    private void Show(BusEntry row,IPEndPoint? peer)
    {
        if (live) recorder?.Add(row);
        if (row.Tx) tx++; else rx++;
        byte[] raw = row.Bytes;
        Analysis decoded;
        try { decoded = codec.Decode(raw,row.Tx); }
        catch (FormatException ex)
        {
            invalid++;
            Append(new(row,"Rejected",raw,ex.Message,Format));
            return;
        }
        var match = row.Tx ? null : reader.MatchPacket(decoded.Payload);
        string meaning = row.Tx ? "Response" : match == null ? "Unmatched" :
            match.Name + "   " + string.Join(" · ",match.Fields.Select(f => f.ToString()));
        Append(new(row,decoded.Route,decoded.Payload,meaning,Format));
        if (!live || !armed || match?.Reply == null) return;
        if (pending.Count >= 8 || row.TimeMs - lastTrigger < 100)
        {
            SetArmed(false);
            Notice("Reply rate or queue limit reached. Disarmed.",true);
            return;
        }
        try
        {
            var response = codec.Encode(match.Reply,true,decoded.Transaction);
            pending.Enqueue((response,peer),row.TimeMs+match.DelayMs);
            lastTrigger = row.TimeMs;
        }
        catch (FormatException ex) { SetArmed(false); Notice("Disarmed. " + ex.Message,true); }
    }

    private void Append(PacketRow row)
    {
        if (rows.Count >= 512) rows.RemoveAt(0);
        rows.Add(row);
        if (Follow.IsChecked == true)
        {
            Rows.SelectedIndex = rows.Count - 1;
            Rows.ScrollIntoView(row);
        }
    }

    private void ClearView()
    {
        rows.Clear();
        rx = tx = invalid = 0;
        UpdateCounts();
        Details();
    }

    private void UpdateCounts() => Counts.Text = $"RX {rx}   ·   TX {tx}   ·   Invalid {invalid}   ·   Last {rows.Count}";
    private void ClearClick(object? sender, RoutedEventArgs e) => ClearView();
    private void RowChanged(object? sender, SelectionChangedEventArgs e) => Details();

    private void Details()
    {
        var row = Rows.SelectedItem as PacketRow;
        Detail.Text = row == null ? "Select a packet to inspect its complete frame" :
            $"{row.Direction}   ·   {row.Channel}   ·   {row.Entry.Hex.Length/2} bytes   ·   {row.Description}";
        FullFrame.Text = row == null ? "" : SerialText.Render(row.Entry.Bytes,Format);
    }

    private void FormatChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (FullFrame == null) return;
        int selected = Rows.SelectedIndex;
        for (int i=0; i<rows.Count; i++) rows[i] = rows[i] with { Format = Format };
        Rows.SelectedIndex = selected;
        Details();
    }

    private async void RecordClick(object? sender, RoutedEventArgs e)
    {
        if (recorder != null) { await FinishRecording(); return; }
        if (!live || flushing != null || picking) return;
        int session = generation;
        picking = true;
        Update();
        try
        {
            using var file = await TopLevel.GetTopLevel(this)!.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Record software packets", SuggestedFileName = $"{profile.Id}-{DateTime.Now:yyyyMMdd-HHmmss}.fdlog",
                FileTypeChoices = [LogType], DefaultExtension = "fdlog"
            });
            if (file == null || session != generation) return;
            var target = await file.OpenWriteAsync();
            try
            {
                if (session != generation) { await target.DisposeAsync(); return; }
                if (target.CanSeek) target.SetLength(0);
                recorder = new(target,new(BusRecording.Format,profile.Id,codec.Settings,
                    feed == null ? "simulation" : "loopback", DateTimeOffset.UtcNow),clock.ElapsedMilliseconds);
            }
            catch { await target.DisposeAsync(); throw; }
            Notice("Recording to " + file.Name);
        }
        catch (Exception ex) { Notice(ex.Message,true); }
        finally { picking = false; Update(); }
    }

    private async Task FinishRecording()
    {
        if (recorder is not { } current) return;
        recorder = null;
        flushing = current.Finish();
        Update();
        await flushing;
        flushing = null;
        Notice(current.Error == null ? "Recording saved." : "Recording incomplete. " + current.Error,current.Error != null);
        Update();
    }

    private async void OpenRecording(object? sender, RoutedEventArgs e)
    {
        if (live || replay != null || picking) return;
        int session = generation;
        picking = true;
        Update();
        try
        {
            var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = "Open software recording", FileTypeFilter = [new FilePickerFileType("Software recordings") { Patterns = ["*.fdlog","*.csv"] }]
            });
            if (files.Count == 0) return;
            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            if (stream.CanSeek && stream.Length > BusRecording.Limit) throw new FormatException("Recording exceeds 32 MiB.");
            int capacity = stream.CanSeek ? (int)stream.Length : BusRecording.Limit;
            var bytes = new byte[capacity+1];
            int length = await stream.ReadAtLeastAsync(bytes,bytes.Length,false);
            if (length == bytes.Length) throw new FormatException("Recording exceeds 32 MiB.");
            bool csv = file.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            var parameters = csv ? Settings().Settings : null;
            var loaded = await Task.Run(() =>
            {
                string text = new UTF8Encoding(false,true).GetString(bytes,0,length);
                return parameters == null ? BusRecording.Parse(text,profile) : BusRecording.FromCsv(text,profile,parameters);
            });
            if (session != generation) return;
            recording = loaded;
            StartReplay();
        }
        catch (Exception ex) { Notice("Could not load recording. " + ex.Message,true); }
        finally { picking = false; Update(); }
    }

    private void StartReplay()
    {
        if (recording == null || live) return;
        codec = new(profile,recording.Header.Settings);
        replay = new(recording);
        lastTime = 0;
        playbackTime = 0;
        paused = false;
        Begin();
        Notice($"Offline replay · {recording.Header.Source} · {recording.Entries.Count} packets · replies disabled");
    }

    private void ReplayClick(object? sender, RoutedEventArgs e)
    {
        if (live || picking) return;
        if (replay == null) { StartReplay(); return; }
        paused = !paused;
        if (paused) clock.Stop(); else clock.Start();
        Update();
    }
}
