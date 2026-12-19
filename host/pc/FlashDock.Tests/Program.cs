using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FlashDock.Core;
using FlashDock.Studio;
using FlashDock.Studio.Serial;

int assertions = 0;
void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
    assertions++;
}

void Reject(Action action)
{
    try { action(); }
    catch (Exception ex) when (ex is FormatException or JsonException) { assertions++; return; }
    throw new Exception("Invalid input accepted.");
}

{
    var sine = new SignalModel(PeakToPeakV:3.3);
    var samples = sine.Capture();
    Check(samples.Codes[25]==4095 && samples.Codes[75]==0 && samples.MeasuredHz==1000,"DAC full scale and sampled frequency");
    Check(Math.Abs(samples.Rms - Math.Sqrt(1.65*1.65*1.5))<0.001,"Sine RMS with DC offset");
    Check((sine with { AdcBits=8 }).Capture().Codes[25]==255,"ADC resolution");
    Check((sine with { RateHz=2000 }).Capture().Warning.Length>0,"Nyquist warning");
    Check((sine with { Kind=SignalKind.DC }).Capture().MeasuredHz==null,"DC has no edges");
    Check((sine with { Kind=SignalKind.Triangle }).Capture().Codes[50]==4095,"triangle peak");
    Check((sine with { Kind=SignalKind.Sawtooth }).Capture().Codes[0]==0,"sawtooth start");
    Check((sine with { Kind=SignalKind.Square, DutyPercent=25 }).Capture().HighPercent==25,"square duty");
    var pwm = new SignalModel(SignalKind.PWM,DutyPercent:40,DeadTimeUs:50);
    var wave = pwm.Capture();
    Check(wave.HighPercent==35 && wave.MeasuredHz==1000,"PWM sampled duty and frequency");
    Check(wave.Codes.All(x=>x!=3) && wave.Codes.Count(x=>x==0)==40,"PWM gaps");
    Check(wave.Codes[4]==0 && wave.Codes[5]==1 && wave.Codes[40]==0 && wave.Codes[45]==2,"PWM boundaries");
    Check(pwm.Capture(123).Codes.Take(277).SequenceEqual(wave.Codes.Skip(123)),"continuous windows");
    Check((pwm with { DeadTimeUs=1 }).Capture().Warning.Length>0,"unresolved gaps");
    var gpio = new SignalModel(SignalKind.GPIO,Pattern:"81 04",RateHz:1000).Capture();
    Check(gpio.Codes.Take(3).SequenceEqual([129,4,129]) && gpio.Csv().Contains("0,1,0,0,0,0,0,0,1"),"GPIO ordering");
    var motor = new SignalModel(SignalKind.Encoder,RateHz:4000);
    Check(motor.Capture().Codes.Take(4).SequenceEqual([1,3,2,0]),"forward encoder");
    Check((motor with { Rpm=-600 }).Capture().Codes.Take(4).SequenceEqual([1,0,2,3]),"reverse encoder");
    Check((motor with { Kind=SignalKind.Hall,RateHz=6000 }).Capture().Codes.Take(6).SequenceEqual([1,5,4,6,2,3]),"Hall sequence");
    Check((motor with { Rpm=0 }).Capture().Codes.Distinct().Count()==1,"stopped rotor");
    Check(SignalModel.Parse(pwm.ToJson())==pwm && samples.Csv().Split('\n').Length==401,"preset and CSV");
    Reject(()=>SignalModel.Parse("""{"Mode":"unknown"}"""));
    Reject(()=>SignalModel.Parse("""{"Kind":"PWM","Kind":"GPIO"}"""));
    Reject(()=>SignalModel.Parse("""{"Pattern":null}"""));
    Reject(()=>(sine with { OffsetV=2 }).Capture());
    Reject(()=>(sine with { RateHz=0 }).Capture());
    Reject(()=>(sine with { Samples=4097 }).Capture());
    Reject(()=>(sine with { FrequencyHz=double.NaN }).Capture());
    Reject(()=>(pwm with { DeadTimeUs=400 }).Capture());
    Reject(()=>(pwm with { Pattern="GG" }).Capture());
    Check(wave.Edge(0,true)==5 && wave.Edge(0,false)==40 && wave.Edge(1,true)==45,"select PWM edges");
    Check(wave.Edge(0,true,5)==105 && wave.Edge(0,true,399)==-1,"edge search bounds");
    Reject(()=>wave.Edge(2,true));
    var drive = new SignalModel(SignalKind.MotorTester,CyclesPerRev:8,RateHz:4000,Samples:1600);
    var ramp = drive.Capture();
    Check(ramp.Speeds[0]==0 && ramp.Speeds[400]==300 && ramp.Speeds[600]==450,"limited acceleration");
    Check(ramp.Speeds[^1] is > 598 and < 600 && ramp.Warning=="","speed convergence");
    Check(ramp.Speeds.Zip(ramp.Speeds.Skip(1)).All(pair=>pair.Second-pair.First is >=0 and <=0.7500001),"bounded positive ramp");
    Check(ramp.Codes[400]==(1 | (1<<2)) && ramp.Codes.All(c=>(c>>2) is >=1 and <=6),"integrated position and hall codes");
    Check(drive.Capture(123).Codes.Take(1477).SequenceEqual(ramp.Codes.Skip(123)),"motor continuity");
    var reverse = (drive with { InitialRpm=300, Rpm=-300 }).Capture();
    Check(reverse.Speeds[400]==0 && Math.Abs(reverse.Speeds[^1]+300-150*Math.Exp(-20*0.24975))<1e-8,"motor reversal");
    Check(ramp.Csv().StartsWith("time_s,A,B,H1,H2,H3,rpm"),"motor CSV");
    Check((drive with { CyclesPerRev=200 }).Capture().Warning.Length>0,"motor undersampling");
    Reject(()=>(drive with { GainPerSec=0 }).Capture());
    Reject(()=>(drive with { AccelRpmPerSec=-1 }).Capture());
    const string steps = """
        [{"Name":"test","Signal":{"Kind":"MotorTester","CyclesPerRev":8,"RateHz":4000,"Samples":400},
        "StartSample":1200,"Metric":"FinalRpm","Min":598,"Max":600}]
        """;
    Check(SignalTests.Run(steps).Single().Passed,"sequence time offset");
    Check(!SignalTests.Run(steps.Replace("598","600")).Single().Passed,"out of range");
    Check(!SignalTests.Run(steps.Replace("4000","100")).Single().Passed,"warning fails test");
    Reject(()=>SignalTests.Run(steps.Replace("FinalRpm","MaxV")));
    Reject(()=>SignalTests.Run(steps.Replace("StartSample","Start")));
    Reject(()=>SignalTests.Run(steps.Replace("598","610")));
    Reject(()=>SignalTests.Run("[null]"));
    Reject(()=>SignalTests.Run("[]"));
    Reject(()=>SignalTests.Run(new string(' ',32769)));
}

var json = DecoderExamples.Read();
var model = Protocol.Parse(json);
foreach (var bad in new[]
{
    "{}", json.Replace("AA 01","?? 01"), json.Replace("AA 01","AA 02"),
    json.Replace("AA 01","AA ??"),json.Replace("AA 01","AA"),
    json.Replace("\"version\": 1", "\"version\": 2"),
    json.Replace("\"version\": 1", "\"version\": 1,\"ver\\u0073ion\":1"),
    json.Replace("\"offset\": 3", "\"offset\": 5"),
    json.Replace("\"scale\": 0.01", "\"scale\": 1e999"),
    json.Replace("\"unit\"", "\"send\""), new string(' ',65537)
}) Reject(() => Protocol.Parse(bad));
foreach (var trace in new[]{"A GG", "Z AA", "A", "B GAP 01", "A"+string.Concat(Enumerable.Repeat(" AA",4097)),
                            string.Concat(Enumerable.Repeat("A GAP\n",4097))})
    Reject(() => Replay.Run(model,trace));

foreach (var (type, expected) in new (string,decimal)[]
         {("i8",-2),("u8",254),("u16be",65279),("i16be",-257),("i16le",-2),("u16le",65534)})
{
    var definition = Protocol.Parse(json.Replace("i16be",type).Replace("0.01","1"));
    Check(Replay.Run(definition,"A AA 01 07 FE FF 55").Rows.Single().Fields.Single().Value == expected,type);
}

string Split(string source, string hex, int split)
{
    string[] parts = hex.Split(' ');
    return string.Join("\n", new[]{parts[..split],parts[split..]}.Where(x => x.Length > 0)
        .Select(x => source + " " + string.Join(" ", x)));
}

for (int i=0; i<=3; i++)
for (int j=0; j<=3; j++)
for (int k=0; k<=6; k++)
for (int l=0; l<=3; l++)
{
    string prefix = string.Join("\n", Split("A","AA 01 07",i), Split("B","09 E6 55",j),
        Split("B","AA 02 07 03 00 55",k));
    string suffix = Split("A","09 E6 55",l);
    foreach (bool gap in new[]{false,true})
    {
        var replay = Replay.Run(model,prefix + (gap ? "\nA GAP\n" : "\n") + suffix);
        var frames = replay.Rows.Where(r => r.Kind == "Frame").ToArray();
        Check(frames.Length == (gap ? 1 : 2) && frames[0].Source == "B" && frames[0].Fields[0].Value == 3 &&
              (gap || frames[1].Source == "A" && frames[1].Fields[0].Value == 25.34m),"direction isolation");
        Check(replay.Rows.Sum(r => r.ByteCount) == 15,"raw byte count");
    }
}
string block = "A" + string.Concat(Enumerable.Repeat(" 00",4096));
var watch = Stopwatch.StartNew();
var full = Replay.Run(model,block);
Console.WriteLine($"4096 unmatched bytes, one replay: {watch.Elapsed.TotalMilliseconds:F2} ms");
Check(string.Join(" ",full.Rows.Select(r=>r.Hex)) == block[2..],"unmatched bytes");
using (var export = JsonDocument.Parse(full.Export()))
{
    Check(export.RootElement.GetProperty("input").GetString() == block,"export input");
    Check(export.RootElement.GetProperty("definitionJson").GetString() == json,"export definition");
}

