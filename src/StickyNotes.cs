using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace PebbleNotes;

/// <summary>One note: where its paper sits on screen (top-left, in WPF units), its colour, what's written on it and its slight tilt.</summary>
public sealed class NoteData
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double X { get; set; }
    public double Y { get; set; }
    public string Colour { get; set; } = NotePaper.Shades[0].Name;
    public string Text { get; set; } = "";
    public double Tilt { get; set; }
}

public sealed class NotesFile
{
    public string PadColour { get; set; } = NotePaper.Shades[0].Name;
    public List<NoteData> Notes { get; set; } = new();
    /// <summary>Where the orb sits (its top-left corner on screen); unset = top-left of the desktop.</summary>
    public double? OrbX { get; set; }
    public double? OrbY { get; set; }
}

/// <summary>
/// The sticky notes on the desktop: the pad (tucked into its orb) and every note peeled off it.
/// Kept in notes.json, saved a moment after each change: in %APPDATA%\Pebble Notes, or next to
/// the exe when there's a portable.txt beside it.
/// </summary>
static class StickyNotes
{
    public static readonly string Folder = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"))
        ? AppContext.BaseDirectory
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pebble Notes");
    static readonly string FilePath = Path.Combine(Folder, "notes.json");
    static readonly DispatcherTimer SaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    static readonly Random Random = new();

    static NotesFile _file = new();
    static NotePad? _pad;
    // Bottom to top, as they're stacked on the desktop
    static readonly List<StickyNote> _notes = new();

    public static NoteBin Bin { get; } = new();
    public static string PadColour => _file.PadColour;
    public static Point? OrbSpot => _file.OrbX is double x && _file.OrbY is double y ? new Point(x, y) : null;
    public static void SetOrbSpot(Point p) { _file.OrbX = Math.Round(p.X); _file.OrbY = Math.Round(p.Y); Changed(); }

    public static void Start()
    {
        bool firstRun = !File.Exists(FilePath);
        _file = Load();
        if (firstRun) Changed(); // the welcome note is kept until it's thrown away
        SaveTimer.Tick += (_, _) => SaveNow();
        Application.Current.Exit += (_, _) => { if (SaveTimer.IsEnabled) SaveNow(); };
        ShowAll();
    }

    static void ShowAll()
    {
        _pad = new NotePad();
        _pad.Show();
        foreach (var data in _file.Notes.ToList())
        {
            var note = new StickyNote(data, placed: true);
            note.Show();
            _notes.Add(note);
        }
        Restack();
    }

    /// <summary>
    /// Explorer restarted: the desktop window that owned the pad and the notes is gone (and Windows
    /// closes the windows it owned with it), so they're all made again on the new desktop.
    /// </summary>
    public static void Rebuild()
    {
        if (SaveTimer.IsEnabled) SaveNow();
        var old = Windows().ToList();
        _notes.Clear();
        _pad = null;
        foreach (var w in old) { try { w.Close(); } catch { } }
        ShowAll();
    }

    /// <summary>Puts the pad and the notes back if something minimised them.</summary>
    public static void KeepShowing()
    {
        foreach (var w in Windows()) DesktopLayer.Unminimize(w);
    }

    static IEnumerable<Window> Windows() => _pad == null ? _notes : _notes.Cast<Window>().Prepend(_pad);

    /// <summary>A fresh note, lying exactly on the pad's top sheet, ready to be dragged away.</summary>
    public static StickyNote PeelOff()
    {
        double tilt = (Random.NextDouble() * 1.6 + 0.6) * (Random.Next(2) == 0 ? -1 : 1);
        var data = new NoteData { X = _pad!.PaperAt.X, Y = _pad.PaperAt.Y, Colour = _file.PadColour, Tilt = Math.Round(tilt, 2) };
        var note = new StickyNote(data, placed: false);
        note.Show();
        _notes.Add(note);
        return note;
    }

    /// <summary>A note peeled off the pad has been stuck down.</summary>
    public static void Placed(StickyNote note)
    {
        if (!_file.Notes.Contains(note.Data)) _file.Notes.Add(note.Data);
        Changed();
    }

    public static void Remove(StickyNote note)
    {
        _notes.Remove(note);
        if (_file.Notes.Remove(note.Data)) Changed();
        DesktopLayer.Lower(note);
        note.Close();
    }

    public static void SetPadColour(string name)
    {
        _file.PadColour = NotePaper.Known(name);
        Changed();
    }

    /// <summary>Puts a note on top of the others.</summary>
    public static void BringToFront(StickyNote note)
    {
        if (!_notes.Remove(note)) return; // gone, or being replaced after Explorer restarted
        _notes.Add(note);
        if (_file.Notes.Remove(note.Data)) _file.Notes.Add(note.Data); // keep the stacking for next time
        Restack();
        Changed();
    }

    /// <summary>
    /// Puts the desktop windows back in order: each one sent to the bottom goes under the last,
    /// so going from the top note down leaves the notes in order, with the pad beneath them.
    /// </summary>
    static void Restack()
    {
        // A note in the air (being dragged, or settling) is left where it is until it's back down
        for (int i = _notes.Count - 1; i >= 0; i--)
            if (!DesktopLayer.IsRaised(_notes[i])) DesktopLayer.SendToBack(_notes[i]);
        if (_pad != null) DesktopLayer.SendToBack(_pad);
    }

    /// <summary>Whether the pad is out (it's tucked into its orb otherwise).</summary>
    public static bool PadOpen => _pad?.IsOpen == true;

    /// <summary>The pad's top sheet, on screen.</summary>
    public static Rect PadPaper => _pad == null ? Rect.Empty : new(_pad.PaperAt, new Size(StickyNote.Size, StickyNote.Size));

    public static void Changed() { SaveTimer.Stop(); SaveTimer.Start(); }

    static NotesFile Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var file = JsonSerializer.Deserialize<NotesFile>(File.ReadAllText(FilePath)) ?? new NotesFile();
                file.PadColour = NotePaper.Known(file.PadColour);
                file.Notes.RemoveAll(n => n == null);
                foreach (var n in file.Notes) { n.Colour = NotePaper.Known(n.Colour); n.Text ??= ""; }
                return file;
            }
        }
        catch
        {
            // Unreadable: keep it aside rather than writing over it
            try { File.Copy(FilePath, FilePath + ".unreadable", true); } catch { }
            return new NotesFile();
        }
        return FirstRun();
    }

    /// <summary>The very first start: one note saying how it works, in the middle of the screen.</summary>
    static NotesFile FirstRun()
    {
        double w = SystemParameters.PrimaryScreenWidth, h = SystemParameters.PrimaryScreenHeight;
        var file = new NotesFile();
        file.Notes.Add(new NoteData
        {
            X = Math.Round(w / 2 - StickyNote.Size / 2), Y = Math.Round(h / 3 - StickyNote.Size / 2),
            Tilt = -1.2,
            Text = "Welcome to Pebble Notes!\nPoint at the orb and drag a sheet off the pad.\nHold a note at the screen's side to bin it.",
        });
        file.Notes[0].Colour = NotePaper.Shades[0].Name;
        return file;
    }

    static void SaveNow()
    {
        SaveTimer.Stop();
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_file, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }
}
