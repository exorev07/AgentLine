# AgentLine logo

The record of how the logo was chosen and how it is built, so it can be changed later without
the design canvas it was made on (since deleted).

## The mark

A **callout** (a speech bubble whose tail points down, at the taskbar) holding a **terminal
prompt**: a `>` and a short lavender cursor. The idea: the agent's info popping up from the
taskbar, the way the hover flyout does. The prompt says "a coding agent, in a terminal" without
borrowing anything from any agent's logo.

`logo.svg` is the master drawing (dark lines, for viewing on a light background).
The project README shows two copies of it, `docs/images/logo-light.svg` and `logo-dark.svg`
(light lines, for GitHub's dark theme), above the name in plain heading text.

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
read on both. The tray icons have none, like other tray icons, and the app switches between
them live (`TrayIcon.cs`, following `Theme.cs`).

Sizing (changed because it looked smaller than other icons): the tile was first the
box's colour `#262624` with the 24-unit grid at 80%, so the visible mark was 22 px of a 32 px
Start menu cell; the dark Start menu (`#242424`) hid the tile. The tile is now the divider
grey `#3a3a37`, visible on dark Start, and the mark is scaled by its own bounds (above). The
tray mark went from 83% to 95% of the icon. Picked from a preview against "A: same tile,
bigger mark" and "B: lighter tile, same mark".

Second sizing change (2026-12-10; it looked smaller than its taskbar neighbours
while the settings window was open): the tile was already their size (24 px), but on a dark
taskbar it melts in, leaving a thin outline at 78% (about 19 px) next to solid icons. Options
were drawn at 24 px beside the real neighbours from a screenshot: A as it was; **B mark at 90%
with 2.6 strokes (chosen)**; C light `#e8e6e1` tile with dark lines (looked like Apple Music's
tile, and vanished on a light taskbar); D lighter `#5a5955` tile (washed out on both).

## Setup icon (2026-12-10)

The installer was hard to tell from the app on the taskbar during an update.
Most installers (Chrome, VS Code, Discord) do use the app's icon; a badge, as Visual Studio
Installer has, was chosen to set the setup file apart, in Downloads too. `Setup.ico` is the
app icon with a lavender (`#b3a4f2`, the accent) outlined cube, a package, in the bottom-right
corner: path `M0 -0.6L0.54 -0.3V0.32L0 0.62L-0.54 0.32V-0.3Z M-0.54 -0.3L0 0L0.54 -0.3M0 0V0.62`
in units of 30% of the icon size, centred at 79% of the size, lines 5.5% of the size (at least
1.2 px), round caps and joins, the tile colour inside. Tile and mark are cut away in a
see-through gap 4% of the size (at least 1 px) around the cube, so it stands apart on any
background; the cursor stays whole. 16 and 20 px have no cube (it would be a dot).
The rounds below were drawn in the accent of the time, Claude's coral orange; AgentLine got
its own lavender on 2026-12-20, and the cube kept its shape in the new colour.
Round 1, a down arrow in a circular badge, four colours: A light, **B accent (picked)**, C
accent with the arrow into a line, D dark (vanished on dark); a first badge at radius 23% cut
into the cursor, so it went to 18.5%. Round 2, an installer-like box
instead of the arrow, in B's badge: **E cube (picked)**, F box with a lid (looked like a waste
bin when small, the settings window's Uninstall icon), G arrow into an open box. Round 3, the
circle dropped, only a cube: **H accent outline (chosen, lines like the logo)**, I
solid accent faces with dark edges (bolder, but a fill).
The wizard's own pictures and Settings > Apps keep the plain logo; the uninstaller
(`unins000.exe`) gets the setup icon, as Inno gives it the same one. After a rebuild,
Explorer may keep showing the previous icon for the same setup file path (its icon cache);
a copy at another path, or an Explorer restart, shows the new one.

## Changing it

1. Edit the paths, colours or sizes in `make-icons.ps1` (and `logo.svg`, the two README
   copies in `docs/images/` and this file, to keep them in step).
2. Run it: `powershell -ExecutionPolicy Bypass -File src\AgentLine\Assets\Icons\make-icons.ps1`.
   It draws with WPF and needs nothing beyond Windows.
3. Rebuild and reinstall (`installer\build.ps1`, or `install.ps1` from source). Windows caches icons, so the Start menu shortcut
   may show the old one until it refreshes.

## How it was chosen (2026-12-05)

Every option was drawn large and at 32, 24 and 16 px on a dark (`#202020`) and a light
(`#eeeeee`) taskbar strip. All paths are in the same 24-unit grid; "line" parts are in the
line colour, "accent" parts in the accent of the time (Claude's coral orange; AgentLine's own
lavender replaced it on 2026-12-20).

**Round 1: four directions.** 2 (Prompt) was picked.

| # | Name | Idea | Line | Accent |
|---|---|---|---|---|
| 1 | Status box | The widget: a rounded box with a status dot and a text line | box `M5 6h14a3 3 0 0 1 3 3v6a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3V9a3 3 0 0 1 3-3Z` (drawn as a filled ring), bar `M12 12h5` | dot, circle r 2 at (8, 12) |
| 2 | Prompt | A terminal prompt with a waiting cursor | `M5 7l5 5l-5 5` | `M13 17h6` |
| 3 | Taskbar tile | An app tile with two text lines, a "running" pill in the accent under it | `M8 2.5h8a4 4 0 0 1 4 4v6a4 4 0 0 1-4 4H8a4 4 0 0 1-4-4v-6a4 4 0 0 1 4-4ZM8.5 8h7M8.5 11.5h4` | `M9.5 21h5` |
| 4 | Line through A | An A whose crossbar runs past both legs | `M5.5 20L12 4l6.5 16` | `M2.5 15h19` |

**Round 2: the prompt, plus a cue for "the agent's info".** The aim was something
showing information about the agent; 4 (Callout) was picked.

| # | Name | Line | Accent |
|---|---|---|---|
| 1 | Original prompt | `M5 7l5 5l-5 5` | `M13 17h6` |
| 2 | Status dot (grey cursor, accent dot) | `M5 7l5 5l-5 5M13 17h6` | dot, circle r 2.2 at (16.5, 8.5) |
| 3 | Info lines (like the box's two lines) | `M4 7l5 5l-5 5M13 8h7` | `M13 16h4` |
| 4 | Callout | the bubble and `>` above | `M12.5 12.5h4` |
| 5 | Prompt in the box (widget shape) | `M5 5h14a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3V8a3 3 0 0 1 3-3ZM6.5 9.5l2.5 2.5l-2.5 2.5` | `M11.5 14.5h5` |

**Round 3: close variants of the callout.** The original was kept.
The others, in case it ever needs to hold up better at 16 px or change character:

| # | Name | Line | Accent |
|---|---|---|---|
| 4a | Centre tail, larger prompt and cursor (reads best at 16 px) | `M6 3h12a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3h-4l-2 3l-2-3H6a3 3 0 0 1-3-3V6a3 3 0 0 1 3-3ZM7 6.5l3.5 3.5l-3.5 3.5` | `M12.5 13.5h5` |
| 4b | Tail on the right, toward the tray | `M6 3h12a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3h-3v3.5L11.5 17H6a3 3 0 0 1-3-3V6a3 3 0 0 1 3-3ZM7.5 7.5l2.5 2.5l-2.5 2.5` | `M12.5 12.5h4` |
| 4c | Rounder, with a small centre notch (like Windows 11 flyouts) | `M8 3h8a5 5 0 0 1 5 5v4a5 5 0 0 1-5 5h-2.5L12 19.5L10.5 17H8a5 5 0 0 1-5-5V8a5 5 0 0 1 5-5ZM7.5 7.5l2.5 2.5l-2.5 2.5` | `M12.5 12.5h4` |

The tile for the app icon and the separate light/dark tray icons were decided when the
chosen mark was turned into icon files, not on the canvas.