AppBuilder.Configure<App>().UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
var window = new MainWindow();
window.Show();
void Pump()
{
    var timer = Stopwatch.StartNew();
    do
    {
        Dispatcher.UIThread.RunJobs();
        if (timer.ElapsedMilliseconds > 5000) throw new TimeoutException("Replay stalled");
        Thread.Sleep(2);
    } while (!window.IsEnabled);
    Dispatcher.UIThread.RunJobs();
}
T Control<T>(string name) where T : Control => window.FindControl<T>(name)!;
void Click(string name, Window? target = null)
{
    var button = (target ?? window).GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content?.ToString() == name);
    button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump();
}
void Capture(int index)
{
    using var shot = window.CaptureRenderedFrame() ?? throw new Exception("Missing rendered page");
    if (args.Length > index) shot.Save(args[index], new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
}
Pump();
var home = Control<ToolLauncher>("ToolsPage");
var inspector = Control<DecoderInspector>("Inspector");
var layout = inspector.FindControl<ListBox>("LayoutRows")!;
var messages = inspector.FindControl<ComboBox>("Messages")!;
Check(home.IsVisible && !Control<Grid>("Workbench").IsVisible, "starts at launcher");
Capture(2);
var infoButtons = home.GetVisualDescendants().OfType<Button>().Where(b=>b.Content?.ToString()=="Info").ToArray();
Check(infoButtons.Length==10,"tool list help");
foreach(var info in infoButtons)
{
    var flyout = (Flyout)info.Flyout!;
    flyout.ShowAt(info);
    Pump();
    Check(flyout.IsOpen && ((StackPanel)flyout.Content!).Children.OfType<TextBlock>().Last().Text?.Length>20, "tool popup content");
    flyout.Hide();
}
Click("Open lab");
{
    var scope = (SignalLab)Control<ContentControl>("StreamHost").Content!;
    var source = scope.FindControl<ComboBox>("SourceKind")!;
    var feedback = scope.FindControl<TextBlock>("Feedback")!;
    Capture(16);
    foreach (var kind in Enum.GetValues<SignalKind>())
    {
        source.SelectedIndex=(int)kind;
        Click("Single");
        Check(feedback.Text!.StartsWith("Paused"),"scope "+kind);
    }
    Capture(18);
    Click("Test sequence");
    Click("Run tests");
    Check(feedback.Text!.StartsWith("2 of 2"),"sequence example");
    Capture(19);
    Click("Inspect trace");
    Check(source.SelectedIndex==(int)SignalKind.MotorTester,"inspect result");
    Click("Test sequence");
    var script = scope.FindControl<TextBox>("Script")!;
    script.Text = script.Text!.Replace("34.9","35.1");
    Click("Run tests");
    Check(feedback.Text!.StartsWith("1 of 2"),"failed sequence step");
    Click("Inspect trace");
    Check(source.SelectedIndex==(int)SignalKind.PWM && feedback.Text!.StartsWith("FAIL"),"inspect first failure");
    Click("Trigger once");
    var plot = scope.FindControl<ScopeTrace>("Trace")!;
    Check(plot.First==5,"trigger marker");
    void Mark(double frac)
    {
        var pt = plot.TranslatePoint(new Point(46+frac*(plot.Bounds.Width-74),plot.Bounds.Height/2),window)!.Value;
        window.MouseDown(pt,Avalonia.Input.MouseButton.Left);
        window.MouseUp(pt,Avalonia.Input.MouseButton.Left);
        Pump();
    }
    Mark(0.25);
    Check(plot.Second==100 && scope.FindControl<TextBlock>("Timing")!.Text!.Contains("950 µs"),"pointer timing");
    Click("Clear cursors");
    Check(plot.First==null && plot.Second==null,"clear markers");
    scope.FindControl<ComboBox>("Slope")!.SelectedIndex=1;
    scope.FindControl<ComboBox>("Channel")!.SelectedIndex=1;
    Click("Trigger once");
    Check(plot.First==100,"inverse falling trigger");
    Mark(0.5);
    window.Width=930;
    window.Height=620;
    Pump();
    Capture(17);
    source.SelectedIndex=(int)SignalKind.GPIO;
    scope.FindControl<TextBox>("Bytes")!.Text="00";
    Click("Trigger once");
    Check(feedback.Text!.Contains("No matching edge"),"trigger timeout");
    scope.FindControl<TextBox>("Bytes")!.Text="00 01";
    scope.FindControl<TextBox>("Frequency")!.Text="20";
    scope.FindControl<ComboBox>("Slope")!.SelectedIndex=0;
    Click("Trigger once");
    Check(feedback.Text!.Contains("sample 1000") && plot.First==100,"later trigger with pretrigger");
    source.SelectedIndex=(int)SignalKind.PWM;
    scope.FindControl<TextBox>("DeadTime")!.Text="500";
    Click("Single");
    Check(feedback.Text!.Contains("Dead time"),"invalid dead time");
    Click("Reset source");
    Click("JSON preset");
    var preset=scope.FindControl<TextBox>("Preset")!;
    preset.Text="invalid";
    Click("Apply preset");
    Check(preset.IsEffectivelyVisible,"allow preset correction");
    preset.Text=new SignalModel(SignalKind.Encoder).ToJson();
    Click("Apply preset");
    Check(source.SelectedIndex==(int)SignalKind.Encoder,"preset applied");
    var details = scope.FindControl<TextBlock>("Details")!;
    var initialDetails = details.Text;
    Click("Run");
    WaitStream(()=>details.Text != initialDetails,"scrolling scope");
    Click("Tools");
    Click("Open lab");
    Check(scope.FindControl<Button>("RunButton")!.Content?.ToString()=="Run","stop on navigation");
    Click("Tools");
    window.Width=1230;
    window.Height=820;
    Pump();
}
// Each profile uses the same packet decoder for live RX and replay.
void WaitStream(Func<bool> ready,string why)
{
    var since=Stopwatch.StartNew();
    while(!ready() && since.ElapsedMilliseconds<2500)
    {
        using var step=new CancellationTokenSource(30);
        Dispatcher.UIThread.MainLoop(step.Token);
    }
    Check(ready(),why);
}
{
    const string line = "FD1 ADV 42 C0:00:00:00:00:01 1 -58 0 02010603094142";
    var adv = BleAdvertisement.Parse(line);
    Check(adv.Fields.Contains("AB") && adv.Fields.Contains("Flags") && adv.Event=="ADV_IND","BLE AD fields");
    Check(BleAdvertisement.Parse(line+"FF").Fields.Contains("Truncated"),"retain truncated AD data");
    Check(BleAdvertisement.Parse(line.Replace("02010603094142","-")).Hex=="","empty ADV");
    Reject(()=>BleAdvertisement.Target("invalid"));
    Reject(()=>BleAdvertisement.Parse(line+"1"));
    Reject(()=>BleAdvertisement.Parse(line.Replace("-58","128")));
    Reject(()=>BleAdvertisement.Parse(line.Replace("02010603094142",new string('F',64))));
    Reject(()=>BleAdvertisement.Recording(line+"\n"+line.Replace("42 C","41 C")));
    Reject(()=>BleAdvertisement.Recording(line+"\n"+line.Replace("C0:","C1:")));
    Check(BleAdvertisement.Recording(line.Replace("42 C","4294967294 C")+"\n"+line).Length==2,"BLE clock wrap");
    Click("Open BLE");
    Click("Advertising sniffer");
    var sniffer=(BleCapture)Control<ContentControl>("StreamHost").Content!;
    var fake=new SimulatedSerial();
    sniffer.Backend=fake;
    var reports=sniffer.FindControl<ListBox>("Reports")!;
    Click("Demo");
    WaitStream(()=>reports.ItemCount==12,"BLE demo replay");
    Check(fake.Calls==0 && sniffer.FindControl<TextBlock>("Fields")!.Text!.Contains("FlashDock"),"BLE demo offline");
    Capture(20);
    Click("Refresh");
    sniffer.FindControl<ComboBox>("Ports")!.SelectedIndex=0;
    Click("Capture 60 s");
    Check(fake.Calls==0,"BLE address required");
    sniffer.FindControl<TextBox>("Address")!.Text="c0:00:00:00:00:01";
    Click("Capture 60 s");
    WaitStream(()=>fake.Buffer!=null,"USB observer attached");
    Check(fake.Writes.IsEmpty && fake.OpenConfig?.Baud==115200,"no TX before observer banner");
    fake.Buffer!.Append("FD1 RE"u8);
    fake.Buffer.Append("ADY\r\nFD1 READY\n"u8);
    WaitStream(()=>fake.Writes.Count>0,"observer requested");
    Check(fake.Writes.Count==1 && fake.Writes.Single().SequenceEqual("FD1 C0:00:00:00:00:01\n"u8.ToArray()),"single address request");
    fake.Buffer.Append("FD1 ACTIVE C0:00:00:00:00:01 2\nFD1 ADV malformed\nFD1 ADV 1 C1:00:00:00:00:01 0 -41 0 -\nFD1 AD"u8);
    fake.Buffer.Append("V 42 C0:00:00:00:00:01 1 -58 0 02010603094142\r\n"u8);
    WaitStream(()=>reports.ItemCount==1,"fragmented ADV");
    Check(reports.Items[0] is BleAdvertisement a && a==adv &&
        sniffer.FindControl<TextBlock>("Status")!.Text!.Contains("2 rejected"),"BLE filtering and recovery");
    fake.Buffer.Append("FD1 READY\n"u8);
    WaitStream(()=>fake.OpenConfig==null,"observer lease complete");
    Check(fake.Writes.Count==1,"no automatic restart");
    Click("Capture 60 s");
    WaitStream(()=>fake.OpenConfig!=null,"observer reopen");
    Click("GATT values");
    WaitStream(()=>fake.OpenConfig==null,"navigation releases observer");
    Click("Tools");
}
foreach(var profile in BusProfile.All)
{
    var options=new BusSettings(profile.First,profile.Second,profile.Third);
    Reject(()=>new BusCodec(profile,options with { First="bad-value" }));
    var codec=new BusCodec(profile,options);
    var payload=BusCodec.ParseHex(profile.Request);
    byte[] wire=codec.Encode(payload,false,19);
    var parsed=codec.Decode(wire,false);
    Check(parsed.Payload.SequenceEqual(payload),profile.Id+" request framing");
    var rule=Protocol.Parse(profile.Example,profile.Id);
    Reject(()=>Protocol.Parse(profile.Example));
    var packetReader=new FrameReader(rule);
    Check(packetReader.MatchPacket(payload.AsSpan(1))==null && packetReader.MatchPacket([0,..payload])==null,"match whole packet only");
    var reply=packetReader.MatchPacket(payload)!.Reply!;
    byte[] answer=codec.Encode(reply,true,parsed.Transaction);
    Check(codec.Decode(answer,true).Payload.SequenceEqual(reply),"reply envelope");
    var sampleText=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"examples","streams",profile.Id+".csv"));
    var fixture=BusRecording.FromCsv(sampleText,profile,options);
    Check(fixture.Entries[0].Bytes.SequenceEqual(codec.Encode(payload,false,codec.InitialTransaction)) &&
        fixture.Entries[1].Bytes.SequenceEqual(codec.Encode(reply,true,codec.InitialTransaction)),profile.Id+" independent frame vectors");
    if(profile.Id=="modbus-tcp") Check(answer[1]==19 && answer[5]==5,"MBAP transaction and length");
    if(profile.Id=="lin") Check(wire[0]==0x92,"LIN PID parity");
    if(profile.Id is "lin" or "modbus-rtu" or "can" or "ethernet" or "i2c" or "modbus-tcp")
    {
        byte[] badFrame=wire.ToArray();
        badFrame[profile.Id is "lin" or "modbus-rtu" ? badFrame.Length-1 : profile.Id == "modbus-tcp" ? 3 : 0] ^= 1;
        Reject(()=>codec.Decode(badFrame,false));
    }
    var header=new BusHeader(BusRecording.Format,profile.Id,options,"simulation",DateTimeOffset.UtcNow);
    var path=new MemoryStream();
    var brokenWriter = new BusRecorder(new MemoryStream([],false),header,0);
    brokenWriter.Finish().GetAwaiter().GetResult();
    Check(brokenWriter.Error != null,"surface recording failure");
    var writer=new BusRecorder(path,header,500);
    writer.Add(new(550,"RX",Convert.ToHexString(wire)));
    writer.Add(new(650,"TX",Convert.ToHexString(answer)));
    writer.Finish().GetAwaiter().GetResult();
    string log=System.Text.Encoding.UTF8.GetString(path.ToArray());
    var recording=BusRecording.Parse(log,profile);
    Check(writer.Error==null && recording.Entries.Count==2 && recording.Entries[1].Tx,"stream recording round trip");
    var cursor=new BusPlayback(recording);
    Check(cursor.Due(0).Single().Bytes.SequenceEqual(wire) && !cursor.Due(99).Any() &&
        cursor.Due(100).Single().Bytes.SequenceEqual(answer) && cursor.Finished,"replay ordering");
    Reject(()=>BusRecording.Parse(log.Replace("\"timeMs\":150","\"timeMs\":10"),profile));
    Reject(()=>BusRecording.Parse(log.Replace("\"direction\":\"TX\"","\"direction\":\"SEND\""),profile));
    Reject(()=>BusRecording.Parse(log,BusProfile.All.First(b=>b!=profile)));

    string launcher=profile.Id switch {"can-fd"=>"CAN","modbus-tcp" or "modbus-rtu"=>"Modbus",_=>profile.Name};
    Click("Open "+launcher);
    if(profile.Id=="i2c") Click("Live capture");
    if(profile.Id=="can-fd") Click("CAN FD");
    if(profile.Id=="modbus-tcp") Click("TCP");
    var studio=(BusAnalyser)Control<ContentControl>("StreamHost").Content!;
    T Find<T>(string name) where T:Control => studio.FindControl<T>(name)!;
    var packets=Find<ListBox>("Rows");
    Find<NumericUpDown>("Period").Value=250;
    Click("Start live");
    WaitStream(()=>packets.ItemCount>0,profile.Id+" stream "+Find<TextBlock>("Status").Text);
    Check(packets.Items[0] is PacketRow { Direction:"RX" } firstPacket && firstPacket.Description.Contains(profile.Meaning),"decoded RX");
    Check(packets.Items.Cast<PacketRow>().All(row=>row.Direction=="RX"),"no TX by default");
    var reviewStream=Find<Button>("Arm");
    reviewStream.Flyout!.ShowAt(reviewStream);
    Pump();
    Find<Button>("Confirm").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    WaitStream(()=>packets.Items.Cast<PacketRow>().Any(row=>row.Direction=="TX"),profile.Id+" armed TX");
    if(profile.Id=="can")
    {
        Capture(13);
        window.Width=930;
        window.Height=620;
        Pump();
        Capture(14);
        Click("JSON protocol");
        Capture(15);
        window.Width=1230;
        window.Height=820;
        Click("Parameters");
    }
    Click("Disarm replies");
    Click("Stop live");
    var csv=BusRecording.FromCsv($"time_ms,direction,hex\n0,RX,{Convert.ToHexString(wire)}\n100,TX,{BitConverter.ToString(answer).Replace('-',' ')}",profile,options);
    Check(csv.Entries[1].Bytes.SequenceEqual(answer),"external CSV "+profile.Id);
    Reject(()=>BusRecording.FromCsv("time_ms,direction,hex\n0,RX,GG",profile,options));
    using var peer=new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,0));
    int port;
    using (var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,0)))
        port=((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
    Find<ComboBox>("Source").SelectedIndex=1;
    Find<NumericUpDown>("Port").Value=port;
    Click("Start live");
    var endpoint=new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,port);
    peer.Send(wire,wire.Length,endpoint);
    WaitStream(()=>packets.ItemCount==1,profile.Id+" UDP RX");
    Check(peer.Available==0 && packets.Items[0] is PacketRow { Direction:"RX" },"UDP passive start");
    void EnableAuto()
    {
        reviewStream.Flyout!.ShowAt(reviewStream);
        Pump();
        Find<Button>("Confirm").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }
    EnableAuto();
    peer.Send(wire,wire.Length,endpoint);
    WaitStream(()=>peer.Available>0,profile.Id+" UDP response");
    System.Net.IPEndPoint? remote=null;
    var received=peer.Receive(ref remote);
    Check(received.SequenceEqual(answer) && remote!.Port==port,profile.Id+" exact UDP envelope");
    Click("Disarm replies");
    if (profile.Id=="spi")
    {
        Click("JSON protocol");
        Find<TextBox>("Editor").Text=profile.Example.Replace("100", "600");
        Click("Apply JSON");
        EnableAuto();
        int oldCount=packets.ItemCount;
        peer.Send(wire,wire.Length,endpoint);
        WaitStream(()=>packets.ItemCount>oldCount,"delayed packet received");
        Click("Tools");
        using var delay=new CancellationTokenSource(750);
        Dispatcher.UIThread.MainLoop(delay.Token);
        Check(peer.Available==0 && !Find<Button>("Arm").IsEnabled, "switch tool cancels delayed output");
        Click("Open SPI");
        Click("Parameters");
    }
    else Click("Stop live");
    Find<ComboBox>("Source").SelectedIndex=0;
    Click("JSON protocol");
    Find<TextBox>("Editor").Text="{}";
    Click("Apply JSON");
    Check(Find<TextBlock>("Status").Text!.Contains("retained"),"invalid draft rejected");
    Click("Example");
    Click("Apply JSON");
    Click("Parameters");
    Click("Tools");
}
Check(BusCodec.Crc(Convert.FromHexString("01030000000A"))==0xCDC5,"Modbus CRC vector");
// Independent raw logic vector. Address 0x48 write, address ACK, STOP.
const string addressCapture = """
time_us,scl,sda
0,1,1
1,1,0
2,0,0
3,0,1
4,1,1
5,0,1
6,0,0
7,1,0
8,0,0
9,1,0
10,0,0
11,0,1
12,1,1
13,0,1
14,0,0
15,1,0
16,0,0
17,1,0
18,0,0
19,1,0
20,0,0
21,1,0
22,0,0
23,1,0
24,0,0
25,1,0
26,1,1
""";
var rawBus = I2cCapture.Parse(addressCapture);
{
    InstrumentSetup[] configs = [
        new(InstrumentMode.UartA,1,1,0,[]), new(InstrumentMode.UartB,1,2,0,[]),
        new(InstrumentMode.Dual,2,1,0,[]), new(InstrumentMode.I2cTrace,0,0,0,[]),
        new(InstrumentMode.SpiTrace,3,0,0,[]), new(InstrumentMode.Adc,0,0,1000,[]),
        new(InstrumentMode.I2cMaster,0x48,2,10,[0]), new(InstrumentMode.SpiMaster,2,0,25,[0x9F]),
        new(InstrumentMode.I2cSensor,0x48,0,0,[9,0xE6]), new(InstrumentMode.SpiSensor,0,0,0,[0xAA,0x55]),
        new(InstrumentMode.Dac,1,0,100,[255,15]), new(InstrumentMode.Pwm,0,50,10000,[])
    ];
    for (int i=0; i<configs.Length; i++)
    {
        var config = configs[i];
        Check(config.Start() is [1,var id,..] && id == i+1, "instrument command "+config.Mode);
        Reject(() => (config with { Payload=new byte[17] }).Start());
    }
    Reject(() => (configs[5] with {Rate=1001}).Start());
    Reject(() => (configs[6] with {Parameter=120}).Start());
    Reject(() => (configs[7] with {Parameter=4}).Start());
    Reject(() => (configs[10] with {Payload=[0,16]}).Start());
    Reject(() => (configs[11] with {Option=100}).Start());
    Check(configs[11].Start().SequenceEqual(new byte[]{1,12,0,50,16,39}),"PWM little endian");
    var uartLog = new InstrumentLog(configs[2]);
    uartLog.Append(InstrumentPage.Parse([0,3,1,0,0,0,0,0, 0x78,0x56,0x34,0,1,0xA5, 0x79,0x56,0x34,0,2,0xFF]));
    Check(uartLog.Points[0].Tick == 0x345678 && TrafficRecorder.ReadTrace("tap.csv",
        System.Text.Encoding.UTF8.GetBytes(uartLog.Export()))=="A A5\nB FF\n","UART tap replay");
    uartLog.Append(InstrumentPage.Parse([0,3,0,0,1,0,0,0]));
    Reject(() => TrafficRecorder.ReadTrace("tap.csv",System.Text.Encoding.UTF8.GetBytes(uartLog.Export())));
    foreach (byte[] badPage in new byte[][]{[],[0,0,0,0,0,0,0,0,0],[0,13,0,0,0,0,0,0],[0,1,4,0,0,0,0,0]})
    {
        try { InstrumentPage.Parse(badPage); throw new Exception("Invalid page accepted"); }
        catch (InvalidDataException) { Check(true,"reject malformed page"); }
    }
    var i2cLog = new InstrumentLog(configs[3]);
    foreach (var edgeSample in rawBus.Samples)
        i2cLog.Points.Add(new((uint)(edgeSample.TimeUs*10),0,(byte)((edgeSample.Scl?2:0)|(edgeSample.Sda?1:0))));
    Check(i2cLog.Decode().Contains("0x48") && I2cCapture.Parse(i2cLog.Export()).Transfers.Count==1, "I2C edge round trip");
    for (int clockMode=0; clockMode<4; ++clockMode)
    {
        var spiLog = new InstrumentLog(configs[4] with {Parameter=clockMode});
        int idle = clockMode & 2;
        void Edge(int level) => spiLog.Points.Add(new((uint)spiLog.Points.Count,0,(byte)level));
        Edge(1|idle);
        Edge(idle);
        for (int bit=128; bit!=0; bit>>=1)
        {
            int data = ((0x9F & bit)!=0 ? 8 : 0) | ((0x42 & bit)!=0 ? 4 : 0);
            Edge(data|(idle^2));
            Edge(data|idle);
        }
        Edge(1|idle);
        Check(spiLog.Decode().Contains("MOSI 9F   MISO 42"),"SPI trace mode "+clockMode);
    }
}
Check(rawBus.Transfers is [{ Address:0x48, Read:false, Success:true, PartialBits:0, End:"Stop" }], "independent logic capture");
Check(I2cCapture.Parse(addressCapture[..addressCapture.IndexOf("11,0,1",StringComparison.Ordinal)]).Transfers
    is [{ Result:"Incomplete", End:"Truncated", PartialBits:3 }], "mid-byte truncation");
