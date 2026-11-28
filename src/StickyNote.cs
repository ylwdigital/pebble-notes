using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PebbleNotes;

/// <summary>
/// A sticky note on the desktop. Click it to type, and the paper colours show under it while you
/// do; drag it to move it; drag it to the left or right edge of the screen and hold it there for a
/// second and a half to throw it away. Right-click for Copy and Paste. Links in the writing are
/// underlined and open in the default browser when clicked (Ctrl+click while typing). While you're
/// typing, drag it by its edges.
/// </summary>
sealed class StickyNote : Window
{
    public const double Size = 200;
    const double M = 34;                 // room around the paper for its shadow and tilt
    const double EdgeBand = 22;          // how close to the screen's side counts as "at the edge"
    const double HoldSeconds = 1.5;
    const double MaxFont = 30, MinFont = 13;

    public NoteData Data { get; }

    readonly Grid _body;
    readonly NotePaper.Sheet _paper;
    readonly NotePaper.LiftShadow _shadow = new();
    readonly TextBox _text;
    readonly ScaleTransform _scale = new(1, 1);
    readonly RotateTransform _rotate;
    readonly TranslateTransform _shift = new();

    bool _editing, _pressed, _dragging, _fromPad, _gone;
    Point _pressAt;
    Point _grab;
    double _lift;
    Action? _liftTween, _glide;
    DateTime? _holdSince;

