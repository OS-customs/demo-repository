using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace TopIsland.UI;

public static class Ui
{
    public static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    public static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    public static SolidColorBrush B(uint argb) => B(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

    public static TextBlock Text(string text, double size, Brush fg, FontWeight weight, FontFamily? family = null,
        double opacity = 1.0, TextWrapping wrap = TextWrapping.NoWrap, TextTrimming trimming = TextTrimming.CharacterEllipsis, double lineHeight = 0)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = fg,
            FontWeight = weight,
            FontFamily = family ?? TextFont,
            Opacity = opacity,
            TextWrapping = wrap,
            TextTrimming = trimming,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        if (lineHeight > 0) tb.LineHeight = lineHeight;
        TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(tb, TextRenderingMode.Grayscale);
        return tb;
    }

    public static Border Round(Brush bg, double radius, UIElement? child = null, Thickness? padding = null, Brush? border = null, double borderThickness = 0)
    {
        var b = new Border
        {
            Background = bg,
            CornerRadius = new CornerRadius(radius),
            Child = child,
            BorderBrush = border,
            BorderThickness = new Thickness(border == null ? 0 : borderThickness),
            SnapsToDevicePixels = true,
        };
        if (padding.HasValue) b.Padding = padding.Value;
        return b;
    }

    public static Border Pressable(UIElement child, Action onClick, Brush normalBg, Brush hoverBg, double radius,
        Thickness? padding = null, Brush? border = null, double borderThickness = 0, double pressedScale = 0.96)
    {
        var b = new Border
        {
            Background = normalBg,
            CornerRadius = new CornerRadius(radius),
            Child = child,
            Cursor = Cursors.Hand,
            BorderBrush = border,
            BorderThickness = new Thickness(border == null ? 0 : borderThickness),
            SnapsToDevicePixels = true,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        if (padding.HasValue) b.Padding = padding.Value;
        b.MouseEnter += (_, _) => { if (hoverBg != null) b.Background = hoverBg; };
        b.MouseLeave += (_, _) => { if (normalBg != null) b.Background = normalBg; b.RenderTransform = Transform.Identity; };
        b.MouseLeftButtonDown += (_, e) =>
        {
            b.RenderTransform = new ScaleTransform(pressedScale, pressedScale);
            e.Handled = true;
        };
        b.MouseLeftButtonUp += (_, e) =>
        {
            b.RenderTransform = Transform.Identity;
            if (b.IsMouseOver) { onClick(); }
            e.Handled = true;
        };
        return b;
    }

    public static Border Padded(Border b, double leftRight, double topBottom)
    {
        b.Padding = new Thickness(leftRight, topBottom, leftRight, topBottom);
        return b;
    }

    public static ImageBrush ImageFill(ImageSource src)
    {
        return new ImageBrush(src) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
    }

    public static Border RoundImage(ImageSource? src, double size, double radius, Brush fallbackBg, UIElement? fallbackChild = null)
    {
        var b = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            Background = fallbackBg,
            ClipToBounds = true,
            SnapsToDevicePixels = true,
        };
        if (src != null)
        {
            b.Background = ImageFill(src);
        }
        else if (fallbackChild != null)
        {
            b.Child = fallbackChild;
        }
        return b;
    }

    public static Border CircleAvatar(ImageSource? img, string letter, Color color, double size)
    {
        var b = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = img != null ? ImageFill(img) : B(color),
            ClipToBounds = true,
            SnapsToDevicePixels = true,
        };
        if (img == null)
        {
            b.Child = new TextBlock
            {
                Text = string.IsNullOrEmpty(letter) ? "•" : letter.Substring(0, 1).ToUpperInvariant(),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = size * 0.44,
                FontFamily = DisplayFont,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
        }
        return b;
    }

    public static LinearGradientBrush Gradient(Color a, Color b, double angle = 90)
    {
        var br = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        br.GradientStops.Add(new GradientStop(a, 0));
        br.GradientStops.Add(new GradientStop(b, 1));
        br.Freeze();
        return br;
    }

    public static UIElement HLine(Brush brush, double height = 1, double marginV = 0)
    {
        return new Border { Height = height, Background = brush, Margin = new Thickness(0, marginV, 0, marginV), SnapsToDevicePixels = true };
    }