Reject(()=>I2cCapture.Parse(addressCapture.Replace("3,0,1","3,2,1")));
Reject(()=>I2cCapture.Parse(addressCapture.Replace("1,1,0","0,1,0")));
Reject(()=>I2cCapture.Parse("time_us,scl,sda\n0,1,1\n1,0,0"));
Reject(()=>I2cCapture.Parse("time_us,scl,sda\n0,1,1\n1,1,1"));
var bus = new I2cSimulator();
var devicesFound = bus.Scan(100);
Check(devicesFound.Transfers.Count == 112 && devicesFound.Transfers.Where(t=>t.Success).Select(t=>t.Address)
    .SequenceEqual(new[]{0x48,0x50}), "scan non-reserved addresses");
bus.Clear();
var sensor = bus.Read(0x48,0,2,100);
Check(sensor.Transfers is [{ Hex:"00", End:"Restart", Restart:false },{ Read:true, Restart:true, Hex:"09 E6", Result:"Read complete" }],
    "repeated START and normal final NACK");
Check(sensor.Transfers[1].Wire == "91 ACK   09 ACK   E6 NACK","wire view includes address and direction");
bus.Clear();
var fast = bus.Read(0x48,0,2,400);
Check(sensor.Transfers[1].DurationUs == 4*fast.Transfers[1].DurationUs,"simulated clock scale");
Check(bus.Write(0x48,0,[0xFF],100).Transfers[^1].Result=="Data NACK","read-only register");
Check(bus.Read(0x48,0,1,100).Transfers[^1].Hex=="09","read-only preserved");
Check(bus.Read(0x48,15,1,100).Transfers[^1].Hex=="42","device ID");
Check(bus.Write(0x48,2,[0x5C],400).Transfers[^1].Success && bus.Read(0x48,2,1,400).Transfers[^1].Hex=="5C","mode readback");
Check(bus.Read(0x49,2,1,100).Transfers[^1].Result=="Address NACK","missing device");
Reject(()=>bus.Read(7,0,1,100));
Reject(()=>bus.Read(0x78,0,1,100));
Reject(()=>bus.Write(0x50,0xFF,[1,2],100));
Reject(()=>bus.Read(0x50,0,33,100));
Reject(()=>bus.Scan(200));
var allBytes = Enumerable.Range(0,256).Select(i=>(byte)i).ToArray();
for(int offset=0;offset<256;offset+=32)
{
    bus.Write(0x50,offset,allBytes[offset..(offset+32)],100);
    var captured=bus.Read(0x50,offset,32,400);
    var reloaded=I2cCapture.Parse(captured.ToCsv());
    Check(reloaded.Samples.SequenceEqual(captured.Samples) && reloaded.Transfers[^1].Bytes.Skip(1).Select(b=>b.Value)
        .SequenceEqual(allBytes[offset..(offset+32)]),"CSV round trip and memory readback");
}
Click("Open I²C");
var i2c=Control<I2cAnalyser>("I2cPage");
T BusPart<T>(string name) where T:Control => i2c.FindControl<T>(name)!;
var transfers=BusPart<ListBox>("Transfers");
Check(i2c.IsVisible && transfers.ItemCount==2 && !home.IsVisible,"open I2C analyser");
Capture(11);
Click("Scan bus");
Check(BusPart<TextBlock>("Discovery").Text!.Contains("0x50") && transfers.ItemCount == 2,"latest scan only");
Check(I2cCapture.LogCsv(transfers.Items.Cast<I2cTransfer>()).Contains("0x50,Write,,A0 ACK,Stop,ACK"),"decoded scan CSV");
BusPart<ComboBox>("AddressFilter").SelectedIndex = 0x50 + 1;
Pump();
Check(transfers.ItemCount == 1 && transfers.SelectedItem is I2cTransfer { Address:0x50 }, "filter I2C by address");
Click("Clear log");
Click("0x50   Memory");
BusPart<TextBox>("Payload").Text="AB CD";
Click("Write");
BusPart<NumericUpDown>("Count").Value=2;
Click("Read");
Check(transfers.SelectedItem is I2cTransfer { Hex:"AB CD" },"UI register readback");
BusPart<TextBox>("TargetAddress").Text="78";
Click("Read");
Check(transfers.ItemCount==3 && BusPart<TextBlock>("Status").Text!.Contains("7-bit"),"bad address preserves log");
BusPart<TextBox>("TargetAddress").Text="60";
Click("Read");
BusPart<ComboBox>("Filter").SelectedIndex=4;
Pump();
Check(transfers.ItemCount==1 && transfers.SelectedItem is I2cTransfer { Result:"Address NACK" },"issue filter");
BusPart<ComboBox>("Filter").SelectedIndex=0;
Click("0x48   Thermometer");
Click("Read");
window.Width=930;
window.Height=620;
Pump();
Capture(12);
window.Width=1230;
window.Height=820;
Click("Tools");
var ring = new ReceiveWindow();
var bytes = Enumerable.Range(0, ReceiveWindow.Capacity * 2 + 23).Select(i => (byte)(i % 251)).ToArray();
ring.Append(bytes.AsSpan(0,13));
ring.Append(bytes.AsSpan(13));
var sample = ring.Read()!;
Check(sample.Bytes.SequenceEqual(bytes[^ReceiveWindow.Capacity..]) && sample.Total == bytes.Length, "bounded window");
ring.RecordError("Overrun");
Check(ring.Read()!.Errors == 1, "driver overrun reported");
ring.Clear();
Check(ring.Read()!.Total == 0 && ring.Read() == null, "clear counters");
ring.Append([0,255,1]);
Check(ring.Read()!.Format(ByteFormat.Hex) == "00 FF 01", "binary hex");

