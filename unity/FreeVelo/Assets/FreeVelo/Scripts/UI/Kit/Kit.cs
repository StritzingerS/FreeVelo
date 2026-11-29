using System;
using System.Collections.Generic;
using FreeVelo.Core.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// Keeps built UI Toolkit elements in step with the app's state: each control registers how it updates itself
    /// (text, selection, enabled); <see cref="Run"/> applies them all. Controls run it after a tap, the screen a few
    /// times a second (for changes from elsewhere, such as an FTP test or a Strava import).
    /// </summary>
    public sealed class Binder
    {
        private readonly List<Action> _updates = new List<Action>();

        public void Add(Action update)
        {
            _updates.Add(update);
            update();
        }

        public void Run()
        {
            for (int i = 0; i < _updates.Count; i++) _updates[i]();
        }

        public void Clear() => _updates.Clear();
    }

    /// <summary>
    /// FreeVelo components for UI Toolkit (the look is in Resources/UI/FreeVelo.uss). Nothing here has a fixed
    /// height for text: cards and rows grow with their content and wrap, so longer texts or a larger text size
    /// cannot run into neighbours.
    /// </summary>
    public static class Kit
    {
        // ------------------------------------------------------------------ text and icons

        /// <summary>A text; <paramref name="classes"/> from the type scale ("fv-body", "fv-hint fv-one-line", …).</summary>
        public static Label Text(string text, string classes = "fv-body")
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.AddToClassList("fv-text");
            AddClasses(label, classes);
            return label;
        }

        /// <summary>A text that follows <paramref name="text"/>.</summary>
        public static Label Text(Binder binder, Func<string> text, string classes = "fv-body")
        {
            var label = Text(string.Empty, classes);
            binder.Add(() => SetText(label, text()));
            return label;
        }

        public static void SetText(TextElement element, string text)
        {
            text ??= string.Empty;
            if (element.text != text) element.text = text;
        }

        public static VisualElement IconImage(Icon icon)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.AddToClassList("fv-icon");
            e.style.backgroundImage = new StyleBackground(Ui.IconTexture(icon));
            return e;
        }

        // ------------------------------------------------------------------ containers

        public static VisualElement Card(string title, Icon? icon = null)
        {
            var card = new VisualElement();
            card.AddToClassList("fv-card");
            if (title != null)
            {
                var head = Row("fv-card-head");
                if (icon.HasValue) head.Add(IconImage(icon.Value));
                head.Add(Text(title, "fv-card-title"));
                card.Add(head);
            }

            return card;
        }

        public static VisualElement Row(string classes = null)
        {
            var row = new VisualElement();
            row.AddToClassList("fv-row");
            AddClasses(row, classes);
            return row;
        }

        /// <summary>A setting: label above, the control, a hint below (each optional).</summary>
        public static VisualElement Field(string label, VisualElement control, string hint = null)
        {
            var field = new VisualElement();
            field.AddToClassList("fv-field");
            if (label != null) field.Add(Text(label, "fv-label"));
            if (control != null) field.Add(control);
            if (hint != null) field.Add(Text(hint, "fv-hint"));
            return field;
        }

        /// <summary>A row of buttons that wraps onto further lines when the card is narrow.</summary>
        public static VisualElement Actions(params VisualElement[] buttons)
        {
            var row = new VisualElement();
            row.AddToClassList("fv-actions");
            foreach (var b in buttons)
            {
                if (b != null) row.Add(b);
            }

            return row;
        }

        public static VisualElement Divider()
        {
            var d = new VisualElement { pickingMode = PickingMode.Ignore };
            d.AddToClassList("fv-divider");
            return d;
        }

        // ------------------------------------------------------------------ buttons

        public static VisualElement Button(string text, Action onClick, ButtonKind kind = ButtonKind.Secondary, Icon? icon = null) =>
            Button(null, () => text, onClick, () => kind, icon);

        /// <summary>
        /// A button whose text, kind and enabled state can follow the app (through <paramref name="binder"/>);
        /// <paramref name="repeat"/>: held down, it repeats (steppers).
        /// </summary>
        public static VisualElement Button(Binder binder, Func<string> text, Action onClick, Func<ButtonKind> kind = null, Icon? icon = null, Func<bool> enabled = null, bool repeat = false)
        {
            var button = new VisualElement { focusable = true };
            button.AddToClassList("fv-btn");
            if (icon.HasValue) button.Add(IconImage(icon.Value));
            Label label = null;
            if (text != null)
            {
                label = new Label { pickingMode = PickingMode.Ignore };
                label.AddToClassList("fv-btn-text");
                if (icon.HasValue) label.AddToClassList("fv-btn-text--after-icon");
                button.Add(label);
            }

            void Update()
            {
                string t = text?.Invoke();
                if (label != null)
                {
                    SetText(label, t);
                    label.style.display = string.IsNullOrEmpty(t) ? DisplayStyle.None : DisplayStyle.Flex;
                }

                button.EnableInClassList("fv-btn--icon", icon.HasValue && string.IsNullOrEmpty(t));
                var k = kind?.Invoke() ?? ButtonKind.Secondary;
                button.EnableInClassList("fv-btn--primary", k == ButtonKind.Primary);
                button.EnableInClassList("fv-btn--danger", k == ButtonKind.Danger);
                button.EnableInClassList("fv-btn--ghost", k == ButtonKind.Ghost);
                bool on = enabled?.Invoke() ?? true;
                if (button.enabledSelf != on) button.SetEnabled(on);
            }

            void Click()
            {
                if (enabled != null && !enabled()) return;
                onClick?.Invoke();
                binder?.Run();
            }

            button.AddManipulator(repeat ? new Clickable(Click, 400, 70) : new Clickable(Click));
            if (binder != null) binder.Add(Update);
            else Update();
            return button;
        }

        // ------------------------------------------------------------------ controls

        /// <summary>Segmented control (2–4 short options).</summary>
        public static VisualElement Segmented(Binder binder, string[] options, Func<int> selected, Action<int> select)
        {
            var seg = new VisualElement();
            seg.AddToClassList("fv-seg");
            var items = new VisualElement[options.Length];
            for (int i = 0; i < options.Length; i++)
            {
                int index = i;
                var item = new VisualElement();
                item.AddToClassList("fv-seg-item");
                item.Add(Text(options[i], "fv-body fv-one-line"));
                item.AddManipulator(new Clickable(() =>
                {
                    if (selected() != index) select(index);
                    binder.Run();
                }));
                seg.Add(item);
                items[i] = item;
            }

            binder.Add(() =>
            {
                int s = selected();
                for (int i = 0; i < items.Length; i++) items[i].EnableInClassList("fv-seg-item--selected", i == s);
            });
            return seg;
        }

        /// <summary>
        /// A number with ‹ › (held down they repeat) and, if <paramref name="large"/> is bigger than
        /// <paramref name="small"/>, −large / +large.
        /// </summary>
        public static VisualElement Stepper(Binder binder, Func<int> get, Action<int> set, string unit, int small, int large, int min, int max)
        {
            var row = new VisualElement();
            row.AddToClassList("fv-stepper");
            void Step(int delta)
            {
                int v = Mathf.Clamp(get() + delta, min, max);
                if (v != get()) set(v);
            }

            bool hasLarge = large > small;
            VisualElement minus = null, plus = null;
            if (hasLarge) row.Add(minus = Big(Button(binder, () => "−" + large, () => Step(-large))));
            row.Add(Button(binder, null, () => Step(-small), icon: Icon.ChevronLeft, enabled: () => get() > min, repeat: true));
            var value = Text(binder, () => string.IsNullOrEmpty(unit) ? $"{get()}" : $"{get()} <size=70%><color=#B3BECA>{unit}</color></size>", "fv-value fv-stepper-value");
            row.Add(value);
            row.Add(Button(binder, null, () => Step(small), icon: Icon.ChevronRight, enabled: () => get() < max, repeat: true));
            if (hasLarge) row.Add(plus = Big(Button(binder, () => "+" + large, () => Step(large))));

            // Too narrow for the whole stepper (small phone, large text): without the big steps (‹ › repeat when held).
            if (hasLarge)
            {
                float fullWidth = 0;
                bool compact = false;
                row.RegisterCallback<GeometryChangedEvent>(_ =>
                {
                    var parent = row.parent;
                    if (parent == null) return;
                    if (!compact)
                    {
                        // What all its parts need (the row itself may be stretched to the parent's width).
                        fullWidth = 0;
                        foreach (var child in row.Children()) fullWidth += child.layout.width + child.resolvedStyle.marginLeft + child.resolvedStyle.marginRight;
                    }

                    bool want = parent.contentRect.width < fullWidth - 0.5f;
                    if (want == compact) return;
                    compact = want;
                    var display = compact ? DisplayStyle.None : DisplayStyle.Flex;
                    minus.style.display = display;
                    plus.style.display = display;
                });
            }

            return row;
        }

        private static VisualElement Big(VisualElement button)
        {
            button.AddToClassList("fv-btn--big");
            return button;
        }

        /// <summary>
        /// A choice as a tile (title and a line of explanation); the selected one is outlined. Several side by side
        /// in a <see cref="Grid"/> replace a segmented control whose options need explaining.
        /// </summary>
        public static VisualElement Choice(Binder binder, string title, string subtitle, Func<bool> selected, Action select)
        {
            var tile = new VisualElement();
            tile.AddToClassList("fv-option");
            tile.Add(Text(title, "fv-body fv-strong"));
            if (!string.IsNullOrEmpty(subtitle)) tile.Add(Text(subtitle, "fv-hint"));
            tile.AddManipulator(new Clickable(() =>
            {
                select();
                binder.Run();
            }));
            binder.Add(() => tile.EnableInClassList("fv-option--selected", selected()));
            return tile;
        }

        /// <summary>Slider with a large touch target; <paramref name="set"/> gets the raw value (round it there).</summary>
        public static VisualElement Slider(Binder binder, Func<float> get, Action<float> set, float min, float max)
        {
            var slider = new VisualElement();
            slider.AddToClassList("fv-slider");
            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("fv-slider-track");
            var fill = new VisualElement { pickingMode = PickingMode.Ignore };
            fill.AddToClassList("fv-slider-fill");
            var knob = new VisualElement { pickingMode = PickingMode.Ignore };
            knob.AddToClassList("fv-slider-knob");
            track.Add(fill);
            track.Add(knob);
            slider.Add(track);

            void FromPointer(Vector2 local)
            {
                float width = track.layout.width;
                if (width <= 1) return;
                float t = Mathf.Clamp01((local.x - track.layout.x) / width);
                set(Mathf.Lerp(min, max, t));
                binder.Run();
            }

            slider.RegisterCallback<PointerDownEvent>(e =>
            {
                slider.CapturePointer(e.pointerId);
                FromPointer(e.localPosition);
                e.StopPropagation();
            });
            slider.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!slider.HasPointerCapture(e.pointerId)) return;
                FromPointer(e.localPosition);
                e.StopPropagation();
            });
            slider.RegisterCallback<PointerUpEvent>(e =>
            {
                if (slider.HasPointerCapture(e.pointerId)) slider.ReleasePointer(e.pointerId);
            });

            binder.Add(() =>
            {
                float t = Mathf.Clamp01(Mathf.InverseLerp(min, max, get()));
                fill.style.width = Length.Percent(t * 100f);
                knob.style.left = Length.Percent(t * 100f);
            });
            return slider;
        }

        /// <summary>A text field (the phone's keyboard comes with UI Toolkit).</summary>
        public static TextField Input(string value, int maxLength, string placeholder)
        {
            var field = new TextField { value = value ?? string.Empty, maxLength = maxLength, isDelayed = false };
            field.AddToClassList("fv-input");
            field.textEdition.placeholder = placeholder ?? string.Empty;
            field.textEdition.hidePlaceholderOnFocus = true;
            return field;
        }

        // ------------------------------------------------------------------ page parts

        /// <summary>Page title (and subtitle) with actions on the right; the actions wrap under it when narrow.</summary>
        public static VisualElement PageHeader(string title, string subtitle, params VisualElement[] actions)
        {
            var head = new VisualElement();
            head.AddToClassList("fv-page-head");
            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            texts.AddToClassList("fv-page-head-texts");
            texts.Add(Text(title, "fv-title"));
            if (!string.IsNullOrEmpty(subtitle)) texts.Add(Text(subtitle, "fv-hint"));
            head.Add(texts);
            var right = new VisualElement();
            right.AddToClassList("fv-page-head-actions");
            foreach (var a in actions)
            {
                if (a != null) right.Add(a);
            }

            head.Add(right);
            return head;
        }

        /// <summary>Small uppercase section label.</summary>
        public static Label Overline(string text) => Text(text.ToUpperInvariant(), "fv-overline fv-one-line");

        /// <summary>A pill with text (and icon) in a colour; <paramref name="filled"/>: white on the colour.</summary>
        public static VisualElement Chip(string text, Color color, Icon? icon = null, bool filled = false)
        {
            var chip = new VisualElement { pickingMode = PickingMode.Ignore };
            chip.AddToClassList("fv-chip");
            chip.style.backgroundColor = filled ? color : new Color(color.r, color.g, color.b, 0.16f);
            var fg = filled ? Color.white : color;
            if (icon.HasValue)
            {
                var i = IconImage(icon.Value);
                i.style.unityBackgroundImageTintColor = fg;
                chip.Add(i);
            }

            var label = Text(text, "fv-chip-text");
            label.style.color = fg;
            chip.Add(label);
            return chip;
        }

        /// <summary>An icon in a round tinted badge (device roles, empty states).</summary>
        public static VisualElement IconBadge(Icon icon, Color color, bool on)
        {
            var badge = new VisualElement { pickingMode = PickingMode.Ignore };
            badge.AddToClassList("fv-badge");
            badge.style.backgroundColor = on ? new Color(color.r, color.g, color.b, 0.16f) : Theme.Surface2;
            var i = IconImage(icon);
            i.style.unityBackgroundImageTintColor = on ? color : Theme.Faint;
            badge.Add(i);
            return badge;
        }

        /// <summary>A card with an icon and a text, for an empty list.</summary>
        public static VisualElement Empty(Icon icon, string text)
        {
            var card = Card(null);
            var row = Row();
            row.Add(IconBadge(icon, Theme.Muted, false));
            row.Add(Text(text, "fv-body fv-grow fv-gap-left"));
            card.Add(row);
            return card;
        }

        /// <summary>
        /// Cards in columns of at least <paramref name="minWidth"/> dp (as many as fit, all the same width, also in
        /// the last row).
        /// </summary>
        public static VisualElement Grid(float minWidth, float gap = 16, int maxColumns = int.MaxValue)
        {
            var grid = new VisualElement();
            grid.AddToClassList("fv-grid");
            int columns = 0;
            void Apply()
            {
                float width = grid.contentRect.width;
                if (width <= 1) return;
                int c = Mathf.Clamp(Mathf.FloorToInt((width + gap) / (minWidth + gap)), 1, maxColumns);
                // A little less than the exact share: with rounding, c columns of the exact width plus the gaps came
                // out a fraction wider than the row and the last one wrapped (one column of half width).
                float w = Mathf.Floor((width - (gap * (c - 1))) / c) - 1f;
                columns = c;
                for (int i = 0; i < grid.childCount; i++)
                {
                    var child = grid[i];
                    child.style.width = w;
                    child.style.marginRight = (i % c) == c - 1 ? 0 : gap;
                    child.style.marginBottom = gap;
                }
            }

            grid.RegisterCallback<GeometryChangedEvent>(_ => Apply());
            grid.schedule.Execute(Apply).Every(250); // children added later
            return grid;
        }

        /// <summary>
        /// A part that is built again whenever <paramref name="key"/> changes (a list of devices, a tab), with its own
        /// binder; in between its values just update.
        /// </summary>
        public static VisualElement Dynamic(Binder binder, Func<string> key, Action<VisualElement, Binder> build, string classes = null)
        {
            var box = new VisualElement();
            AddClasses(box, classes);
            var inner = new Binder();
            string built = null;
            binder.Add(() =>
            {
                string k = key();
                if (k != built)
                {
                    built = k;
                    box.Clear();
                    inner.Clear();
                    build(box, inner);
                }
                else
                {
                    inner.Run();
                }
            });
            return box;
        }

        /// <summary>A drawing area (profiles, charts): <paramref name="draw"/> paints into the content rectangle.</summary>
        public static VisualElement Canvas(Action<Painter2D, Rect> draw, string classes = null)
        {
            var canvas = new VisualElement { pickingMode = PickingMode.Ignore };
            canvas.AddToClassList("fv-canvas");
            AddClasses(canvas, classes);
            canvas.generateVisualContent += ctx =>
            {
                var r = canvas.contentRect;
                if (r.width > 1 && r.height > 1) draw(ctx.painter2D, r);
            };
            return canvas;
        }

        /// <summary>A thin progress bar (0 … 1) in a colour.</summary>
        public static VisualElement Progress(Binder binder, Func<float> value, Color color)
        {
            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("fv-progress");
            var fill = new VisualElement { pickingMode = PickingMode.Ignore };
            fill.AddToClassList("fv-progress-fill");
            fill.style.backgroundColor = color;
            track.Add(fill);
            binder.Add(() => fill.style.width = Length.Percent(Mathf.Clamp01(value()) * 100f));
            return track;
        }

        /// <summary>Labels in equal columns (under or over a bar chart with as many bars).</summary>
        public static VisualElement Columns(Binder binder, int count, Func<int, string> text, string classes = "fv-axis")
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("fv-columns");
            for (int i = 0; i < count; i++)
            {
                int index = i;
                row.Add(binder != null ? Text(binder, () => text(index), classes) : Text(text(index), classes));
            }

            return row;
        }

        /// <summary>A filled rectangle for <see cref="Canvas"/> drawings.</summary>
        public static void FillRect(Painter2D p, Rect r, Color color)
        {
            if (r.width <= 0 || r.height <= 0) return;
            p.fillColor = color;
            p.BeginPath();
            p.MoveTo(new Vector2(r.xMin, r.yMin));
            p.LineTo(new Vector2(r.xMax, r.yMin));
            p.LineTo(new Vector2(r.xMax, r.yMax));
            p.LineTo(new Vector2(r.xMin, r.yMax));
            p.ClosePath();
            p.Fill();
        }

        /// <summary>A line through points for <see cref="Canvas"/> drawings.</summary>
        public static void Polyline(Painter2D p, IList<Vector2> points, Color color, float width)
        {
            if (points.Count < 2) return;
            p.strokeColor = color;
            p.lineWidth = width;
            p.lineJoin = LineJoin.Round;
            p.lineCap = LineCap.Round;
            p.BeginPath();
            p.MoveTo(points[0]);
            for (int i = 1; i < points.Count; i++) p.LineTo(points[i]);
            p.Stroke();
        }

        // ------------------------------------------------------------------ helpers

        private static void AddClasses(VisualElement e, string classes)
        {
            if (string.IsNullOrEmpty(classes)) return;
            foreach (string c in classes.Split(' '))
            {
                if (c.Length > 0) e.AddToClassList(c);
            }
        }
    }
}
