# Crumple

**Throw a file away by flinging it into a screen corner.**

Drag a file into any corner of your screen and let go. It scrunches into a paper ball, gets flung into
the corner, and lands in the **Recycle Bin**. A small card says *Crumpled report.pdf* with an **Undo**
button, and Undo puts it back exactly where it was.

Free and open source (MIT) · Windows 10 and 11 · by [p4rkr](https://p4rkr.online)

## Get it

1. Download **Crumple-…-win-x64.zip** from the [latest release](../../releases/latest) and unzip it.
2. Run **Crumple.exe**. A card says *Crumple is running in the tray*; that's it.
3. Optional: tray icon → **Start with Windows**.

Nothing to install, no account, no internet needed. It's one file; put it wherever you like (for
example `Documents\Apps\Crumple.exe`) before turning on *Start with Windows*.

> **"Windows protected your PC"?** New downloads that aren't code-signed yet get that screen. Click
> **More info → Run anyway**. Every line of the code is in this repository if you'd like to check first.

## How it behaves

- **Corners only exist while you drag.** Nothing sits in your corners the rest of the time, so Start,
  Show desktop and anything else in a corner work as normal.
- **They only light up for files.** Dragging text, links or windows doesn't trigger anything.
- **All four corners, on every screen**, but only *outer* corners, where the mouse actually stops. A
  corner where two monitors meet isn't one. Pick corners in the tray menu.
- **Stays out of the way:** no corners while a game, video or presentation is full screen, and the
  animation and cards never steal focus.
- **Sound:** a soft paper crinkle (tray → *Paper sound* to turn it off; always silent in full screen).

## You can't lose anything

- **Crumple never deletes.** It asks Windows to move items to the Recycle Bin. If Windows can't recycle
  something (too big for the bin, bin turned off), Windows itself asks before deleting it for good.
- **Undo** on the card puts it straight back. If a new file took the name meanwhile, the old one comes
  back as `name (restored).ext`. Tray → *Undo: put back…* works later too, even after a restart.
- **It refuses** (red glow, and a card says why): whole drives, Windows, Program Files, your main
  folders themselves (Desktop, Documents, Downloads, Pictures, OneDrive…) and anything containing them,
  system files, and anything on a **network or USB drive** (those have no Recycle Bin). If any dragged
  item is refused, none of them are crumpled.
- The drop always counts as a **copy**, never a move, so the app you dragged from never deletes
  anything itself.

## Tray menu

**On** · **Corners** (which corners, every screen) · **Paper sound** · **Start with Windows** ·
**Undo: put back…** · **Open the Recycle Bin** · **About** · **Quit**

## Privacy

Everything happens on your PC. Crumple never connects to the internet. It keeps three small files in
`%APPDATA%\Crumple`: `settings.json`, `history.json` (the last 20 crumples, so Undo survives a restart)
and `crumple.log` (capped at 512 KB). Delete that folder to forget everything.

## Uninstall

Tray → untick **Start with Windows** → **Quit**. Delete `Crumple.exe` and, if you like, the
`%APPDATA%\Crumple` folder.

## For tinkerers

- `settings.json`: `Enabled`, `TopLeft`, `TopRight`, `BottomLeft`, `BottomRight`, `AllScreens`, `Sound`,
  `CardSeconds` (3–60). Edit it, then run `Crumple.exe --reload`.
- `Crumple.exe --quit`, `--reload` and `--undo` talk to the running copy (only your own Windows user can).

## Building

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
cd src\Crumple
dotnet build                  # quick debug build
dotnet publish -c Release     # one self-contained Crumple.exe in bin\Release\net10.0-windows\win-x64\publish
```

C# / WinForms. The corners, paper and cards are Win32 layered windows painted with GDI+, the corners are
OLE drop targets, and a low-level mouse hook on its own thread notices when a drag starts. No third-party
packages.

Built with help from AI coding tools; designed, tested and released by p4rkr.

## License

[MIT](LICENSE) © 2026 p4rkr
