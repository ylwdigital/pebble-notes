using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace PebbleNotes;

/// <summary>
/// The sticky notes: a small orb with a note on it (top-left of the desktop to start with; drag it
/// anywhere), which opens the pad while the mouse is over it. The pad opens towards the middle of
/// the screen, so it's always fully in view wherever the orb is. Grab the pad's top sheet and drag it away to make a
/// note; once it's down, the pad tucks away again. The top sheet's corner curls up a little, and
/// further under the mouse. The paper colours show under the pad; picking one changes the pad.
/// </summary>
sealed class NotePad : Window
{
    const double S = StickyNote.Size, M = 34;
    const int SheetCount = 10;
    const double Idle = 16, Hover = 30, Pressed = 42;

    /// <summary>Where the top sheet sits on screen (when the pad is open).</summary>
    public Point PaperAt { get; private set; }
    // The orb that opens it: its top-left corner on screen
    Point _orbAt = StickyNotes.OrbSpot ?? new Point(44, 44);
    const double OrbSize = 46, PadGap = 18, SwatchBand = 54;
    readonly FrameworkElement _orb, _orbHit;
    double _padRise; // which way the pad slides as it opens: down from an orb above it, up from one below
    bool _orbPressed, _orbMoving;
    Point _orbPressAt;
    Point _orbWindowAt;
    // The pad and its colour row, drawn relative to the paper at (M, M), placed beside the orb
    readonly Canvas _padLayer = new();
    readonly ScaleTransform _padScale = new(1, 1);
    readonly TranslateTransform _padShift = new();
    readonly ScaleTransform _orbScale = new(1, 1);
    readonly Ellipse _orbFill = new();
    readonly UIElement _orbGlow;
    readonly NotePaper.Sheet _icon;
    double _open;
    Action? _openTween;
    /// <summary>Out of its orb (or a sheet is being peeled off it).</summary>
    public bool IsOpen => _open > 0.5 || _pressed;

    readonly NotePaper.Sheet _top;
    readonly Path _flap = new();
    readonly PathGeometry _flapShape = new(), _topClip = new();
    readonly GradientStop _flapFold = new(), _flapMid = new() { Offset = 0.4 }, _flapTip = new() { Offset = 1 };
    readonly LinearGradientBrush _flapFill;
    readonly List<(SolidColorBrush fill, SolidColorBrush edge, int depth)> _stack = new();
    readonly Border _swatchHost = new() { Opacity = 0, IsHitTestVisible = false };
    readonly DispatcherTimerHide _close;

    double _peel = Idle;
    Action? _peelTween;
    bool _pressed;
    Point _pressAt;
    StickyNote? _peeling;

    public NotePad()
    {
        Title = "Pebble Notes pad";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        DesktopLayer.Attach(this);

        var colour = NotePaper.Of(StickyNotes.PadColour);
        var root = _padLayer;

        // Hit area joining the pad to its colour row, so moving between them doesn't count as leaving
        root.Children.Add(At(new Rectangle { Width = S + 12, Height = S + 70, Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) }, M - 6, M));

        // Shadows: soft under the whole block, and a tight one where it touches down
        root.Children.Add(At(new Rectangle
        {
            Width = S + 4, Height = S + 10, RadiusX = 4, RadiusY = 4,
            Fill = new SolidColorBrush(Color.FromArgb(96, 10, 6, 20)),
            Effect = new BlurEffect { Radius = 16 },
        }, M + 2, M + 8));
        root.Children.Add(At(new Rectangle
        {
            Width = S + 3, Height = S + 12,
            Fill = new SolidColorBrush(Color.FromArgb(110, 10, 6, 20)),
            Effect = new BlurEffect { Radius = 3 },
        }, M + 0.5, M + 2));

        // The sheets underneath, seen as a stack of thin edges along the bottom and right
        for (int i = SheetCount; i >= 1; i--)
        {
            var fill = new SolidColorBrush();
            var edge = new SolidColorBrush();
            _stack.Add((fill, edge, i));
            root.Children.Add(At(new Rectangle { Width = S, Height = S, Fill = fill, Stroke = edge, StrokeThickness = 0.6 }, M + i * 0.35, M + i * 1.2));
        }