var workspace = Control<UartWorkspace>("DevicesPage");
var devices = workspace.Selected;
T Part<T>(string name) where T : Control => devices.FindControl<T>(name)!;
var ports = Part<ComboBox>("Ports");
var connect = Part<Button>("Toggle");
var output = Part<SelectableTextBlock>("ConsoleView");
var status = Part<TextBlock>("ConnectionStatus");
void WaitFor(Func<bool> done, string description)
{
    var t = Stopwatch.StartNew();
    while (!done() && t.ElapsedMilliseconds < 9000)
    {
        // Run the dispatcher itself so headless tests process periodic timers as well as jobs.
        using var step = new CancellationTokenSource(30);
        Dispatcher.UIThread.MainLoop(step.Token);
    }
    Check(done(), description + " / " + status.Text);
}
void RefreshPorts()
{
    WaitFor(() => Part<Button>("RefreshButton").IsEnabled, "scan idle");
    Click("Refresh ports");
    WaitFor(() => Part<Button>("RefreshButton").IsEnabled, "scan completed");
}
var sim = new SimulatedSerial();
devices.Backend = sim;
Click("Open UART");
WaitFor(() => ports.ItemCount == 1, "port discovery");
Check(!connect.IsEnabled && sim.Calls == 0 && ports.SelectedIndex == -1, "no implicit connection");
ports.SelectedIndex = 0;
Check(Part<TextBlock>("Detail").Text!.Contains("VID 1234") && connect.IsEnabled, "hardware details");
Click("Connect");
WaitFor(() => output.Text?.Contains("Heartbeat: 123") == true, "simulated receive");
Check(sim.OpenConfig is { Baud:115200, Bits:8, Parity:System.IO.Ports.Parity.None,
    Stop:System.IO.Ports.StopBits.One, Flow:System.IO.Ports.Handshake.None }, "dev kit defaults");
