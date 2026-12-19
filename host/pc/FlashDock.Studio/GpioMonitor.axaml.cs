using System.Buffers.Binary;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using FlashDock.Studio.Serial;

namespace FlashDock.Studio;

public partial class GpioMonitor : Window
{
    private bool pulseRequested;
    private bool paused;
    internal int Samples { get; private set; }
    internal byte State { get; private set; }

    public GpioMonitor() => InitializeComponent();

    private void PulseClick(object? sender, RoutedEventArgs e)
    {
        pulseRequested = true;
        Pulse.IsEnabled = false;
    }

    private void PauseClick(object? sender, RoutedEventArgs e)
    {
        paused = !paused;
        pulseRequested = false;
        Pause.Content = paused ? "Resume" : "Pause";
        Pulse.IsEnabled = !paused && Samples > 0;
    }

    internal async Task Monitor(ReceiveWindow buffer, bool stm, string port, CancellationToken session)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(session);
        void OnClose(object? sender, EventArgs e) => lifetime.Cancel();
        Closed += OnClose;
        Title = Heading.Text = $"GPIO  /  {(stm ? "STM32H563" : "nRF5340")}  ·  {port}";
        Trace.Labels = stm ? ["PE7","PE8","USER","Green","Red"] : ["P1.06","P1.07","Button 1","LED 1","LED 3"];
        Hint.Text = "Unconnected inputs can float. Only the onboard indicator is driven. Short pulses can be missed. " +
            "Use the UART recorder to save the raw exchange.";
        var token = lifetime.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!paused)
                {
                    if (buffer.Armed || buffer.Repeating)
                        throw new InvalidOperationException("Disable automatic replies and repeat before monitoring.");
                    bool pulse = pulseRequested;
                    pulseRequested = false;
                    byte[] data = await buffer.Bench.Request(buffer,8,pulse ? [1] : [],token);
                    token.ThrowIfCancellationRequested();
                    if (data.Length != 6 || data[0] != (stm ? 1 : 2) || data[1] > 31)
                        throw new InvalidDataException("GPIO read failed or board identity changed.");
                    uint tick = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(2));
                    State = data[1];
                    Trace.Append(tick,State);
                    Details.Text = $"{++Samples} samples   •   Board time {tick} ms   •   " +
                        ((State & 4) != 0 ? "Button pressed" : "Button released") +
                        ((State & 16) != 0 ? "   •   Indicator on" : "   •   Indicator off");
                    Pulse.IsEnabled = !paused && !pulseRequested;
                }
                await Task.Delay(100,token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            Closed -= OnClose;
            if (IsVisible) Close();
        }
    }
}

public sealed class GpioTrace : Control
{
    internal string[] Labels { get; set; } = [];
    private readonly Queue<(uint Tick, byte Bits)> points = new();
    private const uint SpanMs = 10000;
    private uint latest;
    private static readonly Pen Line = new(new SolidColorBrush(Color.Parse("#68E7C8")),2);
    private static readonly Pen GridLine = new(new SolidColorBrush(Color.Parse("#29475F")));

    internal void Append(uint tick, byte bits)
    {
        latest = tick;
        while (points.Count >= 128 || points.Count > 0 && unchecked(tick-points.Peek().Tick) > SpanMs)
            points.Dequeue();
        points.Enqueue((tick,bits));
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        if (Labels.Length == 0) return;
        double width = Bounds.Width-148, height = (Bounds.Height-24)/Labels.Length;
        if (width <= 0 || height <= 0) return;
        void Text(string s,double x,double y) => dc.DrawText(new FormattedText(s,CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,Typeface.Default,13,Brushes.White),new Point(x,y));
        for (int i=0;i<=5;i++)
        {
            double x=82+width*i/5;
            dc.DrawLine(GridLine,new(x,0),new(x,height*Labels.Length));
            Text(i==5 ? "Now" : $"{i*2-10} s",x-12,height*Labels.Length+4);
        }
        for (int bit=0;bit<Labels.Length;bit++)
        {
            double middle=(bit+0.5)*height;
            Text(Labels[bit],4,middle-8);
            Point? previous=null;
            foreach (var p in points)
            {
                double x=82+width*(1-unchecked(latest-p.Tick)/(double)SpanMs);
                var next=new Point(x,middle+height*((p.Bits & (1<<bit))==0 ? 0.26 : -0.26));
                // Leave a gap across pauses and slow host responses.
                if (previous is { } start && next.X-start.X <= width*0.05)
                {
                    var edge=new Point(x,start.Y);
                    dc.DrawLine(Line,start,edge);
                    dc.DrawLine(Line,edge,next);
                }
                previous=next;
            }
            if (previous is { } end)
            {
                dc.DrawEllipse(Line.Brush,null,end,3,3);
                bool active = end.Y < middle;
                string state = bit switch
                {
                    0 or 1 => active ? "HIGH" : "LOW",
                    2 => active ? "Down" : "Up",
                    _ => active ? "On" : "Off"
                };
                Text(state,width+96,middle-8);
            }
        }
    }
}
