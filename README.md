<p align="center"><img src="assets/pebble.png" width="128" alt="Pebble Notes icon"></p>

# Pebble Notes

Sticky notes that live on your Windows desktop, like real paper ones.

A small glass orb sits on your desktop with a pad of notes tucked inside it. Point at the orb and the pad
comes out; drag the top sheet off and stick it anywhere. The notes stay on the desktop itself, behind
your windows, and still show when you press Win+D. No windows, no title bars, no menus to dig through.

![A note being written on](assets/screenshot.png)

## Using it

- **Make a note:** point at the orb, grab the top sheet of the pad and drag it off. Drop it where you like
  and start typing.
- **Write on a note:** click it. The paper colours show underneath while you write, so you can recolour it
  too. Press Esc or click away when you're done. While you're writing, drag the note by its edges.
- **Move a note:** drag it.
- **Throw a note away:** drag it to the left or right side of the screen and hold it there for a second
  and a half. A bin shows with a ring that fills up; let go early to keep the note.
- **Put a new note back:** drop a sheet you've just peeled off back onto the pad.
- **Colours:** canary, peach, rose, lilac, sky and mint. Pick one under the open pad to change the colour
  of the next notes, or under a note while you're writing on it.
- **Copy and paste:** right-click a note. Copy takes the selected text, or the link you right-clicked, or
  else the whole note.
- **Links** (`https://…` or `www.…`) are underlined and open in your default browser when clicked.
  While you're writing, a click puts the caret in the link, and Ctrl+click opens it.
- **Move the orb:** drag it anywhere. The pad always opens towards the middle of the screen.
- **Right-click the orb** for *Start with Windows*, *Open notes folder* and *Quit Pebble Notes*.

The writing gets smaller as a note fills up, like it would on a real one.

## Installing

Download the latest zip from the [Releases](../../releases) page, unzip it anywhere (for example
`C:\Users\<you>\Apps\Pebble Notes`) and run `PebbleNotes.exe`. Right-click the orb and tick
*Start with Windows* to have it start when you sign in.

- `PebbleNotes-…-win-x64.zip` is a single exe with everything it needs.
- `PebbleNotes-…-win-x64-small.zip` is much smaller, but needs the
  [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) installed.

Needs Windows 10 or 11 (64-bit).

## Where your notes are kept

In `%APPDATA%\Pebble Notes\notes.json`, saved a moment after every change. *Open notes folder* in the
orb's menu takes you there. The file is plain JSON, so it's easy to back up or copy to another PC.

**Portable mode:** put an empty file called `portable.txt` next to `PebbleNotes.exe` and the notes are kept
in `notes.json` beside the exe instead (handy on a USB stick).

## Building it yourself

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
cd src
dotnet run
```

`build-release.ps1` makes both release zips in `publish\`. The icon is drawn by `assets/make_icon.py`
(needs Python with Pillow).

## How it works

| File | What it does |
|---|---|
| `src/App.xaml.cs` | Starts up (one copy at a time), and remakes the notes if Windows Explorer restarts |
| `src/StickyNotes.cs` | All the notes: loading, saving, stacking order, the first-run welcome note |
| `src/StickyNote.cs` | One note: writing, dragging, hold-at-the-side to delete, colours while writing, links, Copy/Paste |
| `src/NotePad.cs` | The orb and the pad inside it: peeling sheets off, the pad's colour, moving the orb, its menu |
| `src/NoteBin.cs` | The bin that shows at the side of the screen while a note is held there |
| `src/NotePaper.cs` | The paper look (light, grain, curl, shadows), the colours and small animation helpers |
| `src/DesktopLayer.cs` | Keeps the windows on the desktop layer: behind everything, still there after Win+D |
| `src/AutoStart.cs` | *Start with Windows* (the user's Run key) |
| `src/Native.cs` | The few Windows calls it needs, and turning mouse pixels into WPF units on scaled displays |

The notes are owned by Windows' desktop window (Progman), which is what keeps them behind your apps and on
show after Win+D. Each note is its own small transparent window, so only the paper takes clicks.

## Known limits

- Notes and the orb stay on the main monitor.
- Built and tested at 100% display scaling; scaled displays (125%, 150%) are supported in the code but
  haven't been tried on real hardware yet.

## Licence

MIT. See [LICENSE](LICENSE).