Check(!Part<StackPanel>("Settings").IsEnabled && connect.Content?.ToString()=="Disconnect", "one owner");
Check(SerialText.Render([0x41,0,255], ByteFormat.Ascii) == @"A\x00\xFF", "escaped ASCII");
Check(SerialText.Render([0,255], ByteFormat.Decimal) == "0 255", "decimal");
Check(SerialText.Render([1,128], ByteFormat.Binary) == "00000001 10000000", "binary");
Check(SerialText.Encode("A",1,3).SequenceEqual("A\r\n"u8.ToArray()), "ASCII CRLF");
Check(SerialText.Encode("ff 00",2,3).SequenceEqual(new byte[]{255,0}), "hex no terminator");
Reject(() => SerialText.Encode("€",1,0));
Reject(() => SerialText.Encode("A ?",2,0));
var responseJson = json.Replace("\"pattern\": \"AA 01", "\"replyHex\": \"AA 81 01 55\", \"pattern\": \"AA 01", StringComparison.Ordinal);
var replyModel = Protocol.Parse(responseJson);
Reject(() => Protocol.Parse(responseJson.Replace("AA 81 01 55","??")));
var benchText = DecoderExamples.Read("bench.json");
var benchModel = Protocol.Parse(benchText);
Reject(() => Protocol.Parse(benchText.Replace("xor8", "crc16")));
Reject(() => Protocol.Parse(benchText.Replace("\"lengthOffset\": 3", "\"lengthOffset\": 4")));
Reject(() => Protocol.Parse(benchText.Replace("{counter}", "{xor8}")));
Reject(() => Protocol.Parse(benchText.Replace("\"equals\": 1", "\"equals\": 256")));
var benchReader = new FrameReader(benchModel);
Frame? Feed(params byte[] data)
{
    Frame? frame = null;
    foreach (byte value in data) frame = benchReader.Push(value, out _);
    return frame;
}
Check(Feed(0xA5,0x83,0x10,0xFF)==null && benchReader.Rejected.Length==4,"oversized frame");
Check(Feed(0xA5,0x83,0x10,1,1,0)==null && benchReader.Rejected.Length==6,"invalid XOR");
Check(Feed(0xA5,0x83,0x10,0,0x36) is { Reply:null },"conditional ignore");
for (int i=0; i<=256; ++i)
{
    var generated = Feed(0xA5,0x83,0x10,1,1,0x36);
    Check(generated?.Reply is [0xA5,4,0x10,1,var value,_] && value==(byte)i &&
        FrameReader.Xor8(generated.Reply)==0 && generated.DelayMs==150,"counter and checksum");
}
benchReader.Reset();
Check(Feed(0xA5,0x83,0x10,1,1,0x36)?.Reply?[4]==0,"counter reset");
var rejectReplay=Replay.Run(benchModel,"A A5 83 10 01 01 00 A5 83 10 01 01 36");
Check(rejectReplay.Rows is [{ Kind:"Raw",ByteCount:6 },{Kind:"Frame",ByteCount:6}],"corruption and recovery");
var isolated = new ReceiveWindow();
byte[] request = [0xAA,1,7,9,0xE6,0x55];
isolated.Configure(replyModel);
isolated.Append(request);
var outgoing = new List<byte[]>();
isolated.Drain(outgoing.Add,default);
Check(outgoing.Count==0 && !isolated.Armed, "no implicit TX");
isolated.SetArmed(true);
isolated.Append(request);
isolated.SetArmed(false);
isolated.Drain(outgoing.Add,default);
Check(outgoing.Count == 0,"disarm cancels pending automatic reply");
isolated.SetArmed(true);
isolated.Append(request.Concat(request).ToArray());
isolated.Drain(outgoing.Add,default);
Check(!isolated.Armed && outgoing.Count==0,"rapid reply stop");
isolated.SetArmed(true);
isolated.Append(request.AsSpan(0,3));
isolated.RecordError("test gap");
isolated.Append(request.AsSpan(3));
isolated.Drain(outgoing.Add,default);
Check(!isolated.Armed && outgoing.Count==0,"gap cancels partial auto match");

long tick = 0;
var lab = new ReceiveWindow(() => tick);
var delayed = responseJson.Replace("\"replyHex\": \"AA 81 01 55\"", "\"replyHex\": \"AA 81 {2} 55\", \"replyDelayMs\": 250");
Reject(() => Protocol.Parse(delayed.Replace("{2}", "{6}")));
Reject(() => Protocol.Parse(delayed.Replace("250", "-1")));
lab.Configure(Protocol.Parse(delayed));
lab.SetArmed(true);
lab.Append(request);
lab.EnqueueManual([0x99]);
lab.Drain(outgoing.Add,default);
Check(outgoing.Single().SequenceEqual(new byte[]{0x99}),"delayed job does not block manual TX");
tick = 249;
lab.Drain(outgoing.Add,default);
Check(outgoing.Count==1,"reply not early");
tick++;
lab.Drain(outgoing.Add,default);
Check(outgoing.Count==2 && outgoing.Last().SequenceEqual(new byte[]{0xAA,0x81,7,0x55}),"copied sequence reply");
lab.Append(request);
lab.SetArmed(false);
tick+=500;
lab.Drain(outgoing.Add,default);
Check(outgoing.Count==2,"delayed reply cancelled");
Check(lab.Traces().Single().Samples.Last().Value==25.34m,"field trace");
lab.StartPeriodic([42],100);
tick+=999;
lab.Drain(outgoing.Add,default);
Check(outgoing.Count==3 && outgoing.Last().Single()==42,"skip missed intervals");
lab.RecordError("overrun");
tick+=100;
lab.Drain(outgoing.Add,default);
Check(outgoing.Count==3 && !lab.Repeating && lab.Traces().Length==0,"stop periodic on RX error");
var order = lab.Read()!.History.Select(h=>h.Direction);
Check(order.SequenceEqual(new[]{"RX","TX","TX auto","RX","TX timer"}),"traffic order");
foreach (var format in Enum.GetValues<CaptureFormat>())
{
    var log = new ReceiveWindow();
    var memory = new MemoryStream();
    log.StartCapture(memory,format);
    log.Append([0,255]);
    log.Clear();
    log.EnqueueManual([0xAA]);
    log.Drain(_=>{},default);
    log.Append([0x11]);
    Check(log.StopCaptureAsync().GetAwaiter().GetResult()==null,"flush capture");
    var data = memory.ToArray();
    var imported = TrafficRecorder.ReadTrace(format == CaptureFormat.Csv ? "capture.csv" : "capture.bin", data);
    Check(imported == (format switch
    {
        CaptureFormat.Csv => "A 00 FF\nB AA\nA 11\n",
        CaptureFormat.RxBinary => "A 00 FF 11",
        _ => "A AA"
    }), "recording round trip");
    if (format==CaptureFormat.Csv)
    {
        var csv=System.Text.Encoding.UTF8.GetString(data).Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
        Check(csv.Length==4 && csv[1].EndsWith(",RX,2,00 FF") && csv[2].EndsWith(",TX,1,AA") &&
              csv[3].EndsWith(",RX,1,11"),"CSV directions, order, bytes");
    }
    else Check(data.SequenceEqual(format==CaptureFormat.RxBinary ? new byte[]{0,255,17} : new byte[]{170}),"binary directions");
}
// A write between two reads must not break the partially received frame.
var splitCapture = new ReceiveWindow();
var splitCsv = new MemoryStream();
splitCapture.StartCapture(splitCsv, CaptureFormat.Csv);
splitCapture.Append([0xAA, 1, 7]);
splitCapture.EnqueueManual([0xAA, 2, 7, 3, 0, 0x55]);
splitCapture.Drain(_ => {}, default);
splitCapture.Append([9, 0xE6, 0x55]);
Check(splitCapture.StopCaptureAsync().GetAwaiter().GetResult() == null, "flush split frame recording");
var recorded = Replay.Run(model, TrafficRecorder.ReadTrace("split.csv", splitCsv.ToArray()));
Check(recorded.Rows is [
    { Source: "B", Block: 2, Fields: [{ Value: 3m }] },
    { Source: "A", Block: 3, Fields: [{ Value: 25.34m }] }
], "CSV replay preserves independent directions and frame completion order");
Reject(() => TrafficRecorder.ReadTrace("test.bin", new byte[4097]));
Reject(() => TrafficRecorder.ReadTrace("test.csv", "utc,direction,length,hex\ninvalid"u8));
var interrupted = new ReceiveWindow();
interrupted.StartCapture(new MemoryStream(), CaptureFormat.Csv);
interrupted.Append([0x42]);
interrupted.RecordError("Port disconnected during recording.");
Check(interrupted.StopCaptureAsync().GetAwaiter().GetResult()?.Contains("incomplete") == true, "lost port marks recording incomplete");
var badCapture = new ReceiveWindow();
badCapture.StartCapture(new MemoryStream([],false),CaptureFormat.Csv);
Check(badCapture.StopCaptureAsync().GetAwaiter().GetResult()!=null,"write failure visible");
var uncertain = new ReceiveWindow();
uncertain.EnqueueManual([1]);
try { uncertain.Drain(_=>throw new IOException(),default); }
catch (IOException) { }
Check(uncertain.Read() is {Sent:0, Errors:1, History.Length:0},"failed write never appears as successful TX");

