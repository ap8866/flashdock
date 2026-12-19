using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FlashDock.Core;
using System.Globalization;

namespace FlashDock.Studio;

public sealed class ScopeTrace : Control
{
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.Parse("#29475F")));
    private static readonly Pen Mint = new(new SolidColorBrush(Color.Parse("#68E7C8")), 1.8);
    private static readonly Pen Blue = new(new SolidColorBrush(Color.Parse("#8DCBFF")), 1.8);
    private SignalFrame? frame;

    internal int? First { get; set; }
    internal int? Second { get; set; }
    internal event Action<int>? Picked;

    public ScopeTrace()
    {
        PointerPressed += (_,e) =>
        {
            if (frame == null || Bounds.Width <= 74) return;
            double fraction = (e.GetPosition(this).X-46)/(Bounds.Width-74);
            if (fraction is >= 0 and <= 1)
                Picked?.Invoke(Math.Min(frame.Codes.Length-1,(int)Math.Round(fraction*frame.Codes.Length)));
        };
    }

    internal void Update(SignalFrame value)
    {
        frame = value;
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        if (frame is not { } f) return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(Bounds.Size));
        double w = Bounds.Width-74, h = Bounds.Height-46;
        if (w < 1 || h < 1) return;
        const double left = 46, top = 14;
        void Label(string text, double x, double y)
        {
            var label = new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                Typeface.Default,12,Brushes.LightGray);
            dc.DrawText(label,new Point(x-label.Width/2,y-label.Height/2));
        }
        for (int i=0; i<=10; i++)
        {
            double x = left+w*i/10;
            dc.DrawLine(GridPen,new(x,top),new(x,top+h));
            if (i%2 == 0) Label(i.ToString(),x,top+h+17);
        }
        int lanes = Math.Max(1,f.Labels.Length);
        int rows = f.Model.Analogue ? 6 : lanes;
        for (int row=0; row<=rows; row++)
        {
            double y = top+h*row/rows;
            dc.DrawLine(GridPen,new(left,y),new(left+w,y));
            if (f.Model.Analogue) Label($"{3.3*(rows-row)/rows:0.##}",19,y);
            else if (row<rows) Label(f.Labels[row],19,y+h/(2*rows));
        }
        for (int bit=0; bit<lanes; bit++)
        {
            double Y(int i) => top + (f.Model.Analogue ? h*(1-f.Volts[i]/3.3) :
                h*(bit + ((f.Codes[i] & (1<<bit)) == 0 ? 0.8 : 0.2))/lanes);
            var path = new StreamGeometry();
            using (var ctx = path.Open())
            {
                double y = Y(0);
                ctx.BeginFigure(new(left,y),false);
                for (int i=1; i<f.Codes.Length; i++)
                {
                    double next = Y(i);
                    if (next == y) continue;
                    double x = left+w*i/f.Codes.Length;
                    ctx.LineTo(new(x,y));
                    ctx.LineTo(new(x,next));
                    y = next;
                }
                ctx.LineTo(new(left+w,y));
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null,bit%2 == 0 ? Mint : Blue,path);
        }
        void Marker(int? index, string name, IBrush color)
        {
            if (!index.HasValue) return;
            double x = left+w*index.Value/f.Codes.Length;
            dc.DrawLine(new Pen(color,1.5),new(x,top),new(x,top+h));
            Label(name,x,6);
        }
        Marker(First,"1",Brushes.Gold);
        Marker(Second,"2",Brushes.Coral);
    }
}
