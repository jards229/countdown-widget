# Countdown Widget

A small, fast countdown widget for the Windows desktop: giant type on a dark panel, a scrolling list of everything you are counting down to, and an optional sticky note. It can dock to the right edge of your screen like the taskbar does, reserving its own strip so maximized windows never cover it.

About 20 MB of RAM in a single process. Local only: no accounts, no network, no telemetry.

| Floating | Docked, one countdown | Docked, many countdowns |
|---|---|---|
| ![floating widget](docs/floating.png) | ![docked strip with a large sticky note](docs/docked-note.png) | ![docked strip with a long list](docs/docked-many.png) |

## Features
- **Many countdowns, fixed-size window.** The window never stretches. The list scrolls, fading at its edges when there is more, with a thin scrollbar (wheel, drag, or click the track). Up to 200 countdowns.
- **Adaptive big number.** Days while there are days left, then hours, then minutes, then seconds. "DONE" with the time since, once it passes.
- **Dock to the right edge.** Uses the Windows appbar API (the mechanism the taskbar uses). Hiding the widget gives the space back instantly; a crash or a killed process releases it too. It steps aside for fullscreen apps and re-registers if Explorer restarts.
- **Perpetual sticky note** (docked mode). Click and type; it saves as you type, atomically, and keeps a dated backup of the previous text each day for 14 days. Four paper colors.
- **Notifications** when a countdown hits zero (from the tray icon), tray icon, always-on-top toggle, optional start with Windows.
- **Crisp at any DPI**, per-monitor aware.

## Run it
Windows 10 or 11 with the **.NET 8 Desktop Runtime**.

Download `CountdownWidget.exe` from [Releases](../../releases), or build it yourself (below). It is a single small file. It is unsigned, so Windows SmartScreen may warn the first time.

## Controls
| Action | How |
|---|---|
| Move | Drag anywhere that is not a button or a list row (floating mode) |
| Switch event | Click a row, or scroll the wheel over the big number |
| Scroll the list | Wheel over the list, drag its scrollbar, or click its track |
| Add / edit / delete | `+` button; hover a row for `EDIT`, or double-click, or right-click |
| Keep on top | `TOP` (lit amber = on) |
| Dock | Right-click > **Dock to right edge** |
| Sticky note | Click the note; Esc or click elsewhere closes it. Wheel scrolls long notes. Color in the right-click menu |
| Hide | `-` or Alt+F4. The tray icon brings it back; **Quit** is in the tray menu |

## Your data
Everything lives in `%APPDATA%\CountdownWidget\`:
- `countdowns.json`: countdowns and settings (plain JSON). A corrupt file is kept as `countdowns.json.corrupt` and the app starts fresh.
- `sticky-note.txt` and `sticky-note.backup-YYYYMMDD.txt`: the note and its daily backups.

Back up by copying the folder. Run against another folder with `CountdownWidget.exe --data C:\some\folder`.

## Build and test
Requires the .NET 8 SDK.
```powershell
dotnet publish CountdownWidget.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
dotnet run --project tests\CountdownWidget.Tests      # unit tests
CountdownWidget.exe --shot shots                      # renders sample screenshots using throwaway data
```
Set `CW_SCALE=1.5` to preview another DPI scale in `--shot` mode.

## How it works
- `src/Widget.cs`: one borderless, per-pixel-alpha window drawn entirely by hand with GDI+ (no child controls). Pixels with alpha 0 are click-through; the empty background is alpha 1, invisible but still draggable.
- `src/Native.cs`: the DIB-backed surface pushed to Windows with `UpdateLayeredWindow`.
- `src/AppBar.cs`: screen-edge docking via `SHAppBarMessage`.
- `src/Store.cs`, `src/NoteStore.cs`, `src/TimeMath.cs`: validated storage, the note's atomic saves and backups, and time math. No UI, so they are unit-tested.
- `src/EditorForm.cs`, `src/CalendarPicker.cs`, `src/NoteEditor.cs`: dark add/edit dialog with a hand-drawn calendar (the native one ignores dark colors), and the in-place note editor.
- Fonts are Windows system fonts (Bahnschrift, Consolas); nothing is bundled or downloaded.

"Start with Windows" writes one value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` pointing at the exe's current path; re-toggle it if you move the exe.

## License
MIT. See [LICENSE](LICENSE).