var firstColour = output.Foreground;
var point = output.TranslatePoint(new Point(4,4),window)!.Value;
window.MouseMove(point);
Pump();
Check(output.IsPointerOver && output.Foreground == firstColour,"terminal stays readable on hover");
var sim2 = new SimulatedSerial { Ports = [SimulatedSerial.Probe, new PortInfo("COM42","Second probe")] };
workspace.CreateBackend = () => sim2;
Click("+ Add channel");
var second = workspace.Selected;
var ports2 = second.FindControl<ComboBox>("Ports")!;
WaitFor(() => ports2.ItemCount==2,"second channel discovery");
ports2.SelectedIndex = 0;
Click("Connect");
Check(sim2.Calls==0 && second.FindControl<TextBlock>("ConnectionStatus")!.Text!.Contains("another channel"), "reject duplicate owner");
ports2.SelectedIndex = 1;
Click("Connect");
WaitFor(() => second.FindControl<Button>("Toggle")!.Content?.ToString()=="Disconnect","second open");
Check(sim.OpenConfig != null && sim2.OpenConfig?.Port.Name=="COM42","two concurrent ports");
second.FindControl<TextBox>("Payload")!.Text = "status";
second.FindControl<ComboBox>("Ending")!.SelectedIndex = 3;
Click("Send COM42");
WaitFor(()=>sim2.Writes.Count==1,"manual write");
Check(sim2.Writes.First().SequenceEqual("status\r\n"u8.ToArray()) && sim.Writes.IsEmpty,"manual routing");
WaitFor(()=>second.FindControl<SelectableTextBlock>("ConsoleView")!.Text!.Contains("status\\r\\n"),"sent bytes in terminal");
Click("Open in window");
var pop = (Window)TopLevel.GetTopLevel(second)!;
Check(pop != window && workspace.Selected == devices && sim.OpenConfig != null && sim2.OpenConfig != null,"independent channel window");
sim2.Buffer!.Append("answer"u8);
WaitFor(()=>second.FindControl<SelectableTextBlock>("ConsoleView")!.Text!.Contains("answer"),"receive in detached window");
second.FindControl<TextBox>("Payload")!.Text = "ack";
Click("Send COM42", pop);
WaitFor(()=>sim2.Writes.Count==2,"send from detached window");
Check(sim2.Writes.Last().SequenceEqual("ack\r\n"u8.ToArray()) && sim.Writes.IsEmpty,"detached routing");
pop.Close();
Pump();
Check(workspace.Selected == second && sim2.Calls==1 && sim2.OpenConfig!=null,"re-dock without reopen");
var channels=workspace.FindControl<ComboBox>("Channels")!;
channels.SelectedIndex=0;
Pump();
Control<TextBox>("JsonEditor").Text = responseJson;
Click("Use editor draft");
sim.Buffer!.Append(request);
WaitFor(() => Part<SelectableTextBlock>("EventView").Text!.Contains("25.34"),"live decode");
Check(sim.Writes.IsEmpty && Part<Button>("Review").IsEnabled, "load is passive");
var review=Part<Button>("Review");
review.Flyout!.ShowAt(review);
Pump();
Part<Button>("EnableReplies").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
Pump();
Check(sim.Buffer.Armed,"explicit arm");
sim.Buffer.Append(request.AsSpan(0,2));
sim2.Buffer!.Append(request.AsSpan(2));
Check(sim.Writes.IsEmpty, "no cross-channel matches");
sim.Buffer.Append(request.AsSpan(2));
WaitFor(() => sim.Writes.Count==1 && Part<SelectableTextBlock>("EventView").Text!.Contains("TX auto"),"live split response");
Check(sim.Writes.Single().SequenceEqual(new byte[]{0xAA,0x81,1,0x55}) && sim2.Writes.Count==2,"auto routing");
Part<ComboBox>("Display").SelectedIndex = 1;
Pump();
Capture(8);
Click("Disarm replies");
for (byte k=0;k<12;k++) sim.Buffer.Append([0xAA,1,7,9,(byte)(72+Math.Abs(6-k)*22),0x55]);
Part<ComboBox>("AnalysisMode").SelectedIndex=1;
Pump();
Check(Part<TextBlock>("PlotScale").Text!.Contains("samples"),"plot receives measurements");
Capture(9);
Part<ComboBox>("AnalysisMode").SelectedIndex=0;
Part<TextBox>("Payload").Text="query";
Part<TextBox>("PresetName").Text="Read";
Click("Add preset");
Click("Send · Read");
WaitFor(()=>sim.Writes.Count==2,"named preset");
Check(sim.Writes.Last().SequenceEqual("query"u8.ToArray()),"preset bytes");
Part<NumericUpDown>("Interval").Value=100;
Click("Repeat");
WaitFor(()=>sim.Writes.Count>=3,"periodic send");
Click("Stop repeat");
Click("Remove decoder");
Control<TextBox>("JsonEditor").Text = json;
channels.SelectedIndex=1;
Pump();
Click("Disconnect");
WaitFor(()=>sim2.OpenConfig==null && workspace.FindControl<Button>("RemoveButton")!.IsEnabled,"disconnect second");
Click("Close channel");
Check(workspace.Selected == devices && sim.OpenConfig != null,"first preserved");

Capture(6);
window.Width = 930;
window.Height = 620;
Pump();
Capture(7);
window.Width = 1230;
window.Height = 820;
Pump();
Part<ComboBox>("Display").SelectedIndex = 1;
Check(output.Text!.Contains("48 65 61"), "hex display");
Click("Clear");
Check(output.Text == "", "clear preview");
Part<ComboBox>("Display").SelectedIndex = 0;
sim.Buffer!.Append("delayed data"u8);
WaitFor(() => output.Text!.EndsWith("delayed data"), "timer refresh");
Part<CheckBox>("Pause").IsChecked = true;
sim.Buffer!.Append(" while paused"u8);
using (var pauseTime = new CancellationTokenSource(350)) Dispatcher.UIThread.MainLoop(pauseTime.Token);
Check(output.Text!.EndsWith("delayed data"), "view frozen");
Part<CheckBox>("Pause").IsChecked = false;
Check(output.Text!.EndsWith("while paused"), "resume latest bytes");
int previousWrites = sim.Writes.Count;
Click("Recording");
Click("Replay trace");
Click("Protocol configuration");
Click("Live");
Check(sim.Calls == 1 && sim.OpenConfig != null && sim.Writes.Count == previousWrites, "UART navigation preserves connection without replay TX");
Click("Tools");
Click("Open I²C");
Check(transfers.ItemCount==6 && sim.OpenConfig != null && sim.Writes.Count==previousWrites, "I2C navigation preserves UART without sending");
Click("Tools");
sim.Buffer!.Append("Heartbeat: 124\r\n"u8);
Click("Open UART");
WaitFor(() => output.Text!.Contains("124"), "navigation maintains RX");
Check(sim.Calls == 1, "no second open");
sim.Ports = [];
RefreshPorts();
WaitFor(() => sim.OpenConfig == null && !connect.IsEnabled && status.Text!.Contains("removed"), "removal releases owner");
Check(output.Text!.Contains("124"), "preserve bytes on loss");
sim.Ports = [SimulatedSerial.Probe];
RefreshPorts();
Check(sim.Calls == 1 && ports.SelectedIndex == -1, "no automatic reconnect");
ports.SelectedIndex = 0;
sim.Busy = true;
Click("Connect");
WaitFor(() => status.Text!.Contains("busy"), "port in use");
Check(output.Text!.Contains("124") && connect.IsEnabled, "failed open preserves monitor");
sim.Busy = false;
Part<ComboBox>("Baud").SelectedItem = 9600;
Click("Connect");
WaitFor(() => sim.OpenConfig?.Baud == 9600 && connect.Content?.ToString()=="Disconnect", "custom baud");
Click("Disconnect");
WaitFor(() => sim.OpenConfig == null && connect.Content?.ToString()=="Connect", "normal release");
Click("Restore dev kit defaults");
Check((int)Part<ComboBox>("Baud").SelectedItem! == 115200, "restore defaults");
Click("Tools");

