# UI layout: keeping things from overlapping

The whole interface is on **UI Toolkit** (retained, flexbox layout) since 9 December 2026, on one panel
(`Kit/UiPanel.cs`), built with `Kit` and styled in `Resources/UI/FreeVelo.uss`:

- the menus (`HudMenu.cs`: rail and pages, `HudHomePage`, `HudGroupPage`, `HudWorkouts`, `HudTrainingPage` with ride
  detail, `HudDevices`, `HudSettings`), the ride summary (`HudSummary.cs`) and the workout editor
  (`WorkoutEditorView.cs`);
- the ride screen (`HudRide.cs`): metrics bar, side cards, elevation and workout profiles, gear pill, group ride,
  cues, the end-ride dialog;
- the overlays on top of everything (`HudOverlays.cs`): loading screen, benchmark card, friend requests, toasts.

Before, these screens were IMGUI (`OnGUI`), where every element computed its own rectangle on a 720-unit canvas.
That caused most of the reported UI bugs (cards on top of each other, buttons over text, texts leaving their box),
made text small on phones, and Unity calls IMGUI a legacy system not meant for runtime UI.

## Rules

1. **Sizes in dp.** The panel is scaled by the screen's density (dpi / 160) and the rider's text size
   (Settings → App → Text size: 1×, 1.15×, 1.3×; `UiPanel.TextFactors`), so text has the same physical size on
   every phone. Do not size things in pixels. A PC is different, see "On a PC" below.
2. **Flexbox, not positions.** Let rows and columns size from their content; avoid fixed widths and min-widths,
   the two ways an element can still overflow. Absolute positions only for layers (name tags, dialogs).