    public static StackPanel Stack(Orientation o, double spacing, params UIElement[] children)
    {
        var sp = new StackPanel { Orientation = o };
        if (o == Orientation.Horizontal)
        {
            foreach (var c in children)
            {
                if (c is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 0, spacing, 0);
                sp.Children.Add(c);
            }
            if (sp.Children.Count > 0 && sp.Children[^1] is FrameworkElement last) last.Margin = new Thickness(0);
        }
        else
        {
            foreach (var c in children)
            {
                if (c is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 0, 0, spacing);
                sp.Children.Add(c);
            }
            if (sp.Children.Count > 0 && sp.Children[^1] is FrameworkElement last) last.Margin = new Thickness(0);
        }
        return sp;
    }
}

public sealed class ToggleSwitch : FrameworkElement
{
    private bool _checked;
    private double _anim;
    private double _animFrom;
    private bool _animating;
    private TimeSpan _animStart;
    private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            StartAnim();
        }
    }

    public event Action<bool>? Toggled;

    public Brush TrackBrush { get; set; } = Ui.B(Color.FromArgb(60, 255, 255, 255));
    public Brush AccentBrush { get; set; } = Brushes.OrangeRed;
    public Brush KnobOffBrush { get; set; } = Brushes.White;
    public Brush KnobOnBrush { get; set; } = Brushes.White;

    public ToggleSwitch()
    {
        Width = 42;
        Height = 24;
        Cursor = Cursors.Hand;
        Focusable = false;
        VerticalAlignment = VerticalAlignment.Center;
        // Карточка пересобирается и старые переключатели выпадают из дерева:
        // снимаем подписку на кадры, чтобы анимация не держала элемент в памяти.
        Unloaded += (_, _) =>
        {
            StopAnim();
            _anim = _animFrom = _checked ? 1 : 0;
        };
    }

    public void SetBrushes(Brush track, Brush accent, Brush knobOff, Brush knobOn)
    {
        TrackBrush = track; AccentBrush = accent; KnobOffBrush = knobOff; KnobOnBrush = knobOn;
        InvalidateVisual();
    }

    private void StopAnim()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    public void SetInitial(bool value)
    {
        // Раньше здесь только сбрасывался флаг _animating, а подписка на Rendering оставалась —
        // переключатель навсегда оставался в списке кадров и перерисовывался каждый кадр.
        StopAnim();
        _checked = value;
        _anim = _animFrom = value ? 1 : 0;
        InvalidateVisual();
    }

    private void StartAnim()
    {
        // Продолжаем с текущего положения, чтобы при быстром повторном клике ручка не прыгала.
        _animFrom = _anim;
        _animStart = _sw.Elapsed;
        _animating = true;
        CompositionTarget.Rendering -= OnFrame;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double t = Math.Clamp((_sw.Elapsed - _animStart).TotalMilliseconds / 170.0, 0, 1);
        double target = _checked ? 1 : 0;
        double eased = t * t * (3 - 2 * t);
        _anim = _animFrom + (target - _animFrom) * eased;
        InvalidateVisual();
        if (t >= 1)
        {
            _anim = target;
            _animating = false;
            CompositionTarget.Rendering -= OnFrame;
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(42, 24);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth <= 0 ? 42 : ActualWidth;
        double h = ActualHeight <= 0 ? 24 : ActualHeight;
        var trackColor = Lerp(((SolidColorBrush)TrackBrush).Color, ((SolidColorBrush)AccentBrush).Color, _anim);
        double r = h / 2;
        dc.DrawRoundedRectangle(Ui.B(trackColor), null, new Rect(0, 0, w, h), r, r);

        double knobSize = h - 6;
        double x0 = 3, x1 = w - 3 - knobSize;
        var knobColor = Lerp(((SolidColorBrush)KnobOffBrush).Color, ((SolidColorBrush)KnobOnBrush).Color, _anim);
        double kx = x0 + (x1 - x0) * _anim;
        dc.DrawEllipse(Ui.B(knobColor), null, new Point(kx + knobSize / 2, h / 2), knobSize / 2, knobSize / 2);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        IsChecked = !IsChecked;
        Toggled?.Invoke(IsChecked);
        e.Handled = true;
    }

    private static Color Lerp(Color a, Color b, double t)
        => Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}

public sealed class MiniSlider : FrameworkElement
{
    private const double Pad = 8;
    private double _value;
    private bool _dragging;
    private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();

