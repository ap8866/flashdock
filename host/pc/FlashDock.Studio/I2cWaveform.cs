using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FlashDock.Core;

namespace FlashDock.Studio;

public sealed class I2cWaveform : Control
{
    private static readonly Pen Clock = new(new SolidColorBrush(Color.Parse("#68E7C8")), 1.5);
    private static readonly Pen Data = new(new SolidColorBrush(Color.Parse("#8DCBFF")), 1.5);
    private IReadOnlyList<I2cSample>? samples;
    private I2cTransfer? transfer;

    public void Show(I2cCapture? capture, I2cTransfer? row)
    {
        samples = capture?.Samples;
        transfer = row;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (samples == null || transfer == null) return;
        int first = transfer.First, last = transfer.Last;
        double width = Bounds.Width - 14;
        if (width <= 0) return;
        var duration = transfer.DurationUs;
        double X(int i) => duration == 0 ? 7 : 7 + width * (double)((samples[i].TimeUs - transfer.TimeUs) / duration);
        void Draw(Pen pen, double y, Func<I2cSample,bool> high)
        {
            double Y(int i) => high(samples[i]) ? y : y + 20;
            var from = new Point(0, Y(first - 1));
            for (int i = first; i <= last; i++)
            {
                double x = X(i);
                var edge = new Point(x, from.Y);
                var next = new Point(x, Y(i));
                context.DrawLine(pen, from, edge);
                if (edge != next) context.DrawLine(pen, edge, next);
                from = next;
            }
            context.DrawLine(pen, from, new Point(Bounds.Width, from.Y));
        }
        Draw(Clock, 8, s => s.Scl);
        Draw(Data, 45, s => s.Sda);
    }
}