    // Links in the writing: underlined, and where they sit (in the text box's own coordinates)
    static readonly Regex LinkPattern = new(@"\b(?:https?://|www\.)[^\s<>""]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Brush LinkInk = Frozen(Color.FromArgb(0xD8, 0x1F, 0x5F, 0xD6));
    static readonly Brush LinkInkHover = Frozen(Color.FromArgb(0xFF, 0x0F, 0x4F, 0xE0));
    readonly Canvas _linkLines = new() { IsHitTestVisible = false };
    readonly List<(Rect spot, string url, Rectangle line)> _linkSpots = new();
    string? _hoverLink;
    Popup? _colours;

    public StickyNote(NoteData data, bool placed)
    {
        Data = data;
        Title = "Pebble Notes note";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        Width = Height = Size + 2 * M;
        DesktopLayer.Attach(this, focusable: true);

        if (placed)
        {
            var spot = OnScreen(new Point(data.X, data.Y));
            data.X = spot.X; data.Y = spot.Y;
        }
        Left = data.X - M;
        Top = data.Y - M;

        _paper = new NotePaper.Sheet(Size, NotePaper.Of(data.Colour), curl: true);
        _text = new TextBox
        {
            Margin = new Thickness(15, 26, 13, 14),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontFamily = new FontFamily("Ink Free, Segoe Print"),
            FontSize = MaxFont,
            Foreground = new SolidColorBrush(NotePaper.Ink),
            CaretBrush = new SolidColorBrush(NotePaper.Ink),
            SelectionBrush = new SolidColorBrush(Color.FromRgb(0x3D, 0x2C, 0x6B)),
            SelectionOpacity = 0.28,
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            FocusVisualStyle = null,
            IsHitTestVisible = false,
            Focusable = false, // only while writing, or Windows hands it the caret back whenever the note is clicked
            Text = data.Text,
        };
        SpellCheck.SetIsEnabled(_text, false);
        _text.ContextMenuOpening += (_, e) => e.Handled = true; // the note's own Copy/Paste instead
        _text.TextChanged += (_, _) => { Data.Text = _text.Text; FitText(); StickyNotes.Changed(); LinksLater(); };
        // While typing, a click on a link puts the caret in it (to edit it); Ctrl+click opens it
        _text.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && LinkAt(e.GetPosition(_text)) is string url) { e.Handled = true; OpenLink(url); }
        };
        _linkLines.Margin = _text.Margin;
        _text.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; PutDown(); } };

        _rotate = new RotateTransform(placed ? data.Tilt : 0);
        _body = new Grid
        {
            Width = Size, Height = Size,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _scale, _rotate, _shift } },
            Children = { _shadow, _paper, _text, _linkLines },
        };
        Content = new Grid { Children = { _body } };

        _body.PreviewMouseLeftButtonDown += Press;
        _body.MouseMove += Move;
        _body.MouseLeftButtonUp += Release;
        _body.LostMouseCapture += (_, _) => { if (_pressed && !_fromPad) EndDrag(); _pressed = false; };
        _body.MouseLeave += (_, _) => HoverLink(null);
        _body.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; ShowCopyPaste(e.GetPosition(_text)); };
        _body.PreviewMouseRightButtonDown += (_, e) => e.Handled = true; // keeps the selection for Copy

        Activated += (_, _) => { if (!_dragging && !DesktopLayer.IsRaised(this)) StickyNotes.BringToFront(this); };
        Deactivated += (_, _) => EndEdit();
        LocationChanged += (_, _) => KeepColoursBeside();
        Loaded += (_, _) => { FitText(); LinksLater(); };
    }

    // ---- mouse -------------------------------------------------------------------------------

    void Press(object sender, MouseButtonEventArgs e)
    {
        // While typing, a press on the writing is the text box's own (caret, selecting);
        // anywhere else on the paper picks the note up
        if (_editing && IsWithin(e.OriginalSource as DependencyObject, _text)) return;
        if (_gone) return;
        e.Handled = true;
        _pressed = true;
        _fromPad = false;
        _pressAt = NotePaper.PressedAt(this, e);
        _body.CaptureMouse();
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (!_pressed) { HoverLink(_editing ? null : LinkAt(e.GetPosition(_text))); return; }
        if (_dragging) return;
        var now = Native.Cursor();
        if (Math.Abs(now.X - _pressAt.X) + Math.Abs(now.Y - _pressAt.Y) < 5) return;
        BeginDrag(new Point(_pressAt.X - Left, _pressAt.Y - Top), fromPad: false);
    }

    void Release(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        e.Handled = true;
        bool wasDrag = _dragging;
        _pressed = false;
        _body.ReleaseMouseCapture();
        if (wasDrag) EndDrag();
        else if (!_editing && LinkAt(e.GetPosition(_text)) is string url) OpenLink(url);
        else BeginEdit(e.GetPosition(_text));
    }

    static bool IsWithin(DependencyObject? d, DependencyObject parent)
    {
        for (; d != null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d == parent) return true;
        return false;
    }

    // ---- dragging ----------------------------------------------------------------------------

    /// <param name="grab">Where the mouse holds the window, from its top-left corner.</param>
    /// <param name="fromPad">Just peeled off the pad: not on the desktop until it's dropped.</param>
    public void BeginDrag(Point grab, bool fromPad)
    {
        if (_dragging || _gone) return;
        _glide?.Invoke();
        _grab = grab;
        _fromPad = fromPad;
        _dragging = true;
        _holdSince = null;
        HoverLink(null);
        EndEdit();
        _body.Cursor = Cursors.SizeAll;
        DesktopLayer.Raise(this); // over every window while it's in the air
        LiftTo(1, 180);
        System.Windows.Media.CompositionTarget.Rendering += Follow;
    }

    /// <summary>Each frame while dragging: follow the mouse, and count down at the screen's side.</summary>
    void Follow(object? sender, EventArgs e)
    {
        var c = Native.Cursor();
        double x = c.X - _grab.X, y = c.Y - _grab.Y;
        if (x != Left) Left = x;
        if (y != Top) Top = y;

        double width = SystemParameters.PrimaryScreenWidth;
        int side = c.X <= EdgeBand ? -1 : c.X >= width - 1 - EdgeBand ? 1 : 0;
        if (side != 0)
        {
            _holdSince ??= DateTime.Now;
            double progress = Math.Min(1, (DateTime.Now - _holdSince.Value).TotalSeconds / HoldSeconds);
            StickyNotes.Bin.Holding(side, PaperSpan(), progress);
            // The note trembles, more and more, as the time runs out
            double shake = 0.6 + 2.2 * progress;
            _shift.X = Math.Sin(Environment.TickCount64 / 22.0) * shake;
            _rotate.Angle = Data.Tilt + Math.Sin(Environment.TickCount64 / 31.0) * shake * 0.8;
            if (progress >= 1) ThrowAway(side);
        }
        else
        {
            if (_holdSince != null) { _holdSince = null; _shift.X = 0; _rotate.Angle = Data.Tilt; }
            // Getting close to a side: the bin starts to show there
            double toLeft = c.X, toRight = width - 1 - c.X;
            int near = toLeft < toRight ? -1 : 1;
            double distance = Math.Min(toLeft, toRight) - EdgeBand;
            StickyNotes.Bin.Near(near, PaperSpan(), Math.Clamp(1 - distance / 260, 0, 1));
        }
    }

    /// <summary>The top and bottom of the paper on screen, so the bin can show clear of it.</summary>
    (double top, double bottom) PaperSpan() => (Top + M - 8, Top + M + Size + 8);

    public void EndDrag()
    {
        if (!_dragging || _gone) return;
        _dragging = false;
        _pressed = false;
        System.Windows.Media.CompositionTarget.Rendering -= Follow;
        StickyNotes.Bin.Away();
        _holdSince = null;
        _shift.X = 0;
        _rotate.Angle = Data.Tilt;
        _body.Cursor = Cursors.Hand;
        if (_body.IsMouseCaptured) _body.ReleaseMouseCapture();

        var paper = new Point(Left + M, Top + M);
        var pad = StickyNotes.PadPaper;
        bool overPad = StickyNotes.PadOpen && new Rect(paper, new Size(Size, Size)).IntersectsWith(Rect.Inflate(pad, -Size * 0.35, -Size * 0.35));
        if (_fromPad && overPad)
        {
            // Put back on the pad: it lies down onto the top sheet and is gone
            _gone = true;
            LiftTo(0, 200);
            GlideTo(pad.TopLeft, 200, () => StickyNotes.Remove(this));
            return;
        }
        if (overPad) paper = new Point(pad.Right + 24, paper.Y); // not on top of the pad

        var spot = OnScreen(paper);
        Data.X = Math.Round(spot.X);
        Data.Y = Math.Round(spot.Y);
        LiftTo(0, 220);
        // Back down onto the desktop once it has settled, on top of the other notes
        GlideTo(spot, 220, () => { if (_gone) return; DesktopLayer.Lower(this); StickyNotes.BringToFront(this); });

        bool fresh = _fromPad;
        _fromPad = false;
        if (fresh) StickyNotes.Placed(this);
        else StickyNotes.Changed();
        if (fresh) BeginEdit(null); // a new note: ready to write on
    }

    /// <summary>Held at the side long enough: it scrunches up and disappears off that side.</summary>
    void ThrowAway(int side)
    {
        _gone = true;
        _dragging = false;
        _pressed = false;
        System.Windows.Media.CompositionTarget.Rendering -= Follow;
        if (_body.IsMouseCaptured) _body.ReleaseMouseCapture();
        StickyNotes.Bin.Done();
        double angle = _rotate.Angle, x = _shift.X;
        NotePaper.Tween(320, t =>
        {
            _scale.ScaleX = _scale.ScaleY = 1.04 - 0.84 * t;
            _rotate.Angle = angle + side * 70 * t;
            _shift.X = x + side * 90 * t;
            _shift.Y = 30 * t;
            _body.Opacity = 1 - t;
        }, NotePaper.EaseIn, () => StickyNotes.Remove(this));
    }

    void LiftTo(double to, double ms)
    {
        _liftTween?.Invoke();
        double from = _lift, tiltFrom = _rotate.Angle;
        _liftTween = NotePaper.Tween(ms, t =>
        {
            _lift = from + (to - from) * t;
            _shadow.Lift(_lift);
            _scale.ScaleX = _scale.ScaleY = 1 + 0.04 * _lift;
            if (_holdSince == null) _rotate.Angle = tiltFrom + (Data.Tilt - tiltFrom) * t; // a new note takes on its tilt as it comes off
        });
    }

    void GlideTo(Point paper, double ms, Action? done = null)
    {
        _glide?.Invoke();
        double fx = Left, fy = Top, tx = paper.X - M, ty = paper.Y - M;
        if (Math.Abs(fx - tx) < 0.5 && Math.Abs(fy - ty) < 0.5) { Left = tx; Top = ty; done?.Invoke(); return; }
        _glide = NotePaper.Tween(ms, t => { Left = fx + (tx - fx) * t; Top = fy + (ty - fy) * t; }, NotePaper.EaseOut, done);
    }

    /// <summary>Keeps the paper on the main screen, clear of the edges.</summary>
    static Point OnScreen(Point paper)
    {
        double w = SystemParameters.PrimaryScreenWidth, h = SystemParameters.PrimaryScreenHeight;
        return new Point(Math.Clamp(paper.X, 10, w - Size - 10), Math.Clamp(paper.Y, 10, h - Size - 14));
    }

    // ---- writing -----------------------------------------------------------------------------

    void BeginEdit(Point? at)
    {
        if (_gone) return;
        _editing = true;
        _text.IsHitTestVisible = true;
        _text.Focusable = true;
        _body.Cursor = Cursors.SizeAll; // the paper around the writing still moves the note
        _text.Cursor = Cursors.IBeam;
        Activate();
        _text.Focus();
        Keyboard.Focus(_text);
        _text.CaretIndex = at is Point p ? CaretAt(p) : _text.Text.Length;
        ShowColours();
    }

    /// <summary>The caret position nearest a click; below or after the writing goes to the end.</summary>
    int CaretAt(Point p)
    {
        int n = _text.Text.Length;
        if (n == 0) return 0;
        var last = _text.GetRectFromCharacterIndex(n);
        if (p.Y > last.Bottom) return n;
        int i = _text.GetCharacterIndexFromPoint(p, true);
        if (i < 0) return n;
        var lead = _text.GetRectFromCharacterIndex(i);
        var trail = _text.GetRectFromCharacterIndex(i, true);
        if (Math.Abs(lead.Top - trail.Top) < 1 && p.X > (lead.Left + trail.Left) / 2) i++;
        return Math.Min(i, n);
    }

    void EndEdit()
    {
        if (!_editing) return;
        _editing = false;
        _text.IsHitTestVisible = false;
        _text.Select(_text.CaretIndex, 0);
        // Let go of the writing completely, or its caret stays drawn on the note
        FocusManager.SetFocusedElement(this, null);
        if (_text.IsKeyboardFocusWithin) Keyboard.ClearFocus();
        _text.Focusable = false; // no caret left blinking
        _body.Cursor = Cursors.Hand;
        HideColours();
        // Typing brings it up in front; once done it goes back down with the other notes, on top of them
        if (!_dragging && !_gone) StickyNotes.BringToFront(this);
    }

    /// <summary>Esc: stop writing and hand the keyboard back to the desktop.</summary>
    void PutDown()
    {
        EndEdit();
        var desktop = FindWindow("Progman", null);
        if (desktop != IntPtr.Zero) Native.SetForegroundWindow(desktop);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr FindWindow(string? className, string? title);

    /// <summary>Like a real note: big writing while there's little of it, smaller as it fills up.</summary>
    void FitText()
    {
        double width = Size - _text.Margin.Left - _text.Margin.Right - 6;
        double height = Size - _text.Margin.Top - _text.Margin.Bottom;
        string text = _text.Text;
        if (text.Length == 0 || text.EndsWith('\n')) text += "M";
        var typeface = new Typeface(_text.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double size = MaxFont;
        for (; size > MinFont; size -= 1)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black, dip) { MaxTextWidth = width };
            // A word wider than the line doesn't fit either: this measure keeps it whole, sticking out
            // sideways, but the text box breaks it letter by letter onto more lines
            if (formatted.Height <= height && formatted.Width <= width) break;
        }
        if (_text.FontSize != size) _text.FontSize = size;

        // Then the text box's own word-wrapping has the final say: smaller until nothing has to scroll
        if (!_text.IsLoaded) return;
        _text.UpdateLayout();
        while (_text.FontSize > MinFont && _text.ExtentHeight > _text.ViewportHeight + 0.5)
        {
            _text.FontSize -= 1;
            _text.UpdateLayout();
        }
    }

    // ---- colour: a row of paper colours under the note while it's being written on ------------

    void ShowColours()
    {
        if (_dragging || _gone) return;
        var row = NotePaper.Swatches(Data.Colour, name =>
        {
            if (name != Data.Colour)
            {
                Data.Colour = name;
                _paper.SetColour(NotePaper.Of(name), true);
                StickyNotes.Changed();
            }
            if (_editing) ShowColours(); // redrawn with the ring on the new colour
        });
        // Already showing: only the row inside is swapped (for the ring on the new colour), so it stays put
        if (_colours is { IsOpen: true, Child: Border shown }) { shown.Child = row; return; }
        var panel = new Border
        {
            Margin = new Thickness(14),
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(20),
            Background = (Brush)Application.Current.FindResource("GlassFill"),
            BorderBrush = (Brush)Application.Current.FindResource("GlassBorder"),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.45 },
            Child = row,
        };
        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        // Under the paper, centred on it; Windows flips it above when there's no room below
        _colours = new Popup
        {
            PlacementTarget = (UIElement)Content,
            Placement = PlacementMode.Bottom,
            PlacementRectangle = new Rect(M, M, Size, Size),
            HorizontalOffset = (Size - panel.DesiredSize.Width) / 2,
            VerticalOffset = -6,
            StaysOpen = true,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = panel,
        };
        _colours.IsOpen = true;
    }

    void HideColours()
    {
        if (_colours == null) return;
        _colours.IsOpen = false;
        _colours = null;
    }

    /// <summary>A popup doesn't follow its window by itself; nudging its offset puts it back beside the note.</summary>
    void KeepColoursBeside()
    {
        if (_colours is not { IsOpen: true } p) return;
        double x = p.HorizontalOffset;
        p.HorizontalOffset = x + 1;
        p.HorizontalOffset = x;
    }

    // ---- right-click: Copy and Paste ---------------------------------------------------------

    void ShowCopyPaste(Point at)
    {
        if (_dragging || _gone) return;
        // Copy takes what's selected, or the link that was right-clicked, or else the whole note
        string copy = _editing && _text.SelectionLength > 0 ? _text.SelectedText : LinkAt(at) ?? _text.Text;
        string? paste = ClipboardText();

        var popup = new Popup
        {
            Placement = PlacementMode.MousePoint,
            HorizontalOffset = -10, VerticalOffset = -6,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
        };
        var list = new StackPanel { Width = 150 };
        list.Children.Add(MenuRow("", "Copy", copy.Length > 0, () => { popup.IsOpen = false; SetClipboard(copy); }));
        list.Children.Add(MenuRow("", "Paste", !string.IsNullOrEmpty(paste), () => { popup.IsOpen = false; Paste(paste!); }));
        popup.Child = new Border
        {
            Margin = new Thickness(14),
            Padding = new Thickness(5),
            CornerRadius = new CornerRadius(12),
            Background = (Brush)Application.Current.FindResource("GlassFill"),
            BorderBrush = (Brush)Application.Current.FindResource("GlassBorder"),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Direction = 270, Opacity = 0.45 },
            Child = list,
        };
        popup.IsOpen = true;
    }

    static FrameworkElement MenuRow(string glyph, string label, bool enabled, Action click)
    {
        var text = (Brush)Application.Current.FindResource("Text");
        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Background = Brushes.Transparent,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
            Opacity = enabled ? 1 : 0.4,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("Icons"), FontSize = 14, Foreground = text, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = label, FontFamily = (FontFamily)Application.Current.FindResource("Ui"), FontSize = 13.5, Foreground = text, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        if (!enabled) return row;
        var hover = (Brush)Application.Current.FindResource("HoverFill");
        row.MouseEnter += (_, _) => row.Background = hover;
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonDown += (_, e) => e.Handled = true;
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return row;
    }

    /// <summary>Pastes where the caret is (or over the selection); on a note that isn't being written on, at the end.</summary>
    void Paste(string text)
    {
        if (_gone) return;
        if (!_editing) BeginEdit(null);
        int at = _text.SelectionStart;
        _text.SelectedText = text;
        _text.Select(at + text.Length, 0);
    }

    // The clipboard can be briefly held by another program; try a few times before giving up
    static string? ClipboardText()
    {
        for (int i = 0; i < 4; i++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(30); }
        }
        return null;
    }

    static void SetClipboard(string text)
    {
        for (int i = 0; i < 4; i++)
        {
            try { Clipboard.SetDataObject(text, true); return; }
            catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(30); }
        }
    }

    // ---- links -------------------------------------------------------------------------------

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Redraws the link underlines once the text has been laid out.</summary>
    void LinksLater() => Dispatcher.BeginInvoke(RefreshLinks, DispatcherPriority.Loaded);

    void RefreshLinks()
    {
        _linkLines.Children.Clear();
        _linkSpots.Clear();
        _hoverLink = null;
        string text = _text.Text;
        _text.UpdateLayout();
        foreach (Match m in LinkPattern.Matches(text))
        {
            string url = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', '\'', '"', ']', '}');
            while (url.EndsWith(')') && url.Count(c => c == ')') > url.Count(c => c == '(')) url = url[..^1];
            if (url.Length < 5) continue;
            // One underline per line the link runs over
            int end = m.Index + url.Length;
            int i = m.Index;
            while (i < end)
            {
                var first = _text.GetRectFromCharacterIndex(i);
                if (first.IsEmpty) return; // not laid out yet; the next change redraws them
                double left = first.Left, right = _text.GetRectFromCharacterIndex(i, true).Right;
                double top = first.Top, bottom = first.Bottom;
                int j = i + 1;
                for (; j < end; j++)
                {
                    var r = _text.GetRectFromCharacterIndex(j);
                    if (Math.Abs(r.Top - top) > 1) break; // wrapped onto the next line
                    right = _text.GetRectFromCharacterIndex(j, true).Right;
                    bottom = Math.Max(bottom, r.Bottom);
                }
                if (right > left)
                {
                    double thick = Math.Max(1.4, _text.FontSize * 0.07);
                    var line = new Rectangle { Width = right - left, Height = thick, Fill = LinkInk, RadiusX = 0.7, RadiusY = 0.7 };
                    Canvas.SetLeft(line, left);
                    Canvas.SetTop(line, bottom - _text.FontSize * 0.16);
                    _linkLines.Children.Add(line);
                    _linkSpots.Add((new Rect(left, top, right - left, bottom - top), url, line));
                }
                i = j;
            }
        }
    }

    string? LinkAt(Point p)
    {
        foreach (var (spot, url, _) in _linkSpots)
            if (spot.Contains(p)) return url;
        return null;
    }

    /// <summary>The mouse over a link: its underline darkens and thickens a little, like a real link.</summary>
    void HoverLink(string? url)
    {
        if (url == _hoverLink) return;
        _hoverLink = url;
        double thick = Math.Max(1.4, _text.FontSize * 0.07);
        foreach (var (_, u, line) in _linkSpots)
        {
            bool on = url != null && u == url;
            line.Fill = on ? LinkInkHover : LinkInk;
            line.Height = on ? thick * 1.5 : thick;
        }
    }

    /// <summary>Opens a web link in the default browser.</summary>
    static void OpenLink(string link)
    {
        if (!link.Contains("://")) link = "https://" + link;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch { }
    }
}