    public double Minimum { get; set; } = 0;
    public double Maximum { get; set; } = 1;
    public Brush TrackBrush { get; set; } = Brushes.Gray;
    public Brush AccentBrush { get; set; } = Brushes.OrangeRed;
    public Brush ThumbBrush { get; set; } = Brushes.White;
    public event Action<double>? ValueChanged;
    public event Action? DragCompleted;
    public bool IsDragging => _dragging;

    public double Value
    {
        get => _value;
        set
        {
            double v = Math.Clamp(value, Minimum, Maximum);
            if (Math.Abs(v - _value) < 0.0005) return;
            _value = v;
            InvalidateVisual();
        }
    }

    public MiniSlider()
    {
        Height = 24;
        Cursor = Cursors.Hand;
        Focusable = false;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public void SetBrushes(Brush track, Brush accent, Brush thumb)
    {
        TrackBrush = track; AccentBrush = accent; ThumbBrush = thumb;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
        => new(double.IsNaN(Width) ? 200 : Width, 24);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth <= 0 ? 200 : ActualWidth;
        double h = ActualHeight <= 0 ? 24 : ActualHeight;
        double cy = h / 2;
        double t = Maximum > Minimum ? Math.Clamp((_value - Minimum) / (Maximum - Minimum), 0, 1) : 0;
        double x = Pad + t * (w - 2 * Pad);

        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(Pad, cy - 2.5, w - 2 * Pad, 5), 2.5, 2.5);
        if (x > Pad + 0.5)
            dc.DrawRoundedRectangle(AccentBrush, null, new Rect(Pad, cy - 2.5, x - Pad, 5), 2.5, 2.5);
        dc.DrawEllipse(ThumbBrush, new Pen(AccentBrush, 2.5), new Point(x, cy), 6, 6);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _dragging = true;
        CaptureMouse();
        UpdateFromX(e.GetPosition(this).X, true);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging && IsMouseCaptured) UpdateFromX(e.GetPosition(this).X, true);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
            DragCompleted?.Invoke();
        }
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        // Захват мыши может пропасть без MouseUp (переключение окна, Win+D и т. п.).
        // Раньше _dragging оставался true навсегда, и слайдер переставал синхронизироваться.
        if (_dragging)
        {
            _dragging = false;
            DragCompleted?.Invoke();
        }
    }

    private void UpdateFromX(double x, bool notify)
    {
        double w = ActualWidth <= 0 ? 200 : ActualWidth;
        double t = Math.Clamp((x - Pad) / Math.Max(1, w - 2 * Pad), 0, 1);
        double v = Minimum + t * (Maximum - Minimum);
        if (Math.Abs(v - _value) < 0.0001) return;
        _value = v;
        InvalidateVisual();
        if (notify) ValueChanged?.Invoke(v);
    }
}

public sealed class Ring : FrameworkElement
{
    private double _value;
    public double Size { get; set; } = 46;
    public double Thickness { get; set; } = 4;
    public Brush AccentBrush { get; set; } = Brushes.OrangeRed;
    public Brush TrackBrush { get; set; } = Brushes.Gray;

    public double Value
    {
        get => _value;
        set
        {
            double v = Math.Clamp(value, 0, 1);
            if (Math.Abs(v - _value) < 0.0008) return;
            _value = v;
            InvalidateVisual();
        }
    }

    public Ring()
    {
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public void SetBrushes(Brush accent, Brush track)
    {
        AccentBrush = accent; TrackBrush = track;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        double s = Math.Min(ActualWidth <= 0 ? Size : ActualWidth, ActualHeight <= 0 ? Size : ActualHeight);
        double th = Thickness;
        double r = (s - th) / 2;
        var c = new Point(s / 2, s / 2);
        dc.DrawEllipse(null, new Pen(TrackBrush, th), c, r, r);
        if (_value <= 0.001) return;
        if (_value >= 0.999)
        {
            dc.DrawEllipse(null, new Pen(AccentBrush, th) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, c, r, r);
            return;
        }
        int n = Math.Max(6, (int)Math.Ceiling(90 * _value));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int i = 0; i <= n; i++)
            {
                double t = _value * i / n;
                double ang = (-90 + 360 * t) * Math.PI / 180.0;
                var p = new Point(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang));
                if (i == 0) ctx.BeginFigure(p, false, false);
                else ctx.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, new Pen(AccentBrush, th) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geo);
    }
}
