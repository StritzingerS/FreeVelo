# UI layout: keeping things from overlapping

The UI runs on two systems (since 29 November 2026):

- **UI Toolkit** (retained, flexbox layout): all menus (`HudMenu.cs`: rail and pages, `HudHomePage`, `HudGroupPage`,
  `HudWorkouts`, `HudTrainingPage` with ride detail, `HudDevices`, `HudSettings`), the ride summary
  (`HudSummary.cs`) and the workout editor (`WorkoutEditorView.cs`). Built with `Kit` and `UiPanel`, styled in
  `Resources/UI/FreeVelo.uss`.
- **IMGUI** (immediate mode, `Hud.OnGUI`): the ride screen (metrics bar, side cards, profiles, climb view, gear
  control, group ride), the loading screen, the benchmark screen, toasts, the friend-request card and the keyboard
  bar. Every element computes its own rectangle on a virtual canvas of 720 units height scaled to the screen.

Hand-computed IMGUI rectangles caused most of the reported UI bugs (cards on top of each other, buttons over text,
texts leaving their box). New screens go to UI Toolkit; the rules below keep both systems in check.

## UI Toolkit screens

1. **Sizes in dp.** The panel is scaled by the screen's density (dpi / 160) and the rider's text size
   (Settings → App → Text size: 1×, 1.15×, 1.3×; `UiPanel.TextFactors`), so text has the same physical size on
   every phone. Do not size things in pixels.
2. **Flexbox, not positions.** Let rows and columns size from their content; avoid fixed widths and min-widths,
   the two ways an element can still overflow.
3. **Charts** are drawn with `Painter2D` (`Kit.Canvas`); labels and grips that need text or touch are elements
   placed over the drawing (see the workout editor's timeline).
4. **Both languages, both shapes.** German texts are longer than English ones; phones are wide (about 2.2:1),
   tablets narrow (4:3).

### The overflow check (`Kit/UiLayoutCheck.cs`)

In the editor and in development builds, after each layout of a menu page or full-screen view: an element of ours
that sticks out of its parent, or a one-line text cut without "…", is logged once as `UI overflow: …`, outlined in
red and added to `UiCheck.Problems`. Scroll content and positioned parts (a slider knob) are skipped.

Render shots can show any page at phone size: `"ui": [...]` with the page name (also `"summary"` and `"editor"`)
and an optional `textSize`.

## IMGUI screens (ride screen and overlays)

1. **Stacks, not fixed positions.** Cards that can appear together share a column and take the next free place.
   On the ride screen the left column is `TakeLeft(width, height, out rect)` in `Hud.cs`; a card that does not fit
   is left out for now. Never give two optional cards the same fixed position.
2. **Sizes from content.** Button widths come from `Ui.ButtonWidth`; rows that must fit a width are scaled to it.
   Heights of pop-up cards are the sum of their parts.
3. **Text never leaves its box.** Use `Clip(style)` for single lines that may be long (names, titles), and shrink
   or wrap where every character matters (see the "next block" line of the workout box).
4. **Styles once.** Ask `Theme.With(...)` for a variant; it is made once and shared. Never change a returned
   style afterwards.
5. **Both languages, both shapes**, as above. The canvas is at least 1152 units wide on 4:3 tablets.

Note: the text-size setting does not reach the IMGUI screens; their scale follows the screen height only.

### The overlap check (`UiCheck.cs`)

In the editor and in development builds every IMGUI card and button drawn in a frame is recorded. Afterwards:

- two cards may not intersect unless one contains the other;
- two buttons may not intersect;
- a button may not stick out of a card it touches.

Collisions are outlined in red on the screen and logged once as `UI overlap on <screen>: …` (Unity console /
device log; `UiCheck.Problems` holds them for tooling). Things inside scroll views are skipped, and whatever is
drawn after `UiCheck.Modal()` (dialogs, toasts) is on its own layer. A card that sticks out of another on purpose
is drawn with `Ui.Card(..., overlaps: true)`.

Not covered: text that is too long for its label (rule 3), and elements drawn with plain `Ui.Rect` or `GUI.Label`.

## Possible next steps

- The ride screen on UI Toolkit: the text-size setting would apply while riding and one layout system would
  remain. Decide with the perf log's `hud` time from a phone ride (CPU per frame of `Hud.OnGUI`); the elevation
  profiles are drawn as many thin rectangles and would become one `Painter2D` drawing.
- Toasts, the friend-request card and the loading screen as UI Toolkit overlays (small, independent of the ride
  screen).
- A walk through the ride-screen states (workout, group ride, climb, junction; German and English; phone and
  tablet shape) with render shots and the list of `UiCheck.Problems`.