        // The top sheet, with its curled corner cut away and the curl drawn over it
        _top = new NotePaper.Sheet(S, colour, curl: false) { Clip = _topClip, Cursor = Cursors.Hand };
        root.Children.Add(At(_top, M, M));
        _flapFill = new LinearGradientBrush(new GradientStopCollection { _flapFold, _flapMid, _flapTip }) { MappingMode = BrushMappingMode.Absolute };
        _flap.Fill = _flapFill;
        _flap.Data = _flapShape;
        _flap.Cursor = Cursors.Hand;
        _flap.Effect = new DropShadowEffect { Color = Color.FromRgb(20, 10, 0), Direction = 135, ShadowDepth = 2.5, BlurRadius = 7, Opacity = 0.32 };
        root.Children.Add(At(_flap, M, M));

        // Paper colours, shown while the mouse is over the pad
        root.Children.Add(At(_swatchHost, M, M + S + 26));
        _swatchHost.Width = S;
        _swatchHost.Opacity = 1;
        _swatchHost.IsHitTestVisible = true;

        // The orb: glass, with a little note in the pad's colour on it
        _icon = new NotePaper.Sheet(21, colour, curl: false);
        var lines = new StackPanel { Width = 21, Height = 21 };
        foreach (var w in new[] { 13.0, 10, 12 })
            lines.Children.Add(new Rectangle
            {
                Width = w, Height = 1.4, Margin = new Thickness(4, w == 13 ? 6 : 2.4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Fill = new SolidColorBrush(NotePaper.Alpha(NotePaper.Ink, 0.55)),
            });
        var icon = new Grid
        {
            Width = 21, Height = 21, IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(-7),
            Effect = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 1, Direction = 290, Opacity = 0.45 },
            Children = { _icon, lines },
        };
        _orbFill.Fill = (Brush)Application.Current.FindResource("OrbFill");
        _orbFill.Opacity = 0.9;
        _orbGlow = new Ellipse
        {
            Margin = new Thickness(-15), Opacity = 0, IsHitTestVisible = false,
            Fill = new RadialGradientBrush(Color.FromArgb(0x70, 0x9B, 0x7B, 0xFF), Color.FromArgb(0, 0x9B, 0x7B, 0xFF)),
        };
        var orb = _orb = new Grid
        {
            Width = OrbSize, Height = OrbSize, IsHitTestVisible = false,
            Background = Brushes.Transparent,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _orbScale,
            Children =
            {
                _orbGlow, _orbFill,
                new Ellipse
                {
                    Margin = new Thickness(OrbSize * 0.08, OrbSize * 0.05, OrbSize * 0.08, OrbSize * 0.45),
                    Fill = (Brush)Application.Current.FindResource("OrbSheen"), IsHitTestVisible = false,
                },
                icon,
            },
        };
        // Nearly-clear rather than clear round the orb: Windows lets clicks through fully clear pixels
        // (it's on top of the orb and takes its mouse: hover, click and drag)
        var orbHit = _orbHit = new Ellipse { Width = OrbSize + 8, Height = OrbSize + 8, Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.Hand };

        // The pad grows out of the orb
        _padLayer.RenderTransform = new TransformGroup { Children = { _padScale, _padShift } };
        var top = new Canvas { Children = { _padLayer, orb, orbHit } };
        Content = top;
        Layout();
        SetOpen(0);
        Recolour(colour, false);
        SetPeel(Idle);
        BuildSwatches();

