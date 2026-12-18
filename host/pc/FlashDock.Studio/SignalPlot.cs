using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FlashDock.Studio.Serial;

namespace FlashDock.Studio;

public sealed class SignalPlot : Control
{
    private SignalPoint[] points = [];
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.Parse("#CBDBE7")), 1);
    private static readonly Pen TracePen = new(new SolidColorBrush(Color.Parse("#00766A")), 2);

    internal void Update(SignalPoint[] samples)
    {
        points = samples;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double w = Math.Max(0, Bounds.Width - 10), h = Math.Max(0, Bounds.Height - 10);
        for (int i = 0; i <= 4; i++)
        {
            double y = 5 + h * i / 4;
            context.DrawLine(GridPen, new Point(5,y), new Point(w+5,y));
        }
        if (points.Length == 0) return;
        decimal min = points.Min(p => p.Value), max = points.Max(p => p.Value);
        long duration = points[^1].TimeMs - points[0].TimeMs;
        Point? previous = null;
        for (int i = 0; i < points.Length; i++)
        {
            var sample = points[i];
            double t = duration == 0 ? (double)i / Math.Max(1,points.Length-1) :
                (double)(sample.TimeMs - points[0].TimeMs) / duration;
            double v = min == max ? 0.5 : (double)((max - sample.Value) / (max - min));
            var pos = new Point(5 + w * t, 5 + h * v);
            if (previous is { } start) context.DrawLine(TracePen, start, pos);
            if (points.Length < 64 || i == points.Length - 1)
                context.DrawEllipse(TracePen.Brush,null,pos,3,3);
            previous = pos;
        }
    }
}
