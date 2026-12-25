using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TopIsland.UI;

/// <summary>Пятиосевой радар эффективности (Мощность · Процессор · ГП · Шум · Температура) в стиле центра MECHREVO.</summary>
public sealed class RadarChart : FrameworkElement
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private string[] _labels = { "Мощность", "Процессор", "ГП", "Шум", "Температура" };
    private readonly double[] _from = { 0, 0, 0, 0, 0 };
    private readonly double[] _to = { 0, 0, 0, 0, 0 };
    private readonly double[] _cur = { 0, 0, 0, 0, 0 };
    private bool _animating;
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private TimeSpan _animStart;

    private Color _accent = Color.FromRgb(0xFF, 0x6A, 0x5C);
    private Color _text = Colors.White;
    private Color _sub = Colors.Gray;
    private Color _grid = Colors.DimGray;

    public RadarChart()
    {
        IsHitTestVisible = false;
        Width = 404;
        Height = 196;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    public string[] Labels
    {
        get => _labels;
        set { if (value != null && value.Length == 5) { _labels = value; InvalidateVisual(); } }
    }

    public void SetBrushes(Brush accent, Brush sub, Brush grid, Brush text)
    {
        if (accent is SolidColorBrush sa) _accent = sa.Color;
        if (sub is SolidColorBrush ss) _sub = ss.Color;
        if (grid is SolidColorBrush sg) _grid = sg.Color;
        if (text is SolidColorBrush st) _text = st.Color;
        InvalidateVisual();
    }

    public void SetValues(double[] values, bool animate = true)
    {
        if (values == null || values.Length != 5) return;
        bool same = true;
        for (int i = 0; i < 5; i++)
        {
            if (Math.Abs(_to[i] - values[i]) > 0.001) { same = false; break; }
        }
        if (same) return;
        for (int i = 0; i < 5; i++)
        {
            _from[i] = _cur[i];
            _to[i] = Math.Clamp(values[i], 0, 1);
        }
        if (!animate || !IsLoaded)
        {
            for (int i = 0; i < 5; i++) _cur[i] = _to[i];
            _animating = false;
            InvalidateVisual();
            return;
        }
        _animStart = _sw.Elapsed;
        if (!_animating)
        {
            _animating = true;
            CompositionTarget.Rendering += OnFrame;
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!IsLoaded)
        {
            for (int i = 0; i < 5; i++) _cur[i] = _to[i];
            _animating = false;
            CompositionTarget.Rendering -= OnFrame;
            InvalidateVisual();
            return;
        }
        double t = Math.Clamp((_sw.Elapsed - _animStart).TotalMilliseconds / 340.0, 0, 1);
        double ease = 1 - Math.Pow(1 - t, 3);
        for (int i = 0; i < 5; i++) _cur[i] = _from[i] + (_to[i] - _from[i]) * ease;
        InvalidateVisual();
        if (t >= 1)
        {
            _animating = false;
            CompositionTarget.Rendering -= OnFrame;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
        => new(double.IsNaN(Width) ? 404 : Width, double.IsNaN(Height) ? 196 : Height);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth <= 0 ? Width : ActualWidth;
        double h = ActualHeight <= 0 ? Height : ActualHeight;
        double cx = w * 0.5;
        double r = Math.Min(w * 0.30, (h - 46) / 1.809);
        if (r < 8) return;
        double cy = 24 + r;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (dpi < 0.5) dpi = 1.0;

        Point Axis(double radius, int i)
        {
            double ang = (-90 + i * 72) * Math.PI / 180.0;
            return new Point(cx + radius * Math.Cos(ang), cy + radius * Math.Sin(ang));
        }

        StreamGeometry Polygon(double radius)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(Axis(radius, 0), true, true);
                for (int i = 1; i < 5; i++) ctx.LineTo(Axis(radius, i), true, true);
            }
            g.Freeze();
            return g;
        }

        // сетка: 4 кольца и лучи
        var gridPen = new Pen(Ui.B(_grid), 1.0);
        gridPen.Freeze();
        var ringFill = Ui.B(ThemeRuntime.WithAlpha(_text, 0.025));
        dc.DrawGeometry(ringFill, gridPen, Polygon(r));
        for (int ring = 3; ring >= 1; ring--)
            dc.DrawGeometry(null, gridPen, Polygon(r * ring / 4.0));
        for (int i = 0; i < 5; i++)
            dc.DrawLine(gridPen, new Point(cx, cy), Axis(r, i));

        // подписи осей
        var typeface = new Typeface(Ui.TextFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var subBrush = Ui.B(_sub);
        for (int i = 0; i < 5; i++)
        {
            var ft = new FormattedText(_labels[i], Ru, FlowDirection.LeftToRight, typeface, 10.5, subBrush, dpi);
            var v = Axis(r, i);
            double x, y;
            switch (i)
            {
                case 0: // сверху по центру
                    x = v.X - ft.Width / 2;
                    y = v.Y - 5 - ft.Height;
                    break;
                case 1: // справа сверху
                case 2: // справа снизу
                    x = v.X + 8;
                    y = v.Y - ft.Height / 2;
                    break;
                default: // слева (3 — снизу, 4 — сверху)
                    x = v.X - 8 - ft.Width;
                    y = v.Y - ft.Height / 2;
                    break;
            }
            x = Math.Clamp(x, 1, Math.Max(1, w - ft.Width - 1));
            y = Math.Clamp(y, 0, Math.Max(0, h - ft.Height));
            dc.DrawText(ft, new Point(x, y));
        }

        // многоугольник значений
        const double minR = 0.055;
        var val = new StreamGeometry();
        using (var ctx = val.Open())
        {
            ctx.BeginFigure(Axis(r * Math.Max(minR, _cur[0]), 0), true, true);
            for (int i = 1; i < 5; i++) ctx.LineTo(Axis(r * Math.Max(minR, _cur[i]), i), true, true);
        }
        val.Freeze();
        var fill = Ui.B(ThemeRuntime.WithAlpha(_accent, 0.22));
        var stroke = new Pen(Ui.B(_accent), 2.0) { LineJoin = PenLineJoin.Round };
        stroke.Freeze();
        dc.DrawGeometry(fill, stroke, val);

        var dotFill = Ui.B(_text);
        var dotStroke = new Pen(Ui.B(_accent), 1.8);
        dotStroke.Freeze();
        for (int i = 0; i < 5; i++)
        {
            var pt = Axis(r * Math.Max(minR, _cur[i]), i);
            dc.DrawEllipse(dotFill, dotStroke, pt, 3.0, 3.0);
        }
    }
}
