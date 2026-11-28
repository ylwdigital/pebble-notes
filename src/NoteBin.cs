using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace PebbleNotes;

/// <summary>
/// What shows at the side of the screen while a sticky note is dragged towards it: a red glow and
/// a bin, faint as the note gets close, then a ring that fills over the second and a half it has
/// to be held there. Clicks pass straight through it.
/// </summary>
sealed class NoteBin : Window
{
    const double W = 170, H = 300, Badge = 64, Ring = 76;
    static readonly Color Red = Color.FromRgb(0xF0, 0x4E, 0x5A);

    readonly RadialGradientBrush _glow;
    readonly Rectangle _glowShape;
    readonly Grid _badge;
    readonly ScaleTransform _badgeScale = new(0.85, 0.85);
    readonly Path _ring = new() { Stroke = new SolidColorBrush(Red), StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    readonly TextBlock _label;
    int _side;
    Action? _fade;

    public NoteBin()
    {
        Title = "Pebble Notes bin";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        Width = W;
        Height = H;
        IsHitTestVisible = false;
        Opacity = 0;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            // tool window, can't be activated, clicks go through
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr((ex | Native.WS_EX_TOOLWINDOW | 0x8000000 | 0x20) & ~Native.WS_EX_APPWINDOW));
        };

        _glow = new RadialGradientBrush
        {
            RadiusX = 1, RadiusY = 0.5,
            GradientStops =
            {
                new GradientStop(NotePaper.Alpha(Red, 0.55), 0),
                new GradientStop(NotePaper.Alpha(Red, 0.18), 0.5),
                new GradientStop(NotePaper.Alpha(Red, 0), 1),
            },
        };
        _glowShape = new Rectangle { Fill = _glow };

        var disc = new Ellipse
        {
            Width = Badge, Height = Badge,
            Fill = (Brush)Application.Current.FindResource("GlassFill"),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.5 },
        };
        var track = new Ellipse { Width = Ring, Height = Ring, Stroke = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), StrokeThickness = 4 };
        var icon = new TextBlock
        {
            Text = "", // Delete (bin)
            FontFamily = (FontFamily)Application.Current.FindResource("Icons"),
            FontSize = 26,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _ring.Width = _ring.Height = Ring;
        _badge = new Grid
        {
            Width = Ring, Height = Ring,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _badgeScale,
            Children = { disc, track, _ring, icon },
        };
        _label = new TextBlock
        {
            Text = "Hold to delete",
            FontFamily = (FontFamily)Application.Current.FindResource("Ui"),
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Direction = 270, Opacity = 0.7 },
        };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _badge, _label } };
        Content = new Grid { Children = { _glowShape, stack } };
        stack.Margin = new Thickness(0, 0, 0, 0);
        _stack = stack;
    }

    readonly StackPanel _stack;

    /// <summary>A note is getting close to a side (closeness 0..1): the bin shows faintly there.</summary>
    public void Near(int side, (double top, double bottom) note, double closeness)
    {
        if (closeness <= 0) { Away(); return; }
        Place(side, note);
        StopFade();
        Opacity = 0.55 * closeness;
        _badgeScale.ScaleX = _badgeScale.ScaleY = 0.8 + 0.1 * closeness;
        _label.Text = "Hold here to delete";
        SetRing(0);
    }

    /// <summary>A note is held at the side; progress runs 0..1 over the hold time.</summary>
    public void Holding(int side, (double top, double bottom) note, double progress)
    {
        Place(side, note);
        StopFade();
        Opacity = 1;
        _badgeScale.ScaleX = _badgeScale.ScaleY = 1 + 0.06 * Math.Sin(progress * Math.PI * 6) * progress;
        _label.Text = "Keep holding…";
        SetRing(progress);
    }

    /// <summary>The note's gone: the bin gives a little pop and fades.</summary>
    public void Done()
    {
        SetRing(1);
        _label.Text = "Deleted";
        StopFade();
        double from = Opacity;
        _fade = NotePaper.Tween(420, t =>
        {
            _badgeScale.ScaleX = _badgeScale.ScaleY = 1 + 0.25 * t;
            Opacity = from * (1 - t);
        }, NotePaper.EaseIn, Hide);
    }

    public void Away()
    {
        if (!IsVisible || _fade != null) return;
        double from = Opacity;
        _fade = NotePaper.Tween(180, t => Opacity = from * (1 - t), NotePaper.EaseOut, Hide);
    }

    void StopFade()
    {
        _fade?.Invoke();
        _fade = null;
        if (!IsVisible) Show();
    }

    new void Hide() { _fade = null; base.Hide(); }

    /// <summary>At the given side, just above the note (or below it if there's no room), so the writing stays readable.</summary>
    void Place(int side, (double top, double bottom) note)
    {
        double screenW = SystemParameters.PrimaryScreenWidth, screenH = SystemParameters.PrimaryScreenHeight;
        const double reach = 72; // from the bin's centre to the top of its badge / bottom of its label
        double y = note.top - reach >= 4 ? note.top - reach : note.bottom + reach;
        double left = side < 0 ? 0 : screenW - W;
        double top = Math.Clamp(y - H / 2, -H / 2 + reach, screenH - H / 2 - reach);
        if (Left != left) Left = left;
        if (Top != top) Top = top;
        if (_side != side)
        {
            _side = side;
            _glow.Center = _glow.GradientOrigin = new Point(side < 0 ? 0 : 1, 0.5);
            // the bin sits a little in from the edge it's on
            _stack.HorizontalAlignment = side < 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _stack.Margin = side < 0 ? new Thickness(26, 0, 0, 0) : new Thickness(0, 0, 26, 0);
        }
    }

    /// <summary>The red arc round the bin, clockwise from the top.</summary>
    void SetRing(double progress)
    {
        double r = Ring / 2 - 2, c = Ring / 2;
        if (progress <= 0.001) { _ring.Data = null; return; }
        if (progress >= 0.999) { _ring.Data = new EllipseGeometry(new Point(c, c), r, r); return; }
        double angle = progress * 2 * Math.PI;
        var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
        var figure = new PathFigure(new Point(c, c - r), new PathSegment[]
        {
            new ArcSegment(end, new Size(r, r), 0, progress > 0.5, SweepDirection.Clockwise, true),
        }, false);
        _ring.Data = new PathGeometry(new[] { figure });
    }
}