// Keep the existing probe test receive-only. Hardware GPIO TX requires a separate explicit opt-in.
var passivePorts = Environment.GetEnvironmentVariable("FLASHDOCK_TEST_PROBE_PORT");
var gpioPorts = Environment.GetEnvironmentVariable("FLASHDOCK_TEST_GPIO_PORTS");
if (passivePorts != null && gpioPorts != null) throw new InvalidOperationException("Choose one fixture mode.");
if ((passivePorts ?? gpioPorts) is { Length: > 0 } requested)
{
    var names = requested.Split(',', StringSplitOptions.TrimEntries);
    devices.Backend = new SerialBackend();
    workspace.CreateBackend = () => new SerialBackend();
    Click("Open UART");
    try
    {
        for (int i = 0; i < names.Length; i++)
        {
            if (i > 0) Click("+ Add channel");
            var channel = workspace.Selected;
            var choices = channel.FindControl<ComboBox>("Ports")!;
            WaitFor(() => channel.FindControl<Button>("RefreshButton")!.IsEnabled,"port enumeration");
            var target = choices.Items.Cast<PortInfo>().SingleOrDefault(p => p.Name == names[i] &&
                (p.InstanceId.StartsWith(@"USB\VID_1366&", StringComparison.OrdinalIgnoreCase) ||
                 p.InstanceId.StartsWith(@"USB\VID_0483&", StringComparison.OrdinalIgnoreCase)));
            if (target == null)
            {
                Console.Error.WriteLine($"RX test blocked. No matching ST-LINK or J-Link debugger port at {names[i]}.");
                Environment.ExitCode = 1;
                return;
            }
            choices.SelectedItem = target;
            Click("Dev kit example");
            Check(!channel.FindControl<Button>("Review")!.IsEnabled, "passive example");
            Click("Connect");
            WaitFor(() => channel.FindControl<Button>("Toggle")!.Content?.ToString()=="Disconnect",target.Name);
        }
        // Exclude the initial burst of lines that may have been buffered by each probe.
        using (var settle = new CancellationTokenSource(1200)) Dispatcher.UIThread.MainLoop(settle.Token);
        for (int i = 0; i < names.Length; i++)
        {
            channels.SelectedIndex = i;
            Pump();
            Click("Clear");
        }
        using (var run = new CancellationTokenSource(4400)) Dispatcher.UIThread.MainLoop(run.Token);
        for (int i = 0; i < names.Length; i++)
        {
            channels.SelectedIndex = i;
            Pump();
            var channel = workspace.Selected;
            channel.FindControl<ComboBox>("StreamView")!.SelectedIndex = 1;
            Pump();
            string text = channel.FindControl<SelectableTextBlock>("ConsoleView")!.Text ?? "";
            var seen = System.Text.RegularExpressions.Regex.Matches(text, @"Heartbeat: ([0-9]{1,9})\r?\n")
                .Select(m => int.Parse(m.Groups[1].Value)).ToArray();
            string events = channel.FindControl<SelectableTextBlock>("EventView")!.Text ?? "";
            Check(seen.Length >= 3 && seen.Zip(seen.Skip(1)).All(pair => pair.Second == pair.First+1), "ordered heartbeats");
            Check(events.Split("RX   Heartbeat").Length >= 4 &&
                channel.FindControl<TextBlock>("Counter")!.Text!.Contains("TX 0 B"), "live RX only");
            Console.WriteLine($"{names[i]} received {seen.Length} heartbeats {seen.First()} to {seen.Last()}, decoded live, zero TX");
        }
        if (gpioPorts != null)
        {
            var monitors = new List<GpioMonitor>();
            for (int i = 0; i < names.Length; i++)
            {
                channels.SelectedIndex = i;
                Pump();
                var channel = workspace.Selected;
                Check(channel.FindControl<StackPanel>("BenchPanel")!.IsEffectivelyVisible, "supported debugger VCOM");
                Click("Identify");
                WaitFor(() => channel.FindControl<StackPanel>("BenchActions")!.IsVisible, "kit identity");
                Click("Read device status");
                var detail = channel.FindControl<TextBlock>("BenchStatus")!;
                WaitFor(() => detail.Text!.Contains("GPIO available"), "kit capability");
                Console.WriteLine(detail.Text);
                Click("Open GPIO monitor");
                WaitFor(() => channel.GpioView is { Samples: >= 2 }, "live GPIO");
                monitors.Add(channel.GpioView!);
            }
            foreach (var view in monitors) Click("Pulse LED · 2 s", view);
            WaitFor(() => monitors.All(v => (v.State & 16) != 0), "both indicator readbacks on");
            int[] counts = monitors.Select(v => v.Samples).ToArray();
            WaitFor(() => monitors.All(v => (v.State & 16) == 0), "firmware pulse expiry");
            for (int i = 0; i < monitors.Count; i++)
            {
                var view = monitors[i];
                Check(view.IsVisible && view.Samples >= counts[i] + 5, "continuous hardware sampling");
                Console.WriteLine($"{view.Title} · {view.Samples} samples, pulse on then off");
                if (args.Length > 21+i)
                {
                    using var shot = view.CaptureRenderedFrame() ?? throw new Exception("Missing GPIO window");
                    shot.Save(args[21+i], new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }
                view.Close();
            }
        }
    }
    finally
    {
        for (int i = channels.ItemCount - 1; i >= 0; i--)
        {
            channels.SelectedIndex = i;
            Pump();
            var toggle = workspace.Selected.FindControl<Button>("Toggle")!;
            if (toggle.Content?.ToString() == "Disconnect") Click("Disconnect");
            if (toggle.Content?.ToString() == "Cancel") Click("Cancel");
            WaitFor(() => toggle.Content?.ToString()=="Connect","release probe");
            if (i > 0) Click("Close channel");
        }
        if (devices.FindControl<Button>("RemoveDecoder")!.IsEffectivelyVisible) Click("Remove decoder");
        Click("Tools");
        devices.Backend = sim;
    }
}

Click("Open UART");
Click("Protocol configuration");
Check(inspector.IsVisible && layout.ItemCount == 6, "inspector shows full frame");
Check(layout.Items[2] is LayoutRow { Match: "Any", Byte.Field: null }, "unmapped wildcard");
Check(layout.Items[3] is LayoutRow { Match: "Any", Byte.Field: "Temperature", Byte.Scale: 0.01m },
    "field wildcard");
Check(layout.Items[4] is LayoutRow { Byte.Field: "Temperature" }, "second field byte");
Capture(3);
messages.SelectedIndex = 1;
Check(layout.Items[3] is LayoutRow { Byte.Field: "Flags" }, "message selection");
Click("Recording");
Check(!home.IsVisible && !inspector.IsVisible && Control<Grid>("Analysis").IsVisible, "launch analyser");
using var frame = window.CaptureRenderedFrame() ?? throw new Exception("No rendered window");
if (args.Length != 0) frame.Save(args[0], new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
var list = Control<ListBox>("Events");
Check(list.ItemCount == 3, "initial replay");
Control<ComboBox>("Filter").SelectedIndex = 1;
Check(list.ItemCount == 1, "direction filter");
Control<ComboBox>("Scenario").SelectedIndex = 1;
Pump();
Check(Control<TextBlock>("Counts").Text!.Contains("0 frames") &&
    Control<TextBlock>("Counts").Text!.Contains("1 gaps"),"UI gap");
Control<TextBox>("JsonEditor").Text = "{}";
Click("Apply to replay");
Check(Control<TextBlock>("Status").Text!.Contains("retained"),"invalid draft");
Control<TextBox>("Trace").Text = "A AA 01 FF FF 9C 55";
Click("Replay trace");
Check(((TraceRow)list.Items[0]!).Fields[0].Value == -1,"last working decoder");
Click("Protocol configuration");
Check(layout.ItemCount == 0 && !Control<Button>("SaveDraftButton").IsEnabled, "reject invalid draft");
var draft = json.Replace("0.01","0.1");
Control<TextBox>("JsonEditor").Text = draft;
Click("Check draft");
Check(layout.Items[3] is LayoutRow { Byte.Scale: 0.1m } && Control<Button>("SaveDraftButton").IsEnabled,
    "valid draft layout");
Control<TextBox>("JsonEditor").Text = draft + " ";
Pump();
Check(layout.ItemCount == 0 && !Control<Button>("SaveDraftButton").IsEnabled, "invalidate stale layout");
Click("Tools");
Click("Open UART");
Click("Recording");
Check(Control<TextBlock>("Status").Text!.Contains("Unapplied"), "draft state");
Check(Control<TextBox>("JsonEditor").Text == draft + " " && Control<ComboBox>("Filter").SelectedIndex == 1
    && Control<TextBox>("Trace").Text == "A AA 01 FF FF 9C 55" &&
    ((TraceRow)list.Items[0]!).Fields[0].Value == -1, "preserve all analyser state across tools");
Click("Reset demo");
Check(list.ItemCount == 3, "reset");
window.Width = 930;
window.Height = 620;
Pump();
using var small = window.CaptureRenderedFrame() ?? throw new Exception("No small window");
if (args.Length > 1) small.Save(args[1], new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
Click("Tools");
Capture(4);
Click("Open UART");
Click("Protocol configuration");
Capture(5);
Click("Recording");
Control<TextBox>("JsonEditor").Text = json.Replace("0.01", "0.1");
Click("Apply to replay");
Check(((TraceRow)list.Items[2]!).Fields[0].Value == 253.4m, "apply edited decoder");
Control<TextBox>("Trace").Text = "B ZZ";
Click("Replay trace");
Check(list.ItemCount == 3 && Control<TextBlock>("Status").Text!.Contains("retained"), "retain on bad trace");
Control<TextBox>("JsonEditor").Text =
    """{"version":1,"transport":"uart-rx","name":"Stress","messages":[{"name":"Zero","pattern":"00"}]}""";
Control<TextBox>("Trace").Text = block;
Click("Apply to replay");
using var dense = window.CaptureRenderedFrame() ?? throw new Exception("No stress frame");
int visible = list.GetVisualDescendants().OfType<ListBoxItem>().Count();
Check(list.ItemCount == 4096 && visible > 0 && visible < 100, "virtualized results");
Console.WriteLine($"Realized {visible} list items for 4096 events at compact size.");
Click("Tools");
Click("Open UART");
sim.Ports = [new PortInfo("COM41","Test ST-LINK",@"USB\VID_0483&PID_374E&MI_02\simulated")];
RefreshPorts();
ports.SelectedIndex = 0;
int beforeBench = sim.Writes.Count;
Click("Connect");
WaitFor(() => Part<StackPanel>("BenchPanel").IsVisible, "bench controls on compatible debugger");
Check(sim.Writes.Count == beforeBench && !Part<StackPanel>("MonitorOptions").IsVisible,"no automatic device discovery or configuration");
Click("Bench decoder");
Check(Part<ComboBox>("Display").SelectedIndex == (int)ByteFormat.Hex, "binary bench display");
Click("Identify");
WaitFor(()=>sim.Writes.Count == beforeBench + 1,"explicit bench identify");
Check(sim.Writes.Last().SequenceEqual(new byte[]{0xA5,1,1,0,0xA5}),"identify packet");
sim.Buffer!.Append([0xA5,0x81,2,2,1,1,0x24]);
Pump();
Check(!Part<StackPanel>("MonitorOptions").IsVisible,"reject stale identity");
sim.Buffer.Append([0xA5,0x81,1,2,1,1,0x27]);
WaitFor(()=>Part<StackPanel>("MonitorOptions").IsVisible,"matching board identity");
Part<ComboBox>("MonitorRate").SelectedIndex = 2;
Click("Apply RX");
WaitFor(()=>sim.Writes.Count == beforeBench + 2,"explicit RX configuration");
Check(sim.Writes.Last().SequenceEqual(new byte[]{0xA5,5,2,1,2,0xA1}),"RX profile packet");
sim.Buffer.Append([0xA5,0x85,2,1,2,0x21]);
WaitFor(()=>Part<TextBlock>("BenchStatus").Text!.Contains("115200"),"profile acknowledgement");
Click("Read device status");
WaitFor(()=>sim.Writes.Count == beforeBench + 3,"explicit status request");
Check(sim.Writes.Last().SequenceEqual(new byte[]{0xA5,7,3,0,0xA1}),"status request bytes");
var stmStatus = Convert.FromHexString("A587031401010002007F200278563412000000000000000062");
var nrfStatus = Convert.FromHexString("A587031402010002004F20FE785634120000000000000000AD");
sim.Buffer.Append(stmStatus[..10]);
sim.Buffer.Append(stmStatus[10..]);
WaitFor(()=>Part<TextBlock>("BenchStatus").Text!.Contains("305419 s up"),"status uptime");
Check(Part<TextBlock>("BenchStatus").Text!.Contains("RX 115200"),"status monitor");
Check(BenchClient.DescribeStatus(nrfStatus[4..^1],false).Contains("nRF5340 v0.2.0"),"Nordic status");
foreach (byte[] invalidStatus in new[]{ nrfStatus[4..^1], stmStatus[4..^2], stmStatus[4..^1] })
{
    if (invalidStatus.Length==20 && invalidStatus[0]==1) invalidStatus[7]=3;
    try { BenchClient.DescribeStatus(invalidStatus,true); throw new Exception("Invalid status accepted"); }
    catch (InvalidDataException) { Check(true,"reject invalid status"); }
}
Capture(10);
{
    int next = beforeBench + 3;
    void Reply(byte command, byte[] request, byte[] response)
    {
        ++next;
        WaitFor(()=>sim.Writes.Count==next,"instrument request "+next);
        byte sequence = (byte)(next-beforeBench);
        Check(sim.Writes.Last().SequenceEqual(BenchClient.Packet(command,sequence,request)),"instrument packet "+next);
        sim.Buffer.Append(BenchClient.Packet((byte)(command|128),sequence,response));
    }
    Click("STM32 instruments");
    Reply(7,[],stmStatus[4..^1]);
    WaitFor(()=>Part<TextBlock>("BenchStatus").Text!.Contains("v0.4"),"older firmware rejected");
    var current = stmStatus[4..^1];
    current[3]=4; current[5]=255; current[7]=0;
    Click("STM32 instruments");
    Reply(7,[],current);
    Reply(9,[0],new byte[8]);
    WaitFor(()=>devices.Instruments?.IsVisible == true,"instrument window opened");
    var panel = devices.Instruments!;
    T Find<T>(string name) where T: Control => panel.FindControl<T>(name)!;
    var modes = Find<ComboBox>("Mode");
    for (int i=0; i<12; ++i)
    {
        modes.SelectedIndex=i;
        Check(Find<Button>("Start").IsEnabled == (i<6),"fixture gate "+i);
    }
    modes.SelectedIndex=2;
    Click("Start",panel);
    Reply(9,[1,3,1,1,0,0],[0,3,1,1,0,0,0,0]);
    Reply(9,[2],[0,3,0,0,0,0,0,0,10,0,0,0,1,0x55,20,0,0,0,2,0xAA]);
    WaitFor(()=>Find<Button>("Save").IsEnabled,"dual UART run complete");
    Check(Find<SelectableTextBlock>("Events").Text!.Contains("A → B") &&
          Find<SelectableTextBlock>("Events").Text!.Contains("B → A"),"directions displayed");
    Pump();
    if (args.Length > 23)
    {
        using var shot = panel.CaptureRenderedFrame() ?? throw new Exception("No instrument window");
        shot.Save(args[23],new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
    modes.SelectedIndex=5;
    Click("Start",panel);
    Reply(9,[1,6,0,0,100,0],[0,6,1,1,0,0,0,0]);
    WaitFor(()=>sim.Writes.Count==next+1,"ADC request in flight");
    Click("Stop",panel);
    Reply(9,[2],[0,6,1,0,0,0,0,0,10,0,0,0,15,255]);
    Reply(9,[3],[0,6,0,0,0,0,0,0]);
    WaitFor(()=>Find<Button>("Save").IsEnabled,"ADC stop");
    Check(Find<SelectableTextBlock>("Events").Text!.Contains("4095 / 4095"),"ADC readback");
    panel.Close();
    WaitFor(()=>devices.Instruments==null && Part<StackPanel>("BenchPanel").IsEnabled,"instrument release");
    Click("STM32 instruments");
    Reply(7,[],current);
    Reply(9,[0],[0,6,2,0,0,0,0,0]);
    WaitFor(()=>devices.Instruments?.IsVisible == true,"fixture window");
    panel = devices.Instruments!;
    modes = Find<ComboBox>("Mode");
    byte[][] starts = [
        [1,7,0x48,2,10,0,0], [1,8,0,0,10,0,0x9F,0,0], [1,9,0x48,0,0,0,9,0xE6],
        [1,10,0,0,0,0,9,0xE6], [1,11,0,0,10,0,0,8], [1,12,0,50,100,0]
    ];
    foreach (var startPacket in starts)
    {
        modes.SelectedIndex=startPacket[1]-1;
        Check(Find<Button>("Start").IsEnabled, "fixture start enabled");
        Click("Start output",panel);
        Reply(9,startPacket,[0,startPacket[1],2,0,0,0,0,0]);
        WaitFor(()=>Find<TextBlock>("Status").Text=="Complete","fixture response");
    }
    Click("Start output",panel);
    Reply(9,starts[^1],[2,0,2,0,0,0,0,0]);
    WaitFor(()=>Find<TextBlock>("Status").Text!.Contains("Output locked"),"board denied output");
    panel.Close();
    WaitFor(()=>devices.Instruments==null && Part<StackPanel>("BenchPanel").IsEnabled,"fixture release");
    Click("Read RX settings");
    WaitFor(()=>sim.Writes.Count == next+1,"read profile");
}
Click("Disconnect");
WaitFor(()=>sim.OpenConfig == null && connect.Content?.ToString()=="Connect","cancel pending device request");
sim.Ports = [new PortInfo("COM42","Test J-Link",@"USB\VID_1366&PID_1051&MI_02\simulated")];
RefreshPorts();
ports.SelectedIndex = 0;
int beforeNordic = sim.Writes.Count;
Click("Connect");
WaitFor(()=>Part<StackPanel>("BenchPanel").IsVisible,"Nordic bench");
Click("Identify");
WaitFor(()=>sim.Writes.Count==beforeNordic+1,"Nordic identify request");
sim.Buffer!.Append(BenchClient.Packet(0x81,1,[2,1]));
WaitFor(()=>Part<StackPanel>("BenchActions").IsVisible,"Nordic identity");
Check(!Part<StackPanel>("MonitorOptions").IsVisible,"no target controls on Nordic");
Click("Read device status");
WaitFor(()=>sim.Writes.Count==beforeNordic+2,"Nordic status request");
Check(sim.Writes.Last().SequenceEqual(BenchClient.Packet(7,2,[])),"Nordic status sequence");
var nordicPayload=nrfStatus[4..^1];
nordicPayload[12]=7;
nordicPayload[17]=1;
var nordicReply=BenchClient.Packet(0x87,2,nordicPayload);
var corruptReply=nordicReply.ToArray();
corruptReply[^1]^=1;
sim.Buffer.Append(corruptReply);
sim.Buffer.Append(nordicReply);
WaitFor(()=>Part<TextBlock>("BenchStatus").Text!.Contains("Malformed 7 · RX resets 256"),"Nordic status recovery and counters");
Click("Open GPIO monitor");
WaitFor(()=>sim.Writes.Count==beforeNordic+3,"check GPIO capability before polling");
sim.Buffer.Append(BenchClient.Packet(0x87,3,nordicPayload));
WaitFor(()=>Part<TextBlock>("BenchStatus").Text!.Contains("v0.3.0"),"reject unsupported GPIO");
Check(devices.GpioView == null,"legacy firmware stays idle");
Click("Open GPIO monitor");
WaitFor(()=>sim.Writes.Count==beforeNordic+4,"GPIO status retry");
nordicPayload[3]=3;
nordicPayload[5]=0xCF;
sim.Buffer.Append(BenchClient.Packet(0x87,4,nordicPayload));
WaitFor(()=>sim.Writes.Count==beforeNordic+5,"first GPIO read");
Check(sim.Writes.Last().SequenceEqual(BenchClient.Packet(8,5,[])),"no initial pulse");
var gpioView = devices.GpioView!;
sim.Buffer.Append(BenchClient.Packet(0x88,5,[2,8,7,0,0,0]));
WaitFor(()=>gpioView.Samples==1 && gpioView.State==8,"GPIO snapshot decoded");
Click("Pulse LED · 2 s",gpioView);
WaitFor(()=>sim.Writes.Count==beforeNordic+6,"pulse sent");
Check(sim.Writes.Last().SequenceEqual(BenchClient.Packet(8,6,[1])),"explicit pulse bytes");
sim.Buffer.Append(BenchClient.Packet(0x88,6,[2,24,107,0,0,0]));
WaitFor(()=>gpioView.State==24,"indicator readback");
Click("Pause",gpioView);
Check(!gpioView.FindControl<Button>("Pulse")!.IsEnabled,"pause disables pulse");
Click("Resume",gpioView);
WaitFor(()=>sim.Writes.Count==beforeNordic+7,"poll resumes");
Click("Disconnect");
WaitFor(()=>sim.OpenConfig==null && connect.Content?.ToString()=="Connect","Nordic release");
WaitFor(()=>!gpioView.IsVisible,"disconnect closes the monitor with a pending read");
sim.Ports = [SimulatedSerial.Probe];
RefreshPorts();
ports.SelectedIndex = 0;
Click("Connect");
WaitFor(() => sim.OpenConfig != null && connect.Content?.ToString() == "Disconnect", "open before exit");
window.Close();
WaitFor(() => sim.OpenConfig == null, "window exit releases receiver");
Console.WriteLine($"Passed {assertions} checks.");