        // Over the orb opens the pad; it closes a moment after the mouse leaves both
        _close = new DispatcherTimerHide(TimeSpan.FromMilliseconds(450), () => { if (!_pressed && !top.IsMouseOver) OpenPad(false); });
        orbHit.MouseEnter += (_, _) => { _close.Cancel(); if (!_orbMoving) OpenPad(true); };
        orbHit.MouseLeftButtonDown += OrbPress;
        orbHit.MouseMove += OrbMove;
        orbHit.MouseLeftButtonUp += OrbRelease;
        orbHit.LostMouseCapture += (_, _) => OrbDrop();
        orbHit.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(); };
        top.MouseEnter += (_, _) => _close.Cancel();
        top.MouseLeave += (_, _) => { if (!_pressed) _close.Start(); };

        foreach (UIElement grab in new UIElement[] { _top, _flap })
        {
            grab.MouseEnter += (_, _) => { if (!_pressed) PeelTo(Hover); };
            grab.MouseLeave += (_, _) => { if (!_pressed) PeelTo(Idle); };
            grab.MouseLeftButtonDown += Press;
            grab.MouseMove += Move;
            grab.MouseLeftButtonUp += Release;
            grab.LostMouseCapture += (_, _) => Finish();
        }
    }

    /// <summary>Right-click on the orb: start with Windows, the notes folder, quit.</summary>
    void ShowMenu()
    {
        _close.Cancel();
        OpenPad(false);
        var startup = MenuItem(AutoStart.IsOn ? "" : "", "Start with Windows", () => AutoStart.Set(!AutoStart.IsOn));
        var folder = MenuItem("", "Open notes folder", () =>
        {
            try
            {
                System.IO.Directory.CreateDirectory(StickyNotes.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(StickyNotes.Folder) { UseShellExecute = true });
            }
            catch { }
        });
        var quit = MenuItem("", "Quit Pebble Notes", () => Application.Current.Shutdown());
        var menu = new ContextMenu
        {
            PlacementTarget = _orbHit,
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            Items = { startup, folder, new Separator { Style = (Style)Application.Current.FindResource("MenuSeparator") }, quit },
        };
        menu.IsOpen = true;
    }

    static MenuItem MenuItem(string glyph, string label, Action click)
    {
        var item = new MenuItem
        {
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = glyph, Width = 16, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = label, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        item.Click += (_, _) => click();
        return item;
    }

    static UIElement At(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); return e; }

    /// <summary>
    /// Fits the window round the orb and the pad, with the pad on whichever side of the orb faces
    /// the middle of the screen: below it from the top half, above it from the bottom half, lined
    /// up with its left edge from the left half and its right edge from the right half.
    /// </summary>
    void Layout()
    {
        double screenW = SystemParameters.PrimaryScreenWidth, screenH = SystemParameters.PrimaryScreenHeight;
        var o = _orbAt = new Point(Math.Clamp(_orbAt.X, 4, screenW - OrbSize - 4), Math.Clamp(_orbAt.Y, 4, screenH - OrbSize - 4));
        bool right = o.X + OrbSize / 2 > screenW / 2, below = o.Y + OrbSize / 2 > screenH / 2;
        double paperX = right ? o.X + OrbSize - S : o.X;
        double paperY = below ? o.Y - PadGap - SwatchBand - S : o.Y + OrbSize + PadGap;
        // Keep the pad itself on screen too (an orb tight in a corner)
        paperX = Math.Clamp(paperX, 8, screenW - S - 8);
        paperY = Math.Clamp(paperY, 8, screenH - S - SwatchBand - 8);
        PaperAt = new Point(paperX, paperY);
        _padRise = below ? 10 : -10;

        // The window: from the pad's own room (shadow round it, colour row under it) and the orb's
        double left = Math.Min(paperX - M, o.X - 20), top = Math.Min(paperY - M, o.Y - 20);
        double right_ = Math.Max(paperX + S + M + 6, o.X + OrbSize + 20), bottom = Math.Max(paperY + S + M + 70, o.Y + OrbSize + 20);
        Left = left; Top = top; Width = right_ - left; Height = bottom - top;

        double padX = paperX - M - left, padY = paperY - M - top, orbX = o.X - left, orbY = o.Y - top;
        At(_padLayer, padX, padY);
        At(_orb, orbX, orbY);
        At(_orbHit, orbX - 4, orbY - 4);
        _padScale.CenterX = orbX + OrbSize / 2 - padX;
        _padScale.CenterY = orbY + OrbSize / 2 - padY;
    }

    // ---- moving the orb: press and drag it; a press without moving is just a press ----

    void OrbPress(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _orbPressed = true;
        _orbMoving = false;
        _orbPressAt = NotePaper.PressedAt(this, e); // where the press happened, even if it is handled a moment late
        _orbWindowAt = new Point(Left, Top);
        _orbHit.CaptureMouse();
    }

    void OrbMove(object sender, MouseEventArgs e)
    {
        if (!_orbPressed) return;
        var now = Native.Cursor();
        double dx = now.X - _orbPressAt.X, dy = now.Y - _orbPressAt.Y;
        if (!_orbMoving)
        {
            if (Math.Abs(dx) + Math.Abs(dy) < 5) return;
            _orbMoving = true;
            _close.Cancel();
            _openTween?.Invoke();
            _openTween = null;
            SetOpen(0); // the pad stays tucked in while the orb moves
            _orbHit.Cursor = Cursors.SizeAll;
        }
        Left = _orbWindowAt.X + dx;
        Top = _orbWindowAt.Y + dy;
    }

    void OrbRelease(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _orbHit.ReleaseMouseCapture(); // OrbDrop runs from LostMouseCapture
        OrbDrop();
    }

    void OrbDrop()
    {
        if (!_orbPressed) return;
        _orbPressed = false;
        _orbHit.Cursor = Cursors.Hand;
        if (!_orbMoving) { OpenPad(true); return; } // a click: open the pad if it isn't already
        _orbMoving = false;
        // Where the mouse is now, not where the last move event left it (they can lag a step behind)
        var now = Native.Cursor();
        double left = _orbWindowAt.X + now.X - _orbPressAt.X, top = _orbWindowAt.Y + now.Y - _orbPressAt.Y;
        _orbAt = new Point(left + Canvas.GetLeft(_orb), top + Canvas.GetTop(_orb));
        Layout(); // pad now on the side facing the middle of the screen
        StickyNotes.SetOrbSpot(_orbAt);
    }

    void Press(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _pressed = true;
        _peeling = null;
        _pressAt = NotePaper.PressedAt(this, e);
        ((UIElement)sender).CaptureMouse();
        PeelTo(Pressed);
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (!_pressed || _peeling != null) return;
        var now = Native.Cursor();
        if (Math.Abs(now.X - _pressAt.X) + Math.Abs(now.Y - _pressAt.Y) < 5) return;
        // Off it comes: a new note lying exactly over the top sheet follows the mouse from here
        _peeling = StickyNotes.PeelOff();
        _peeling.BeginDrag(new Point(_pressAt.X - _peeling.Left, _pressAt.Y - _peeling.Top), fromPad: true);
        SetPeel(4);
        PeelTo(Idle, 260);
    }

    void Release(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ((UIElement)sender).ReleaseMouseCapture();
        Finish();
    }

    void Finish()
    {
        if (!_pressed) return;
        _pressed = false;
        var note = _peeling;
        _peeling = null;
        if (note != null) note.EndDrag();
        else PeelTo(_top.IsMouseOver || _flap.IsMouseOver ? Hover : Idle); // just a click: the corner settles back
        // A note taken: the pad tucks away (unless the mouse is still on it, e.g. the note was put back)
        if (note != null) { if (!IsMouseOver) OpenPad(false); }
        else if (!IsMouseOver) _close.Start();
    }

    void PeelTo(double to, double ms = 160)
    {
        _peelTween?.Invoke();
        double from = _peel;
        _peelTween = NotePaper.Tween(ms, t => SetPeel(from + (to - from) * t));
    }

    /// <summary>Draws the curled corner: the corner of the top sheet folds back along a slightly rounded line.</summary>
    void SetPeel(double p)
    {
        _peel = p;
        var a = new Point(S, S - p);           // where the fold meets the right edge
        var b = new Point(S - p, S);           // and the bottom edge
        var tip = new Point(S - p * 0.96, S - p * 0.96); // the corner, folded back over the sheet
        var bend = new Point(S - p * 0.38, S - p * 0.38); // the fold bows out towards the corner

        _topClip.Figures.Clear();
        _topClip.Figures.Add(new PathFigure(new Point(0, 0), new PathSegment[]
        {
            new LineSegment(new Point(S, 0), false), new LineSegment(a, false),
            new QuadraticBezierSegment(bend, b, false), new LineSegment(new Point(0, S), false),
        }, true));

        _flapShape.Figures.Clear();
        _flapShape.Figures.Add(new PathFigure(a, new PathSegment[]
        {
            new QuadraticBezierSegment(bend, b, true),
            new QuadraticBezierSegment(new Point(S - p * 0.92, S - p * 0.42), tip, true),
            new QuadraticBezierSegment(new Point(S - p * 0.42, S - p * 0.92), a, true),
        }, true));
        _flapFill.StartPoint = new Point(S - p * 0.25, S - p * 0.25);
        _flapFill.EndPoint = tip;
    }

    void Recolour(Color c, bool animate)
    {
        _top.SetColour(c, animate);
        _icon?.SetColour(c, animate);
        foreach (var (fill, edge, depth) in _stack)
        {
            NotePaper.Paint(fill, SolidColorBrush.ColorProperty, NotePaper.Darken(c, 0.05 + depth * 0.012), animate);
            NotePaper.Paint(edge, SolidColorBrush.ColorProperty, NotePaper.Alpha(NotePaper.Darken(c, 0.32), 0.55), animate);
        }
        var p = GradientStop.ColorProperty;
        NotePaper.Paint(_flapFold, p, NotePaper.Lighten(c, 0.55), animate);
        NotePaper.Paint(_flapMid, p, NotePaper.Lighten(c, 0.2), animate);
        NotePaper.Paint(_flapTip, p, NotePaper.Darken(c, 0.05), animate);
    }

    void BuildSwatches() =>
        _swatchHost.Child = NotePaper.Swatches(StickyNotes.PadColour, name =>
        {
            if (name == StickyNotes.PadColour) return;
            StickyNotes.SetPadColour(name);
            Recolour(NotePaper.Of(name), true);
            BuildSwatches();
        });

    void OpenPad(bool open)
    {
        double to = open ? 1 : 0;
        if (Math.Abs(_open - to) < 0.001 && _openTween == null) return;
        _openTween?.Invoke();
        double from = _open;
        _openTween = NotePaper.Tween(open ? 200 : 170, t => SetOpen(from + (to - from) * t),
            open ? NotePaper.EaseOut : NotePaper.EaseInOut, () => _openTween = null);
        if (!open) PeelTo(Idle);
    }

    /// <summary>0 = tucked into the orb, 1 = open: the pad grows out of the orb and the orb lights up.</summary>
    void SetOpen(double t)
    {
        _open = t;
        _padLayer.Opacity = t;
        _padLayer.IsHitTestVisible = t > 0.5 || _pressed;
        _padLayer.Visibility = t <= 0.001 ? Visibility.Hidden : Visibility.Visible;
        _padScale.ScaleX = _padScale.ScaleY = 0.82 + 0.18 * t;
        _padShift.Y = _padRise * (1 - t);
        _orbScale.ScaleX = _orbScale.ScaleY = 1 + 0.08 * t;
        _orbFill.Opacity = 0.9 + 0.1 * t;
        _orbGlow.Opacity = t;
    }

    /// <summary>A one-shot delay that can be called off.</summary>
    sealed class DispatcherTimerHide
    {
        readonly System.Windows.Threading.DispatcherTimer _timer;
        public DispatcherTimerHide(TimeSpan after, Action run)
        {
            _timer = new System.Windows.Threading.DispatcherTimer { Interval = after };
            _timer.Tick += (_, _) => { _timer.Stop(); run(); };
        }
        public void Start() { _timer.Stop(); _timer.Start(); }
        public void Cancel() => _timer.Stop();
    }
}
