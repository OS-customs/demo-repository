using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TopIsland.UI;

public sealed class EqBars : FrameworkElement
{
    private bool _active;
    private double _phase;
    private readonly DispatcherTimer _timer;
    public Brush BarBrush { get; set; } = Brushes.OrangeRed;

    public EqBars()
    {
        IsHitTestVisible = false;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(55) };
        _timer.Tick += (_, _) => { _phase += 0.62; InvalidateVisual(); };
        Unloaded += (_, _) => _timer.Stop();
        Loaded += (_, _) => { if (_active) _timer.Start(); };
    }

    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            if (value) _timer.Start();
            else { _timer.Stop(); _phase = 0; InvalidateVisual(); }
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(22, 18);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth <= 0 ? 22 : ActualWidth;
        double h = ActualHeight <= 0 ? 18 : ActualHeight;
        const int n = 4;
        double gap = 2.2;
        double bw = (w - gap * (n - 1)) / n;
        double[] baseH = { 0.34, 0.62, 0.46, 0.30 };
        double[] speed = { 1.0, 1.37, 1.73, 1.19 };
        for (int i = 0; i < n; i++)
        {
            double f = _active ? 0.24 + 0.76 * Math.Abs(Math.Sin(_phase * speed[i] + i * 1.7)) : baseH[i];
            double bh = Math.Max(3, h * Math.Clamp(f, 0, 1));
            double x = i * (bw + gap);
            dc.DrawRoundedRectangle(BarBrush, null, new Rect(x, h - bh, bw, bh), bw / 2, bw / 2);
        }
    }
}
