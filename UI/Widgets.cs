using System;
using System.Windows;
using System.Windows.Media;

namespace TopIsland.UI;

public sealed class ProgressBarLite : FrameworkElement
{
    private double _value;
    public double BarHeight { get; set; } = 5;
    public Brush TrackBrush { get; set; } = Brushes.Gray;
    public Brush FillBrush { get; set; } = Brushes.OrangeRed;

    public double Value => _value;

    public ProgressBarLite()
    {
        IsHitTestVisible = false;
        Height = 5;
    }

    public void SetValue(double v)
    {
        v = Math.Clamp(v, 0, 1);
        if (Math.Abs(v - _value) < 0.0004) return;
        _value = v;
        InvalidateVisual();
    }

    public void SetBrushes(Brush track, Brush fill)
    {
        TrackBrush = track;
        FillBrush = fill;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 120 : availableSize.Width;
        return new Size(w, BarHeight);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth <= 0 ? 100 : ActualWidth;
        double h = BarHeight;
        double r = h / 2;
        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, 0, w, h), r, r);
        double fw = w * _value;
        if (fw > 1.0)
            dc.DrawRoundedRectangle(FillBrush, null, new Rect(0, 0, Math.Max(fw, h), h), r, r);
    }
}

public sealed class WeatherGlyph : FrameworkElement
{
    public string Category { get; set; } = "sun"; // задаётся через SetCategory
    public double Size { get; set; } = 40;

    public static readonly Brush SunBrush = Ui.B(Color.FromRgb(0xFF, 0xC8, 0x3D));
    public static readonly Brush RainBrush = Ui.B(Color.FromRgb(0x5A, 0xB8, 0xFF));
    public static readonly Brush SnowBrush = Ui.B(Color.FromRgb(0xBF, 0xE3, 0xFF));
    public static readonly Brush BoltBrush = Ui.B(Color.FromRgb(0xFF, 0xD4, 0x3B));
    public static readonly Brush CloudBrush = Ui.B(Color.FromRgb(0xD5, 0xDA, 0xE6));
    public static readonly Brush CloudDarkBrush = Ui.B(Color.FromRgb(0x9B, 0xA4, 0xB8));

    public WeatherGlyph()
    {
        IsHitTestVisible = false;
        Width = 40;
        Height = 40;
    }

    public void SetCategory(string cat)
    {
        if (Category == cat) return;
        Category = cat;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        double s = Math.Min(ActualWidth <= 0 ? Size : ActualWidth, ActualHeight <= 0 ? Size : ActualHeight);
        double k = s / 24.0;
        Point P(double x, double y) => new(x * k, y * k);

        void Rays(double cx, double cy, double r1, double r2, double width, int count = 8, double offsetDeg = 0)
        {
            var pen = new Pen(SunBrush, width * k) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            for (int i = 0; i < count; i++)
            {
                double a = (offsetDeg + i * 360.0 / count) * Math.PI / 180.0;
                dc.DrawLine(pen, P(cx + r1 * Math.Cos(a), cy + r1 * Math.Sin(a)), P(cx + r2 * Math.Cos(a), cy + r2 * Math.Sin(a)));
            }
        }

        void Cloud(double dy, Brush? brush = null)
        {
            var b = brush ?? CloudBrush;
            dc.DrawEllipse(b, null, P(8.2, 13.6 + dy), 3.4 * k, 3.4 * k);
            dc.DrawEllipse(b, null, P(12.2, 11.0 + dy), 4.2 * k, 4.2 * k);
            dc.DrawEllipse(b, null, P(16.4, 13.0 + dy), 3.3 * k, 3.3 * k);
            dc.DrawRoundedRectangle(b, null, new Rect(6.2 * k, (12.6 + dy) * k, 12.4 * k, 4.6 * k), 2.3 * k, 2.3 * k);
        }

        switch (Category)
        {
            case "sun":
                Rays(12, 12, 7.4, 9.8, 2.1);
                dc.DrawEllipse(SunBrush, null, P(12, 12), 5.2 * k, 5.2 * k);
                break;
            case "partly":
                Rays(15.2, 8.6, 4.2, 5.7, 1.7, 8, 10);
                dc.DrawEllipse(SunBrush, null, P(15.2, 8.6), 3.2 * k, 3.2 * k);
                Cloud(1.6);
                break;
            case "cloud":
                Cloud(0);
                break;
            case "fog":
                Cloud(-2.2, CloudDarkBrush);
                var fpen = new Pen(CloudBrush, 1.9 * k) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawLine(fpen, P(5.5, 18.6), P(16.5, 18.6));
                dc.DrawLine(fpen, P(8.0, 21.5), P(19.0, 21.5));
                break;
            case "rain":
                Cloud(-1.8);
                var rpen = new Pen(RainBrush, 2.0 * k) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawLine(rpen, P(8.3, 17.6), P(7.3, 21.0));
                dc.DrawLine(rpen, P(12.6, 17.6), P(11.6, 21.0));
                dc.DrawLine(rpen, P(16.9, 17.6), P(15.9, 21.0));
                break;
            case "snow":
                Cloud(-1.8);
                dc.DrawEllipse(SnowBrush, null, P(8.0, 19.0), 1.3 * k, 1.3 * k);
                dc.DrawEllipse(SnowBrush, null, P(12.4, 21.3), 1.3 * k, 1.3 * k);
                dc.DrawEllipse(SnowBrush, null, P(16.8, 19.0), 1.3 * k, 1.3 * k);
                break;
            case "thunder":
                Cloud(-1.8);
                var bolt = new StreamGeometry();
                using (var ctx = bolt.Open())
                {
                    ctx.BeginFigure(P(12.8, 15.8), true, true);
                    ctx.LineTo(P(9.4, 20.4), true, false);
                    ctx.LineTo(P(11.9, 20.4), true, false);
                    ctx.LineTo(P(10.5, 23.8), true, false);
                    ctx.LineTo(P(15.2, 19.0), true, false);
                    ctx.LineTo(P(12.5, 19.0), true, false);
                }
                bolt.Freeze();
                dc.DrawGeometry(BoltBrush, null, bolt);
                break;
            default:
                Cloud(0);
                break;
        }
    }
}
