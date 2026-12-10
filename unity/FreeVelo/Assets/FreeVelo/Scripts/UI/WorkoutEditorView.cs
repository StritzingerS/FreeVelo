using System;
using System.Collections.Generic;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Core.Workouts;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// Workout editor screen (UI Toolkit): zone palette (tap to add after the selection, or drag onto the timeline),
    /// timeline with drag &amp; drop (drag a block to move it, its top edge to change power, its right edge to change
    /// duration), panel with fine adjustment for the selected block, undo/redo, save. The page scrolls when the
    /// screen is low; while a finger drags on the palette or the timeline it stays put.
    /// </summary>
    public sealed partial class Hud
    {
        private enum Gesture
        {
            None,
            PendingMove,
            Move,
            Power,
            PowerRampEnd,
            Duration,
            PendingPalette,
            Palette,
        }

        private WorkoutEditor _editor;
        private bool _editingBuiltIn;
        private string _editorName;
        private bool _confirmDiscard;
        private Gesture _gesture;
        private int _gestureIndex;
        private Vector2 _gestureStart;
        private double _gestureValue;
        private float _gestureSecondsPerPx;
        private int _paletteItem;
        private int _dropIndex = -1;
        private readonly List<(int Index, Rect Rect)> _blockRects = new List<(int, Rect)>();

        private VisualElement _timeline;
        private VisualElement _timelineCanvas;
        private VisualElement _timelineOverlay;
        private ScrollView _editorScroll;
        private Vector2 _editorScrollHeld;

        // Zone palette: label key, % FTP (middle of the Coggan zone).
        private static readonly (string Label, double Percent)[] Palette =
        {
            ("Z1", 50), ("Z2", 68), ("Z3", 83), ("Z4", 98), ("Z5", 113), ("Z6", 135),
        };

        /// <summary>Intensity of a zone button: typical value of the rider's own zone.</summary>
        private static double PalettePercent(int item) => AppSettings.Zones.TypicalPercent(item, AppSettings.FtpW);

        private const int RampItem = 6;
        private const int FreeItem = 7;
        private const int IntervalItem = 8;

        /// <summary>Height of the timeline (dp).</summary>
        private const float TimelineH = 190;

        private void OpenEditor(Workout workout, bool builtIn)
        {
            _editor = workout != null
                ? new WorkoutEditor(workout, AppSettings.FtpW)
                : WorkoutEditor.CreateNew(L.Get("new_workout"), AppSettings.FtpW);
            _editingBuiltIn = builtIn;
            _editorName = _editor.Workout.Name.Get(AppSettings.Language);
            _confirmDiscard = false;
            _gesture = Gesture.None;
            _dropIndex = -1;
            _editor.Selected = _editor.Blocks.Count > 0 ? 0 : -1;
            _page = Page.Editor;
        }

        private void CloseEditor()
        {
            _editor = null;
            _page = Page.Workouts;
        }

        // ------------------------------------------------------------------ screen

        private void BuildEditor(VisualElement screen, Binder b)
        {
            var ed = _editor;
            screen.AddToClassList("fv-fullscreen--opaque");
            _editorScroll = NewScroll("fv-page");
            _editorScroll.contentContainer.AddToClassList("fv-page-content");
            screen.Add(_editorScroll);
            var page = _editorScroll.contentContainer;

            // The FTP may change in the settings while the editor is open (not really, but the stats follow it).
            b.Add(() => ed.FtpW = AppSettings.FtpW);

            // ---- top bar: back, name, undo / redo, unit, save
            var bar = new VisualElement();
            bar.AddToClassList("fv-editor-bar");
            var back = Kit.Dynamic(b, () => _confirmDiscard.ToString(), (box, _) => box.Add(Kit.Button(null, null, () => EditorBack(b),
                () => _confirmDiscard ? ButtonKind.Danger : ButtonKind.Secondary, _confirmDiscard ? Icon.Undo : Icon.ChevronLeft)));
            bar.Add(back);

            // Any other tap: the back button no longer discards.
            screen.RegisterCallback<PointerDownEvent>(e =>
            {
                if (_confirmDiscard && !IsInside(e.target as VisualElement, back)) _confirmDiscard = false;
            }, TrickleDown.TrickleDown);

            var name = Kit.Input(_editorName, 60, L.Get("name"));
            name.AddToClassList("fv-editor-name");
            name.RegisterValueChangedCallback(e =>
            {
                _editorName = e.newValue;
                ed.Rename(e.newValue);
            });
            b.Add(() =>
            {
                if (name.focusController?.focusedElement != name && name.value != _editorName) name.SetValueWithoutNotify(_editorName);
            });
            bar.Add(name);

            // One wrapping row (no nested wrapping rows: their height came out wrong when both wrapped).
            bar.Add(Kit.Button(b, null, ed.Undo, null, Icon.Undo, () => ed.CanUndo));
            bar.Add(Kit.Button(b, null, ed.Redo, null, Icon.Redo, () => ed.CanRedo));
            var unit = Kit.Segmented(b, new[] { "%", "W" }, () => UsesWatts(ed.Workout) ? 1 : 0, i => ed.SetUnit(i == 1));
            unit.AddToClassList("fv-seg--unit");
            bar.Add(unit);
            bar.Add(Kit.Dynamic(b, () => _editingBuiltIn.ToString(), (box, bb) =>
            {
                if (_editingBuiltIn) box.Add(Kit.Button(bb, () => L.Get("save_copy"), () => SaveEditor(asCopy: true), null, Icon.Copy));
                box.Add(Kit.Button(bb, () => L.Get("save"), () => SaveEditor(asCopy: false), () => ButtonKind.Primary, Icon.Check));
            }, "fv-row fv-editor-saves"));
            page.Add(bar);

            // ---- stats chips
            page.Add(Kit.Dynamic(b, () => $"{ed.Workout.TotalDurationS}|{ed.EstimatedTss():0}|{ed.FtpW}|{ed.IsDirty}", (box, _) =>
            {
                box.Add(Kit.Chip(Ui.Clock(ed.Workout.TotalDurationS), Theme.Info, Icon.Timer));
                box.Add(Kit.Chip($"TSS {ed.EstimatedTss():0}", Theme.Accent, Icon.Bolt));
                box.Add(Kit.Chip($"FTP {ed.FtpW} W", Theme.Muted));
                if (ed.IsDirty) box.Add(Kit.Chip(L.Get("unsaved"), Theme.Warning, Icon.Edit));
            }, "fv-chips"));

            // ---- palette
            page.Add(Kit.Dynamic(b, () => $"{ed.OpenRepeat != null}|{AppSettings.FtpW}", (box, bb) =>
            {
                int items = ed.OpenRepeat != null ? 8 : 9;
                for (int i = 0; i < items; i++) box.Add(PaletteItem(bb, b, i));
            }, "fv-palette"));

            // ---- inside a repeat block: what is being edited and "done"; otherwise how the editor works
            page.Add(Kit.Dynamic(b, () => (ed.OpenRepeat != null).ToString(), (box, bb) =>
            {
                if (ed.OpenRepeat == null)
                {
                    box.Add(Kit.Text(L.Get("editor_hint"), "fv-hint"));
                    return;
                }

                var row = Kit.Row("fv-editor-crumb");
                var icon = Kit.IconImage(Icon.Reset);
                icon.style.unityBackgroundImageTintColor = Theme.Accent;
                row.Add(icon);
                // No "Done" here: the back button at the top left leads out of the intervals (owner, 30 Nov 2026).
                row.Add(Kit.Text($"{L.Get("intervals")} ×{ed.OpenRepeat.Count} — {L.Get("editing_intervals")}", "fv-body fv-accent fv-grow fv-gap-left"));
                box.Add(row);
            }, "fv-editor-hint"));

            // ---- timeline
            _timeline = new VisualElement();
            _timeline.AddToClassList("fv-timeline");
            _timeline.style.height = TimelineH;
            _timelineCanvas = Kit.Canvas((p, _) => DrawTimeline(p), "fv-timeline-layer");
            _timelineOverlay = new VisualElement { pickingMode = PickingMode.Ignore };
            _timelineOverlay.AddToClassList("fv-timeline-layer");
            _timeline.Add(_timelineCanvas);
            _timeline.Add(_timelineOverlay);
            RegisterTimelineInput(b);
            _timeline.RegisterCallback<GeometryChangedEvent>(_ => RefreshTimeline());
            b.Add(RefreshTimeline);
            page.Add(_timeline);

            // ---- selected block
            page.Add(Kit.Dynamic(b, () => $"{ed.Selected}|{ed.SelectedBlock?.GetType().Name}|{ed.OpenDepth}|{UsesWatts(ed.Workout)}|{ed.Blocks.Count}",
                (box, bb) => BuildBlockPanel(box, bb), "fv-card fv-editor-panel"));
        }

        /// <summary>
        /// The back button: inside a repeat block back to the whole workout; otherwise out of the
        /// editor, with unsaved changes only on a second tap.
        /// </summary>
        private void EditorBack(Binder b)
        {
            var ed = _editor;
            if (ed == null) return;
            if (ed.OpenRepeat != null)
            {
                ed.CloseRepeat();
                _confirmDiscard = false;
                b.Run();
                return;
            }

            if (!ed.IsDirty || _confirmDiscard)
            {
                CloseEditor();
                return;
            }

            _confirmDiscard = true;
            Ui.Toast(L.Get("discard_hint"));
            b.Run();
        }

        private static bool IsInside(VisualElement e, VisualElement parent)
        {
            for (; e != null; e = e.parent)
            {
                if (e == parent) return true;
            }

            return false;
        }

        private void SaveEditor(bool asCopy)
        {
            var library = WorkoutStore.Library;
            var workout = _editor.Workout;
            if (workout.Blocks.Count == 0)
            {
                Ui.Toast("✗ " + L.Get("empty_workout"));
                return;
            }

            if (asCopy || string.IsNullOrEmpty(workout.Id))
            {
                if (asCopy) workout.Name = new LocalizedText($"{workout.Name.Get(AppSettings.Language)} ({L.Get("copy")})");
                workout.Id = library.UniqueId(workout.Name.Get("en"));
                workout.Category = WorkoutCategory.Custom;
                _editorName = workout.Name.Get(AppSettings.Language);
                _editingBuiltIn = false;
            }

            library.Save(WorkoutFiles.Clone(workout));
            _editor.MarkSaved();
            _confirmDiscard = false;
            Ui.Toast("✓ " + L.Get("saved"));
        }

        private static bool UsesWatts(Workout w) => Targets(w.Blocks).Any(t => t.Unit == TargetUnit.Watts);

        private static IEnumerable<PowerTarget> Targets(IEnumerable<WorkoutBlock> blocks)
        {
            foreach (var b in blocks)
            {
                switch (b)
                {
                    case SteadyBlock s: yield return s.Target; break;
                    case RampBlock r:
                        yield return r.From;
                        yield return r.To;
                        break;
                    case RepeatBlock rep:
                        foreach (var t in Targets(rep.Blocks)) yield return t;
                        break;
                }
            }
        }

        // ------------------------------------------------------------------ palette

        private VisualElement PaletteItem(Binder bb, Binder b, int item)
        {
            var tile = new VisualElement();
            tile.AddToClassList("fv-palette-item");
            if (item < Palette.Length)
            {
                tile.style.backgroundColor = ZoneColor(PalettePercent(item) / 100.0 * AppSettings.FtpW, AppSettings.FtpW);
                tile.Add(Kit.Text(Palette[item].Label, "fv-palette-title"));
                tile.Add(Kit.Text($"{PalettePercent(item):0} %", "fv-palette-sub"));
            }
            else
            {
                tile.AddToClassList("fv-palette-item--other");
                tile.Add(Kit.IconImage(item == RampItem ? Icon.Route : item == FreeItem ? Icon.Bike : Icon.Reset));
                tile.Add(Kit.Text(item == RampItem ? L.Get("ramp") : item == FreeItem ? L.Get("free") : L.Get("intervals"), "fv-palette-sub fv-one-line"));
            }

            bb.Add(() => tile.EnableInClassList("fv-palette-item--dragging", _gesture == Gesture.Palette && _paletteItem == item));

            tile.RegisterCallback<PointerDownEvent>(e =>
            {
                if (_gesture != Gesture.None || _editor == null) return;
                _gesture = Gesture.PendingPalette;
                _paletteItem = item;
                _gestureStart = e.position;
                HoldScroll(true);
                tile.CapturePointer(e.pointerId);
                e.StopPropagation();
            });
            tile.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!tile.HasPointerCapture(e.pointerId)) return;
                HoldScroll(false);
                var before = _gesture;
                UpdateGesture(_timeline.worldBound, e.position);
                if (before != _gesture) b.Run();
                else RefreshTimeline();
                e.StopPropagation();
            });
            tile.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!tile.HasPointerCapture(e.pointerId)) return;
                tile.ReleasePointer(e.pointerId);
                FinishGesture(_timeline.worldBound, e.position);
                b.Run();
                e.StopPropagation();
            });
            tile.RegisterCallback<PointerCaptureOutEvent>(_ => CancelGesture(b, Gesture.PendingPalette, Gesture.Palette));
            return tile;
        }

        /// <summary>
        /// While a finger drags on the palette or the timeline the page must not scroll with it: the offset from the
        /// start of the drag is put back.
        /// </summary>
        private void HoldScroll(bool start)
        {
            if (_editorScroll == null) return;
            if (start) _editorScrollHeld = _editorScroll.scrollOffset;
            else if (_editorScroll.scrollOffset != _editorScrollHeld) _editorScroll.scrollOffset = _editorScrollHeld;
        }

        /// <summary>The pointer was taken away mid-gesture (another touch, the app paused): nothing happens.</summary>
        private void CancelGesture(Binder b, params Gesture[] kinds)
        {
            if (!kinds.Contains(_gesture)) return;
            if (_gesture == Gesture.Duration || _gesture == Gesture.Power || _gesture == Gesture.PowerRampEnd) _editor?.EndGesture();
            _gesture = Gesture.None;
            _dropIndex = -1;
            b.Run();
        }

        // ------------------------------------------------------------------ timeline

        private float SecondsPerPx(Rect timeline)
        {
            if ((_gesture == Gesture.Duration || _gesture == Gesture.Power || _gesture == Gesture.PowerRampEnd) && _gestureSecondsPerPx > 0) return _gestureSecondsPerPx;
            int total = Mathf.Max(60, _editor.Blocks.Sum(BlockSeconds));
            return total / Mathf.Max(1, timeline.width - 20);
        }

        /// <summary>Width of a block on the timeline: repeat blocks show their children once.</summary>
        private static int BlockSeconds(WorkoutBlock b) => b is RepeatBlock r ? r.Blocks.Sum(c => c.TotalDurationS) : b.TotalDurationS;

        private static float PercentToY(Rect t, double percent) => t.yMax - 8 - (Mathf.Clamp((float)percent, 0, 170) / 170f * (t.height - 36));

        /// <summary>Where each block is (panel coordinates, like the pointer events).</summary>
        private void LayoutBlocks(Rect t)
        {
            _blockRects.Clear();
            float spp = SecondsPerPx(t);
            float x = t.x + 10;
            for (int i = 0; i < _editor.Blocks.Count; i++)
            {
                float width = Mathf.Max(14, BlockSeconds(_editor.Blocks[i]) / spp);
                _blockRects.Add((i, new Rect(x, t.y + 6, width, t.height - 12)));
                x += width;
            }
        }

        private void RefreshTimeline()
        {
            if (_timeline == null || _editor == null) return;
            var t = _timeline.worldBound;
            if (t.width < 2) return;
            _timelineCanvas.MarkDirtyRepaint();
            LayoutBlocks(t);

            // Texts and handles over the drawing (Painter2D draws no text).
            var overlay = _timelineOverlay;
            overlay.Clear();
            int ftp = _editor.FtpW;
            float ftpY = PercentToY(t, 100) - t.y;
            TimelineLabel(overlay, "FTP", t.width - 60, ftpY - 20, 50, "fv-timeline-axis");
            foreach (var (index, rect) in _blockRects)
            {
                var block = _editor.Blocks[index];
                float bx = rect.x - t.x, bw = rect.width;
                switch (block)
                {
                    case SteadyBlock s:
                        PowerLabel(s.Target.ToPercent(ftp), s.Target.ToPercent(ftp));
                        break;
                    case RampBlock r:
                        PowerLabel(r.From.ToPercent(ftp), r.To.ToPercent(ftp));
                        break;
                    case FreeRideBlock f:
                        TimelineLabel(overlay, f.IsMaxEffort ? "MAX" : L.Get("free"), bx, PercentToY(t, 75) - t.y - 24, bw);
                        break;
                    case RepeatBlock rep:
                        TimelineLabel(overlay, $"×{rep.Count}", bx, 12, bw);
                        break;
                }

                if (bw > 46) TimelineLabel(overlay, Ui.Clock(block.TotalDurationS), bx, t.height - 30, bw);

                if (index == _editor.Selected)
                {
                    foreach (var h in Handles(t, rect, block))
                    {
                        var knob = new VisualElement { pickingMode = PickingMode.Ignore };
                        knob.AddToClassList("fv-knob");
                        knob.style.left = Mathf.Clamp(h.Rect.center.x - t.x, 12, t.width - 12) - 12;
                        knob.style.top = Mathf.Clamp(h.Rect.center.y - t.y, 12, t.height - 12) - 12;
                        overlay.Add(knob);
                    }
                }

                void PowerLabel(double from, double to)
                {
                    // Above the grip when the block is selected.
                    float lift = index == _editor.Selected ? 38 : 24;
                    if (bw > 40) TimelineLabel(overlay, PowerText(from, to), bx, PercentToY(t, Math.Max(from, to)) - t.y - lift, bw);
                }
            }
        }

        private static void TimelineLabel(VisualElement parent, string text, float x, float y, float width, string classes = "fv-timeline-label")
        {
            var label = Kit.Text(text, classes);
            label.style.left = x;
            label.style.top = Mathf.Max(2, y);
            label.style.width = width;
            parent.Add(label);
        }

        private void DrawTimeline(Painter2D p)
        {
            if (_editor == null) return;
            var t = _timeline.worldBound;
            int ftp = _editor.FtpW;
            Rect Local(Rect r) => new Rect(r.x - t.x, r.y - t.y, r.width, r.height);
            float Y(double percent) => PercentToY(t, percent) - t.y;
            float bottom = t.height - 8;

            Kit.FillRect(p, new Rect(4, Y(100), t.width - 8, 1), new Color(1, 1, 1, 0.25f));

            foreach (var (index, rect) in _blockRects)
            {
                if (index >= _editor.Blocks.Count) break;
                var block = _editor.Blocks[index];
                var r = Local(rect);
                float alpha = _gesture == Gesture.Move && _gestureIndex == index ? 0.35f : 1f;
                switch (block)
                {
                    case SteadyBlock s: Bar(r.x, r.width, s.Target.ToPercent(ftp), s.Target.ToPercent(ftp)); break;
                    case RampBlock rb: Bar(r.x, r.width, rb.From.ToPercent(ftp), rb.To.ToPercent(ftp)); break;
                    case FreeRideBlock _: Free(r.x + 1, r.width - 2); break;
                    case RepeatBlock rep:
                    {
                        float cx = r.x;
                        float scale = r.width / Mathf.Max(1, rep.Blocks.Sum(c => c.TotalDurationS));
                        foreach (var child in rep.Blocks)
                        {
                            float w = child.TotalDurationS * scale;
                            switch (child)
                            {
                                case SteadyBlock s: Bar(cx, w, s.Target.ToPercent(ftp), s.Target.ToPercent(ftp)); break;
                                case RampBlock rb: Bar(cx, w, rb.From.ToPercent(ftp), rb.To.ToPercent(ftp)); break;
                                default: Free(cx, w - 1); break;
                            }

                            cx += w;
                        }

                        Kit.FillRect(p, new Rect(r.x + 2, 8, r.width - 4, 3), new Color(1, 1, 1, 0.8f * alpha));
                        break;
                    }
                }

                if (index == _editor.Selected)
                {
                    p.strokeColor = Theme.Text;
                    p.lineWidth = 3;
                    p.BeginPath();
                    p.MoveTo(new Vector2(r.x - 1, 4));
                    p.LineTo(new Vector2(r.xMax + 1, 4));
                    p.LineTo(new Vector2(r.xMax + 1, t.height - 4));
                    p.LineTo(new Vector2(r.x - 1, t.height - 4));
                    p.ClosePath();
                    p.Stroke();
                }

                void Bar(float bx, float bw, double fromPct, double toPct)
                {
                    int steps = Mathf.Abs((float)(toPct - fromPct)) < 0.5 ? 1 : Mathf.Clamp(Mathf.CeilToInt(bw / 5), 1, 400);
                    for (int i = 0; i < steps; i++)
                    {
                        double pct = fromPct + ((toPct - fromPct) * (i + 0.5) / steps);
                        float top = Y(pct);
                        var c = ZoneColor(pct / 100.0 * ftp, ftp);
                        c.a = alpha;
                        Kit.FillRect(p, new Rect(bx + (i * bw / steps), top, Mathf.Max(1, (bw / steps) - (steps == 1 ? 1 : 0) + (steps == 1 ? 0 : 0.5f)), bottom - top), c);
                    }
                }

                void Free(float fx, float fw)
                {
                    float top = Y(75);
                    Kit.FillRect(p, new Rect(fx, top, fw, bottom - top), new Color(0.55f, 0.58f, 0.62f, 0.75f * alpha));
                }
            }

            if (_dropIndex >= 0)
            {
                float dropX = _dropIndex < _blockRects.Count ? _blockRects[_dropIndex].Rect.x - t.x : (_blockRects.Count > 0 ? _blockRects[_blockRects.Count - 1].Rect.xMax - t.x : 10);
                Kit.FillRect(p, new Rect(dropX - 3, 4, 6, t.height - 8), Theme.Accent);
            }
        }

        private string PowerText(double fromPct, double toPct)
        {
            bool watts = UsesWatts(_editor.Workout);
            string One(double p) => watts ? $"{p / 100.0 * _editor.FtpW:0}W" : $"{p:0}%";
            return Mathf.Abs((float)(toPct - fromPct)) < 0.5 ? One(fromPct) : $"{One(fromPct)}→{One(toPct)}";
        }

        /// <summary>The grips of the selected block (touch areas, panel coordinates).</summary>
        private IEnumerable<(Gesture Kind, Rect Rect)> Handles(Rect t, Rect rect, WorkoutBlock block)
        {
            int ftp = _editor.FtpW;
            if (!(block is RepeatBlock)) yield return (Gesture.Duration, new Rect(rect.xMax - 18, t.center.y - 26, 36, 52));
            switch (block)
            {
                case SteadyBlock s:
                    yield return (Gesture.Power, new Rect(rect.center.x - 26, PercentToY(t, s.Target.ToPercent(ftp)) - 18, 52, 36));
                    break;
                case RampBlock r:
                    yield return (Gesture.Power, new Rect(rect.x + 2, PercentToY(t, r.From.ToPercent(ftp)) - 18, 44, 36));
                    yield return (Gesture.PowerRampEnd, new Rect(rect.xMax - 46, PercentToY(t, r.To.ToPercent(ftp)) - 18, 44, 36));
                    break;
            }
        }

        // ------------------------------------------------------------------ input (drag & drop)

        private void RegisterTimelineInput(Binder b)
        {
            var tl = _timeline;
            tl.RegisterCallback<PointerDownEvent>(e =>
            {
                if (_gesture != Gesture.None || _editor == null) return;
                var ed = _editor;
                var t = tl.worldBound;
                Vector2 p = e.position;
                LayoutBlocks(t);
                HoldScroll(true);
                tl.CapturePointer(e.pointerId);
                e.StopPropagation();

                // Grips of the selected block first (they are larger than the edge itself).
                if (ed.SelectedBlock != null)
                {
                    var sel = _blockRects.FirstOrDefault(x => x.Index == ed.Selected);
                    foreach (var h in Handles(t, sel.Rect, ed.SelectedBlock))
                    {
                        if (!h.Rect.Contains(p)) continue;
                        StartEdgeGesture(h.Kind, t, p);
                        b.Run();
                        return;
                    }
                }

                foreach (var (index, rect) in _blockRects)
                {
                    if (!rect.Contains(p)) continue;
                    ed.Selected = index;
                    _gesture = Gesture.PendingMove;
                    _gestureIndex = index;
                    _gestureStart = p;
                    b.Run();
                    return;
                }

                ed.Selected = -1;
                tl.ReleasePointer(e.pointerId);
                b.Run();
            });
            tl.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!tl.HasPointerCapture(e.pointerId) || _gesture == Gesture.None) return;
                HoldScroll(false);
                UpdateGesture(tl.worldBound, e.position);
                b.Run();
                e.StopPropagation();
            });
            tl.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!tl.HasPointerCapture(e.pointerId)) return;
                tl.ReleasePointer(e.pointerId);
                FinishGesture(tl.worldBound, e.position);
                b.Run();
                e.StopPropagation();
            });
            tl.RegisterCallback<PointerCaptureOutEvent>(_ => CancelGesture(b, Gesture.PendingMove, Gesture.Move, Gesture.Duration, Gesture.Power, Gesture.PowerRampEnd));
        }

        private void StartEdgeGesture(Gesture kind, Rect timeline, Vector2 p)
        {
            var ed = _editor;

            // Freeze the scale first: SecondsPerPx returns the frozen value once the gesture is active.
            _gestureSecondsPerPx = SecondsPerPx(timeline);
            _gesture = kind;
            _gestureIndex = ed.Selected;
            _gestureStart = p;
            switch (ed.SelectedBlock)
            {
                case TimedBlock tb when kind == Gesture.Duration: _gestureValue = tb.DurationS; break;
                case SteadyBlock s: _gestureValue = s.Target.ToPercent(ed.FtpW); break;
                case RampBlock r: _gestureValue = (kind == Gesture.PowerRampEnd ? r.To : r.From).ToPercent(ed.FtpW); break;
            }

            ed.BeginGesture();
        }

        private void UpdateGesture(Rect timeline, Vector2 p)
        {
            var ed = _editor;
            var delta = p - _gestureStart;
            switch (_gesture)
            {
                case Gesture.PendingMove:
                    if (Mathf.Abs(delta.x) > 14) _gesture = Gesture.Move;
                    break;
                case Gesture.Move:
                    _dropIndex = DropIndex(p.x);
                    break;
                case Gesture.PendingPalette:
                    if (delta.magnitude > 14) _gesture = Gesture.Palette;
                    break;
                case Gesture.Palette:
                    LayoutBlocks(timeline);
                    _dropIndex = timeline.Contains(p) ? DropIndex(p.x) : -1;
                    break;
                case Gesture.Duration:
                    ed.SetDuration(_gestureIndex, SnapSeconds(_gestureValue + (delta.x * _gestureSecondsPerPx)));
                    break;
                case Gesture.Power:
                case Gesture.PowerRampEnd:
                {
                    float pxPerPercent = (timeline.height - 36) / 170f;
                    double pct = Mathf.Round((float)(_gestureValue - (delta.y / pxPerPercent)));
                    ed.SetPercent(_gestureIndex, pct, _gesture == Gesture.PowerRampEnd);
                    break;
                }
            }
        }

        private void FinishGesture(Rect timeline, Vector2 p)
        {
            var ed = _editor;
            var gesture = _gesture;
            _gesture = Gesture.None;
            _dropIndex = -1;
            if (ed == null) return;
            switch (gesture)
            {
                case Gesture.Move:
                {
                    LayoutBlocks(timeline);
                    int to = DropIndex(p.x);
                    if (to > _gestureIndex) to--; // the block itself leaves its old place
                    ed.Move(_gestureIndex, to);
                    break;
                }

                case Gesture.PendingPalette:
                    AddPaletteItem(_paletteItem, null);
                    break;
                case Gesture.Palette:
                    LayoutBlocks(timeline);
                    if (timeline.Contains(p)) AddPaletteItem(_paletteItem, DropIndex(p.x));
                    break;
                case Gesture.Duration:
                case Gesture.Power:
                case Gesture.PowerRampEnd:
                    ed.EndGesture();
                    break;
            }
        }

        /// <summary>Insertion position (0 … count) for a drop at panel x.</summary>
        private int DropIndex(float x)
        {
            for (int i = 0; i < _blockRects.Count; i++)
            {
                if (x < _blockRects[i].Rect.center.x) return i;
            }

            return _blockRects.Count;
        }

        private void AddPaletteItem(int item, int? index)
        {
            var ed = _editor;
            if (item < Palette.Length) ed.AddSteady(PalettePercent(item), 300, index);
            else if (item == RampItem) ed.AddRamp(50, 75, 600, index);
            else if (item == FreeItem) ed.AddFreeRide(300, index);
            else if (item == IntervalItem && ed.OpenRepeat == null) ed.AddIntervals(4, 180, 113, 180, 55, index);
        }

        private static int SnapSeconds(double seconds)
        {
            int step = seconds < 300 ? 15 : seconds < 1200 ? 30 : 60;
            return Mathf.Max(WorkoutEditor.MinDurationS, Mathf.RoundToInt((float)(seconds / step)) * step);
        }

        // ------------------------------------------------------------------ selected block panel

        /// <summary>Fine adjustment of the selected block (left) and what to do with it (right; under it when narrow).</summary>
        private void BuildBlockPanel(VisualElement panel, Binder b)
        {
            var ed = _editor;
            var block = ed.SelectedBlock;
            if (block == null)
            {
                var row = Kit.Row();
                var icon = Kit.IconImage(Icon.Edit);
                icon.style.unityBackgroundImageTintColor = Theme.Muted;
                row.Add(icon);
                row.Add(Kit.Text(L.Get("select_block"), "fv-body fv-muted fv-grow fv-gap-left"));
                panel.Add(row);
                return;
            }

            int i = ed.Selected;
            string type = block is SteadyBlock ? L.Get("steady") : block is RampBlock ? L.Get("ramp") : block is FreeRideBlock ? L.Get("free") : L.Get("intervals");
            panel.Add(Kit.Overline(type));

            var split = new VisualElement();
            split.AddToClassList("fv-editor-split");
            var fields = new VisualElement();
            fields.AddToClassList("fv-editor-fields");
            split.Add(fields);

            double Percent(bool rampEnd) => ed.SelectedBlock switch
            {
                SteadyBlock s => s.Target.ToPercent(ed.FtpW),
                RampBlock r => (rampEnd ? r.To : r.From).ToPercent(ed.FtpW),
                _ => 0,
            };

            switch (block)
            {
                case SteadyBlock _:
                    fields.Add(DurationRow(b, i));
                    fields.Add(PowerRow(b, L.Get("power"), () => Percent(false), v => ed.SetPercent(i, v)));
                    break;
                case RampBlock _:
                    fields.Add(DurationRow(b, i));
                    fields.Add(PowerRow(b, L.Get("from"), () => Percent(false), v => ed.SetPercent(i, v)));
                    fields.Add(PowerRow(b, L.Get("to"), () => Percent(true), v => ed.SetPercent(i, v, rampEnd: true)));
                    break;
                case FreeRideBlock _:
                    fields.Add(DurationRow(b, i));
                    fields.Add(Kit.Text(L.Get("free_hint"), "fv-body fv-muted fv-gap-top-small"));
                    break;
                case RepeatBlock _:
                {
                    RepeatBlock Rep() => ed.SelectedBlock as RepeatBlock;
                    var count = new VisualElement();
                    count.AddToClassList("fv-step-row");
                    count.Add(Kit.Text(L.Get("repeats"), "fv-body fv-step-label"));
                    count.Add(Kit.Stepper(b, () => Rep()?.Count ?? 1, v => ed.SetRepeatCount(i, v), "×", 1, 1, 1, 50));
                    fields.Add(count);

                    // The last repetition without its last block (e.g. no recovery after the last interval).
                    var skip = Kit.Row("fv-check-row");
                    var box = Kit.Button(b, null, () => ed.SetSkipLast(i, !(Rep()?.SkipLastBlock ?? false)),
                        () => Rep()?.SkipLastBlock == true ? ButtonKind.Primary : ButtonKind.Secondary, Icon.Check, () => (Rep()?.Blocks.Count ?? 0) > 1);
                    b.Add(() => box.EnableInClassList("fv-check--off", Rep()?.SkipLastBlock != true));
                    skip.Add(box);
                    skip.Add(Kit.Text(L.Get("skip_last_block"), "fv-body fv-grow fv-gap-left"));
                    fields.Add(skip);
                    break;
                }
            }

            // Two fixed rows, the same for every kind of block: move and duplicate, then delete at the right (with
            // "edit intervals" before it for a repeat block).
            var actions = new VisualElement();
            actions.AddToClassList("fv-editor-actions");
            var first = Kit.Row();
            first.Add(Kit.Button(b, null, () => ed.Move(i, i - 1), null, Icon.ChevronLeft, () => i > 0));
            first.Add(Kit.Button(b, null, () => ed.Move(i, i + 1), null, Icon.ChevronRight, () => i < ed.Blocks.Count - 1));
            first.Add(Kit.Button(b, () => L.Get("duplicate"), ed.Duplicate, null, Icon.Copy));
            actions.Add(first);
            var second = Kit.Row();
            if (block is RepeatBlock) second.Add(Kit.Button(b, () => L.Get("edit_intervals"), ed.OpenSelectedRepeat, () => ButtonKind.Primary, Icon.Edit));
            second.Add(Kit.Button(b, () => L.Get("delete"), ed.Delete, () => ButtonKind.Danger, Icon.Trash));
            actions.Add(second);
            split.Add(actions);
            panel.Add(split);
        }

        private VisualElement DurationRow(Binder b, int index)
        {
            var ed = _editor;
            int Seconds() => ed.SelectedBlock is TimedBlock tb ? tb.DurationS : 0;
            return StepRow(b, L.Get("duration"), () => Ui.Clock(Seconds()),
                ("−1m", () => ed.SetDuration(index, Seconds() - 60)),
                ("−15s", () => ed.SetDuration(index, Seconds() - 15)),
                ("+15s", () => ed.SetDuration(index, Seconds() + 15)),
                ("+1m", () => ed.SetDuration(index, Seconds() + 60)));
        }

        private VisualElement PowerRow(Binder b, string label, Func<double> percent, Action<double> set)
        {
            var ed = _editor;
            bool watts = UsesWatts(ed.Workout);
            double small = watts ? 500.0 / ed.FtpW : 1; // 5 W or 1 %
            double large = watts ? 2500.0 / ed.FtpW : 5; // 25 W or 5 %
            string s = watts ? "5" : "1", l = watts ? "25" : "5";
            return StepRow(b, label, () => watts ? $"{percent() / 100.0 * ed.FtpW:0} W" : $"{percent():0} %",
                ("−" + l, () => set(percent() - large)),
                ("−" + s, () => set(percent() - small)),
                ("+" + s, () => set(percent() + small)),
                ("+" + l, () => set(percent() + large)));
        }

        /// <summary>A label, then the value between its buttons (half on each side); the buttons repeat when held.</summary>
        private static VisualElement StepRow(Binder b, string label, Func<string> value, params (string Text, Action Action)[] buttons)
        {
            var row = new VisualElement();
            row.AddToClassList("fv-step-row");
            row.Add(Kit.Text(label, "fv-body fv-step-label"));
            var steps = Kit.Row("fv-steps");
            int half = buttons.Length / 2;
            for (int k = 0; k < buttons.Length; k++)
            {
                if (k == half) steps.Add(Kit.Text(b, value, "fv-value fv-steps-value"));
                var button = buttons[k];
                steps.Add(Kit.Button(b, () => button.Text, button.Action, repeat: true));
            }

            row.Add(steps);
            return row;
        }
    }
}
