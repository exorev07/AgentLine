# AgentLine logo

What the logo is, the rules it follows and how its icon files are made.

## The mark

A **callout** (a speech bubble whose tail points down, at the taskbar) holding a **terminal
prompt**: a `>` and a short lavender cursor. The agent's info pops up from the taskbar, the way
the hover panel does, and the prompt says "a coding agent, in a terminal" without borrowing
anything from any agent's logo.

`logo.svg` is the master drawing (dark lines, for viewing on a light background). The project
README shows two copies of it, `docs/images/logo-light.svg` and `logo-dark.svg` (light lines,
for GitHub's dark theme), above the name in plain heading text.

## Rules it follows

- **Not an agent's logo**, nor anything like one (no spark, star or knot shapes). The agents'
  logos (Claude Code, Codex, Antigravity) are their makers' trademarks, and an app icon using
  one would look official. They only appear inside the widget and the hover panel, one per
  session (see the Trademarks section in the main README).
- One line colour and **one accent** (the cursor), AgentLine's lavender from the app's
  palette. No gradients, glow or shadows.
- Must read at **16 px** in the tray, on a dark and a light taskbar.

## Geometry

Drawn in a 24 x 24 grid, all strokes, no fills:

| Part | Path | Colour |
|---|---|---|
| Bubble, tail bottom-left | `M6 3h12a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3h-5.5L9 20.5V17H6a3 3 0 0 1-3-3V6a3 3 0 0 1 3-3Z` | line |
| Prompt `>` | `M7.5 7.5l2.5 2.5l-2.5 2.5` | line |
| Cursor | `M12.5 12.5h4` | accent |

- Stroke width 2 (2.4 when the 24-unit grid spans 20 px or less, so it doesn't go faint).
  The app icon (with its tile) uses 2.6 up to 48 px and 2.2 above.
- Round caps and round joins.
- With its strokes, the mark spans x 2 to 22 and y 2 to 21.5: 20 units, centred on (12, 11.75).
  The icons scale those 20 units, not the whole 24-unit grid, so the mark fills the icon:
  95% of a tray icon, 90% of the app icon's tile.

## Colours and files

| File | Used for | Line | Accent | Background | Sizes (px) |
|---|---|---|---|---|---|
| `AgentLine.ico` | exe, taskbar, Start menu, Task Manager (`<ApplicationIcon>`) | `#e8e6e1` | `#b3a4f2` | tile `#3a3a37`, corner radius 22% of the size, mark at 90% | 16 20 24 32 40 48 64 96 128 256 |
| `TrayDark.ico` | tray icon, dark taskbar | `#e8e6e1` | `#b3a4f2` | none | 16 20 24 32 40 48 64 |
| `TrayLight.ico` | tray icon, light taskbar | `#1f1e1d` | `#6650c9` | none | 16 20 24 32 40 48 64 |
| `Setup.ico` | the installer's file and taskbar button (`SetupIconFile`) | as `AgentLine.ico` | as `AgentLine.ico` | as `AgentLine.ico`, plus a lavender cube from 24 px up | 16 20 24 32 40 48 64 96 128 256 |

The app icon has a tile because one icon file can't change with the theme, and it has to
read on both. The tile is the divider grey `#3a3a37`, not the widget's `#262624`, so it stays
visible on the dark Start menu and next to solid taskbar icons. The tray icons have none, like
other tray icons, and the app switches between them live (`TrayIcon.cs`, following `Theme.cs`).

**Setup icon.** The app icon with a lavender outlined cube (a package) in the bottom-right
corner, so the installer is easy to tell from the app on the taskbar during an update and in
Downloads. Cube path `M0 -0.6L0.54 -0.3V0.32L0 0.62L-0.54 0.32V-0.3Z M-0.54 -0.3L0 0L0.54 -0.3M0 0V0.62`
in units of 30% of the icon size, centred at 79% of the size, lines 5.5% of the size (at least
1.2 px), round caps and joins, the tile colour inside. Tile and mark are cut away in a
see-through gap 4% of the size (at least 1 px) around the cube; the cursor stays whole. 16 and
20 px have no cube (it would be a dot). The wizard's own pictures and Settings > Apps keep the
plain logo; the uninstaller (`unins000.exe`) gets the setup icon, as Inno gives it the same one.

## Changing it

1. Edit the paths, colours or sizes in `make-icons.ps1` (and `logo.svg`, the two README
   copies in `docs/images/` and this file, to keep them in step).
2. Run it: `powershell -ExecutionPolicy Bypass -File src\AgentLine\Assets\Icons\make-icons.ps1`.
   It draws with WPF and needs nothing beyond Windows.
3. Rebuild and reinstall (`installer\build.ps1`, or `install.ps1` from source). Windows caches
   icons, so the Start menu shortcut (or a rebuilt setup file at the same path) may show the old
   one until Explorer restarts.
