using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PebbleNotes;

/// <summary>
/// The look shared by the sticky-note pad and the notes: paper colours, the paper itself
/// (light falling from the top left, a faint grain, the bottom edge lifting), the lifted-corner
/// shadow, the colour swatches, and a small frame-by-frame tween helper.
/// </summary>
static class NotePaper
{
    public record Shade(string Name, Color Paper);

    /// <summary>The paper colours, in the order the swatches show them. The first is the default.</summary>
    public static readonly Shade[] Shades =
    {
        new("Canary", Color.FromRgb(0xFF, 0xEE, 0x94)),
        new("Peach", Color.FromRgb(0xFF, 0xCF, 0xA0)),
        new("Rose", Color.FromRgb(0xFF, 0xBF, 0xD2)),
        new("Lilac", Color.FromRgb(0xDA, 0xC9, 0xF8)),
        new("Sky", Color.FromRgb(0xB8, 0xDF, 0xF6)),
        new("Mint", Color.FromRgb(0xC4, 0xEE, 0xC2)),
    };

    public static Color Of(string? name) => (Shades.FirstOrDefault(s => s.Name == name) ?? Shades[0]).Paper;
    public static string Known(string? name) => (Shades.FirstOrDefault(s => s.Name == name) ?? Shades[0]).Name;

    /// <summary>The pen: a soft blue-black, like a felt tip.</summary>
    public static readonly Color Ink = Color.FromArgb(0xEC, 0x23, 0x22, 0x33);

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
    public static Color Lighten(Color c, double t) => Mix(c, Color.FromArgb(c.A, 255, 255, 255), t);
    /// <summary>Darker and a little warmer, the way paper shades in real light.</summary>
    public static Color Darken(Color c, double t) => Mix(c, Color.FromArgb(c.A, 0x5A, 0x48, 0x30), t);
    public static Color Alpha(Color c, double a) => Color.FromArgb((byte)Math.Round(255 * a), c.R, c.G, c.B);