3. **Charts** are drawn with `Painter2D` (`Kit.Canvas`); labels and grips that need text or touch are elements
   placed over the drawing (see the workout editor's timeline).
4. **Both languages, both shapes.** German texts are longer than English ones; phones are wide (about 2.2:1),
   tablets narrow (4:3).

### The ride screen in particular

It is on screen for an hour at a time, over the 3D world, on a phone that is already busy (the CPU is the limit):

- **Built once per ride**, then only updated. A text is formatted and written only when its rounded value changes
  (seconds, km to two decimals, whole watts …), a style only when it changes (`Show`, `SetColor`, `SetBackground`).
- **No layout while riding.** Values sit in cells of fixed width (the six metrics share one font size, fitted to the
  bar's width once); progress bars change width in steps of 0.5 %; name tags and emojis move with
  `style.translate` and `UsageHints.DynamicTransform`.
- **Profiles redrawn only when they would look different** (`MarkDirtyRepaint` when the picture moves by a pixel),
  each as a few filled shapes (one per colour run) instead of a rectangle per column.
- **Side columns are stacks.** The left column hides a card that no longer fits below the others (never cuts it or
  lays it over another); the rider list takes the rows that are left. When the right column's card does not fit
  (low screen, large text) the ride screen goes compact (`fv-ride--compact`: optional lines hidden, big numbers
  smaller).
- The perf line's `hud` time is the C# side of all UI updates (`Hud.LateUpdate`); UI Toolkit's own layout and
  drawing run in the panel's update and show in the total CPU time.

### On a PC

FreeVelo runs there in a window that can be any size, often beside a video. Until 25 December 2026 the PC showed a
phone's picture blown up to the window, more than twice too big in full screen. Now `UiPanel.DesktopScale` decides:

- **Size**: the scaling set in Windows (`Screen.dpi / 96`) × 0.9, so body text is about 14 px at 100 %. A larger window
  shows more, not bigger things; only from about 1440 × 900 pixels on (at 100 %) everything grows a little, to be read
  from the bike. Text size steps are larger than on the phone (1×, 1.2×, 1.45×).
- **Too small for the layout** (menus 700 × 400 stylesheet pixels, the ride screen 480 wide): everything shrinks with
  the window, nothing is cut.
- **`fv-desktop`** on the root: lower buttons, an answer under the mouse (`:hover`), scroll bars on the pages. Put rules
  that suit only a mouse there; on a phone `:hover` would stick after a tap.
- **`fv-narrow`** on the root, below 880 stylesheet pixels (about 800 real ones at 100 %): narrower rail, no hints in the
  settings list, and a different ride screen (`HudRide.ArrangeRideScreen`): the metrics in three rows left and right of
  the power, the side columns next to each other, chips and warnings above them, emoji buttons below.
- A window higher than wide shows at least 60° across (`FreeVeloApp`), otherwise little more than the rider's back is seen.

The editor's Game view follows the build target: Android shows the phone, Windows the PC.

## The overflow check (`Kit/UiLayoutCheck.cs`)

In the editor and in development builds, after each layout of a menu page, full-screen view or the ride screen
(and once a second): an element of ours that sticks out of its parent, or a one-line text cut without "…", is
logged once as `UI overflow on <screen>: …`, outlined in red and added to `UiCheck.Problems`. Scroll content,
positioned parts (a slider knob, name tags) and parts marked `.fv-overhang` (the ride screen's power cell, taller
than the bar on purpose) are skipped.

Render shots can show any menu page at phone size: `"ui": [...]` with the page name (also `"summary"`,
`"editor"` and `"ride"`) and an optional `textSize`. `"ride"` starts a real ride with the simulated trainer and puts
it where the category shows something (0 free ride, 1 workout, 2 climb, 3 junction ahead, 4 workout on a climb,
5 end-ride dialog, 6 group ride, 7 group ride with a workout); the ride is dropped afterwards, never saved. The
group rides have made-up riders and emojis and no server (`GroupRideService.ShotBegin`; the rider's own lobby is
put back). Give it `"wait": 4` so power and speed settle.

`"desktop": true` with `"dpi": 96` shows the page as a window on a PC, e.g. `"width": 640, "height": 1032` for a third of
a Full HD screen.

What depends on the trainer can be shown too: `"trainer"` is `"none"`, `"sim"` (gets a grade) or `"neo"` (a simulated Tacx
Neo that shifts itself), with `"bikeGear"` (chainring ÷ cog), `"bikeGearKnown"` (0 not at all, 1 from the last ride,
2 read from the trainer) and `"virtualGears"` (0 off, 1 on). The ride categories 8 to 10 belong to it: 8 the hardest
virtual gear, 9 half a minute before an all-out effort, 10 in that effort. `"gearCheck": true` in the request rides the
app on the simulated Neo for a minute and a half and writes into the result's log which gears were chosen, what
reached the pedals and what the app's own gear check says. `"dropoutCheck": true` does the same for a trainer that can't be
heard for half a minute, in a workout and in a free ride; `"silentS": 9` shows the ride screen in such a moment (from 6 s on;
with 140 the ride has paused).

`"clicks": "ready locked"` adds Zwift Click units in these states (for the devices page); with `"category": 1` that page
also shows the hint that a tap on a locked one brings up.

Checked on 10 Dec 2026: the eight ride states in German and English, phone (2400 × 1080 at 400 and 420 dpi) and
tablet shape, all three text sizes, stretched texts and a camera cut-out: no overflow. Found and fixed on the way:
the ride screen's root shared the class `fv-ride` with the history rows (an opaque card over the 3D world); the
compact mode did not start when only a card grew, and inline `display` from `Show()` kept the optional lines in
compact mode; the emoji row went across the whole screen and took the columns' height (now at the foot of the
centre); the side columns grow with the screen width (26 %, 240–330 dp), so the junction hints are whole on
tablets.

## Possible next steps

- The PC layouts in Unity: so far checked only in a browser, with this stylesheet and made-up content (25 Dec 2026).
- A ride on a phone, and a real group ride with others (the shots have no server).