    /// <summary>Sets a gradient stop's or brush's colour, fading to it if asked.</summary>
    public static void Paint(Animatable target, DependencyProperty property, Color to, bool animate)
    {
        if (animate)
            target.BeginAnimation(property, new ColorAnimation(to, TimeSpan.FromMilliseconds(380)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        else
        {
            target.BeginAnimation(property, null);
            target.SetValue(property, to);
        }
    }

    static ImageBrush? _grain;
    /// <summary>A faint paper grain: light and dark specks, tiled.</summary>
    public static ImageBrush Grain
    {
        get
        {
            if (_grain != null) return _grain;
            const int size = 128;
            var pixels = new byte[size * size * 4];
            var random = new Random(7);
            for (int i = 0; i < size * size; i++)
            {
                bool light = random.NextDouble() < 0.5;
                byte a = (byte)(random.NextDouble() * random.NextDouble() * 55);
                byte v = light ? (byte)255 : (byte)40;
                // premultiplied
                pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = (byte)(v * a / 255);
                pixels[i * 4 + 3] = a;
            }
            var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
            bitmap.Freeze();
            _grain = new ImageBrush(bitmap)
            {
                TileMode = TileMode.Tile, Stretch = Stretch.None,
                ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, size, size),
            };
            _grain.Freeze();
            return _grain;
        }
    }

    /// <summary>
    /// The shadow of a note stuck to the desktop: a soft shadow under all of it, and two darker ones
    /// under the bottom corners, where the paper lifts away from the surface.
    /// </summary>
    public sealed class LiftShadow : Grid
    {
        readonly TranslateTransform _soft = new(0, 4);
        readonly Rectangle _softShape;
        readonly Rectangle[] _corners;

        public LiftShadow()
        {
            IsHitTestVisible = false;
            _softShape = new Rectangle
            {
                Margin = new Thickness(4, 8, 4, 0), RadiusX = 3, RadiusY = 3,
                Fill = new SolidColorBrush(Color.FromArgb(84, 10, 6, 20)),
                Effect = new BlurEffect { Radius = 13, KernelType = KernelType.Gaussian },
                RenderTransform = _soft,
            };
            Children.Add(_softShape);
            _corners = new[] { Corner(-1), Corner(1) };
            foreach (var c in _corners) Children.Add(c);
        }

        static Rectangle Corner(int side) => new()
        {
            Width = 96, Height = 18,
            HorizontalAlignment = side < 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(side < 0 ? 5 : 0, 0, side < 0 ? 0 : 5, -5),
            Fill = new SolidColorBrush(Color.FromArgb(120, 10, 6, 20)),
            Effect = new BlurEffect { Radius = 8, KernelType = KernelType.Gaussian },
            RenderTransformOrigin = new Point(side < 0 ? 0 : 1, 1),
            RenderTransform = new RotateTransform(side * 4.5),
        };

        /// <summary>0 = stuck down, 1 = picked up (the shadow drops further and spreads).</summary>
        public void Lift(double t)
        {
            _soft.Y = 4 + 12 * t;
            _soft.X = 2 * t;
            _softShape.Opacity = 1 - 0.25 * t;
            foreach (var c in _corners) c.Opacity = 1 - 0.85 * t; // held in the air, the corners don't touch down
        }
    }

    /// <summary>One square of note paper.</summary>
    public sealed class Sheet : Grid
    {
        readonly GradientStop _light = new(), _mid = new() { Offset = 0.55 }, _dark = new() { Offset = 1 };
        readonly GradientStop _glue = new(), _glueEnd = new() { Offset = 1 };
        readonly GradientStop _curlStart = new(), _curlShade = new() { Offset = 0.8 }, _curlRim = new() { Offset = 1 };
        readonly SolidColorBrush _edge = new();
        readonly bool _curl;

        /// <param name="curl">Show the bottom edge lifting off the surface (a single note, not the pad's top sheet).</param>
        public Sheet(double size, Color colour, bool curl)
        {
            Width = Height = size;
            _curl = curl;
            Children.Add(new Rectangle { Fill = new LinearGradientBrush(new GradientStopCollection { _light, _mid, _dark }, new Point(0, 0), new Point(1, 1)) });
            // A slightly deeper band at the top, where the sheet was glued into the pad
            Children.Add(new Rectangle
            {
                Height = Math.Round(size * 0.16), VerticalAlignment = VerticalAlignment.Top,
                Fill = new LinearGradientBrush(new GradientStopCollection { _glue, _glueEnd }, 90),
            });
            if (curl)
                Children.Add(new Rectangle
                {
                    Height = 30, VerticalAlignment = VerticalAlignment.Bottom,
                    Fill = new LinearGradientBrush(new GradientStopCollection { _curlStart, _curlShade, _curlRim }, 90),
                });
            Children.Add(new Rectangle { Fill = Grain, Opacity = 0.3 });
            Children.Add(new Rectangle { Stroke = _edge, StrokeThickness = 0.7 });
            SetColour(colour, false);
        }

        public void SetColour(Color c, bool animate)
        {
            var p = GradientStop.ColorProperty;
            Paint(_light, p, Lighten(c, 0.30), animate);
            Paint(_mid, p, c, animate);
            Paint(_dark, p, Darken(c, 0.07), animate);
            Paint(_glue, p, Alpha(Darken(c, 0.06), 0.55), animate);
            Paint(_glueEnd, p, Alpha(Darken(c, 0.06), 0), animate);
            if (_curl)
            {
                Paint(_curlStart, p, Alpha(Darken(c, 0.14), 0), animate);
                Paint(_curlShade, p, Alpha(Darken(c, 0.14), 0.5), animate);
                Paint(_curlRim, p, Alpha(Lighten(c, 0.5), 0.9), animate);
            }
            Paint(_edge, SolidColorBrush.ColorProperty, Alpha(Darken(c, 0.35), 0.35), animate);
        }
    }

    /// <summary>A row of round colour swatches; the chosen one has a ring round it.</summary>
    public static FrameworkElement Swatches(string chosen, Action<string> pick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var shade in Shades)
        {
            var scale = new ScaleTransform(1, 1);
            var dot = new Grid { Width = 28, Height = 28, Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = scale };
            if (shade.Name == chosen)
                dot.Children.Add(new Ellipse { Width = 26, Height = 26, Stroke = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), StrokeThickness = 2 });
            dot.Children.Add(new Ellipse
            {
                Width = 18, Height = 18,
                Fill = new LinearGradientBrush(Lighten(shade.Paper, 0.35), Darken(shade.Paper, 0.05), 45),
                Stroke = new SolidColorBrush(Alpha(Darken(shade.Paper, 0.4), 0.5)), StrokeThickness = 0.8,
                Effect = new DropShadowEffect { BlurRadius = 4, ShadowDepth = 1, Direction = 270, Opacity = 0.35 },
            });
            dot.MouseEnter += (_, _) => Grow(scale, 1.18);
            dot.MouseLeave += (_, _) => Grow(scale, 1);
            dot.MouseLeftButtonDown += (_, e) => e.Handled = true;
            dot.MouseLeftButtonUp += (_, e) => { e.Handled = true; pick(shade.Name); };
            row.Children.Add(dot);
        }
        return row;
    }

    static void Grow(ScaleTransform scale, double to)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase() };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>
    /// Where on screen a mouse press happened, in WPF units. Reading the cursor instead can be a step
    /// late when the press is handled after the mouse has already moved on, which shifts a whole drag.
    /// </summary>
    public static Point PressedAt(Visual window, System.Windows.Input.MouseEventArgs e)
    {
        var p = window.PointToScreen(e.GetPosition((System.Windows.IInputElement)window)); // in pixels
        return new Point(p.X / Native.Scale, p.Y / Native.Scale);
    }

    public static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);
    public static double EaseIn(double t) => t * t * t;
    public static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;

    /// <summary>Runs step(0..1) once a frame for the given time. Returns a call that stops it early.</summary>
    public static Action Tween(double ms, Action<double> step, Func<double, double>? ease = null, Action? done = null)
    {
        var clock = Stopwatch.StartNew();
        bool stopped = false;
        EventHandler? frame = null;
        frame = (_, _) =>
        {
            if (stopped) return;
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / ms);
            step((ease ?? EaseOut)(t));
            if (t >= 1) { stopped = true; CompositionTarget.Rendering -= frame; done?.Invoke(); }
        };
        CompositionTarget.Rendering += frame;
        step(0);
        return () => { if (!stopped) { stopped = true; CompositionTarget.Rendering -= frame; } };
    }
}
