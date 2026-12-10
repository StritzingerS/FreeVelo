using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Core.World.Gen;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// Home page on UI Toolkit: the rounds to start from, quick start, the devices and the legendary climbs on the
    /// left; the right side stays free for the 3D rider (a soft fade in between).
    /// </summary>
    public sealed partial class Hud
    {
        private Texture2D _fadeTexture;

        private void BuildHomePage(VisualElement host, Binder b)
        {
            var home = new VisualElement { pickingMode = PickingMode.Ignore };
            home.AddToClassList("fv-home");
            var panel = new VisualElement();
            panel.AddToClassList("fv-home-panel");
            var fade = new VisualElement { pickingMode = PickingMode.Ignore };
            fade.AddToClassList("fv-home-fade");
            _fadeTexture ??= FadeTexture();
            fade.style.backgroundImage = new StyleBackground(_fadeTexture);
            fade.style.unityBackgroundImageTintColor = Theme.Background;
            var rest = new VisualElement { pickingMode = PickingMode.Ignore };
            rest.AddToClassList("fv-home-rest");
            home.Add(panel);
            home.Add(fade);
            home.Add(rest);
            host.Add(home);

            var page = Scrolling(panel);
            page.Add(Kit.Dynamic(b, () => $"{AppSettings.FtpW}|{AppSettings.RiderWeightKg:0}", (box, _) =>
            {
                box.Add(Kit.PageHeader(L.Get("ride"), null));
                var chips = new VisualElement { pickingMode = PickingMode.Ignore };
                chips.AddToClassList("fv-chips");
                chips.style.marginTop = -8;
                chips.style.marginBottom = 12;
                chips.Add(Kit.Chip($"FTP {AppSettings.FtpW} W", Theme.Accent, Icon.Bolt));
                chips.Add(Kit.Chip($"{AppSettings.FtpW / Mathf.Max(1f, AppSettings.RiderWeightKg):0.0} W/kg · {AppSettings.RiderWeightKg:0} kg", Theme.Muted));
                box.Add(chips);
            }));

            page.Add(Kit.Dynamic(b, () => $"{_ride.Map != null}|{_group?.Lobby?.name}", (box, bb) => box.Add(HeroCard(bb))));

            // Quick start: the training plan's next session (or a workout that suits the form), then the workouts
            // ridden last.
            page.Add(Section(L.Get("quick_start")));
            page.Add(Kit.Dynamic(b, () => string.Join(";", QuickStartCards().Select(c => c.Workout.Id + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c.Workout) + c.Overline + c.Note)) + AppSettings.FtpW, (box, _) =>
            {
                var grid = Kit.Grid(190, 12, 2);
                foreach (var card in QuickStartCards()) grid.Add(QuickCardElement(card));
                box.Add(grid);
            }));

            page.Add(DeviceStatusCard(b));

            // Legendary climbs
            page.Add(Kit.Dynamic(b, () => $"{_group?.Lobby != null}|{string.Join(";", ClimbRecords().Select(r => r.Key + r.Value.BestS + r.Value.Count))}", (box, _) => BuildClimbCards(box)));
        }

        /// <summary>A horizontal fade: opaque at the left, transparent at the right (tinted by the background).</summary>
        private static Texture2D FadeTexture()
        {
            var tex = new Texture2D(64, 1, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            for (int i = 0; i < 64; i++)
            {
                float t = i / 63f;
                tex.SetPixel(i, 0, new Color(1, 1, 1, 1f - (t * t * (3f - (2f * t)))));
            }

            tex.Apply();
            return tex;
        }

        /// <summary>Free ride on the world: the two rounds to start from (in a group ride with the group).</summary>
        private VisualElement HeroCard(Binder b)
        {
            var hero = Kit.Card(null);
            hero.AddToClassList("fv-hero");
            hero.Add(Kit.Overline(L.Get("free_ride")));
            hero.Add(Kit.Text(L.Get("world_name"), "fv-title"));
            var map = _ride.Map;
            bool inGroup = _group?.Lobby != null;
            if (map == null)
            {
                hero.Add(Kit.Actions(Kit.Button(L.Get("start"), () => _ride.StartRide(null), ButtonKind.Primary, Icon.Play)));
                return hero;
            }

            double network = 0;
            foreach (var edge in map.Edges) network += edge.Length;
            var chips = new VisualElement { pickingMode = PickingMode.Ignore };
            chips.AddToClassList("fv-chips");
            chips.Add(Kit.Chip(string.Format(L.Get("network_info"), network / 1000, map.Nodes.Count), Theme.Muted, Icon.Signal));
            // In a group ride: starting here (or a workout below) rides with the group, on the group's route.
            if (inGroup) chips.Add(Kit.Chip(_group.Lobby.name, Theme.Accent, Icon.Group, filled: true));
            hero.Add(chips);

            // Two rounds: the flat valley round (steady efforts, workouts, FTP tests) and the Alm round over the plateau.
            var alm = FreeVelo.Core.World.BuiltInRoutes.Get(FreeVelo.Core.World.BuiltInRoutes.AlmId);
            var tiles = Kit.Grid(220, 12);
            tiles.AddToClassList("fv-gap-top");
            tiles.Add(RouteTile(L.Get("main_loop"), map.MainLoop, true, () => _ride.StartRide(null)));
            tiles.Add(RouteTile(L.Get("alm_loop"), alm, !inGroup, () => _ride.StartRoute(FreeVelo.Core.World.BuiltInRoutes.AlmId)));
            hero.Add(tiles);
            return hero;
        }

        private static VisualElement RouteTile(string name, FreeVelo.Core.World.Route route, bool enabled, System.Action start)
        {
            var tile = new VisualElement();
            tile.AddToClassList("fv-route");
            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            texts.AddToClassList("fv-texts");
            texts.Add(Kit.Text(name, "fv-card-title"));
            string climb = route.TotalAscentM < 1 ? L.Get("flat") : $"{route.TotalAscentM:0} m ↑";
            texts.Add(Kit.Text($"{route.LengthM / 1000:0.0} km · {climb}", "fv-hint"));
            tile.Add(texts);
            // Play only (like the quick start cards): with "Start" written out the round's name got cut on phones.
            tile.Add(Kit.Button(null, null, start, () => ButtonKind.Primary, Icon.Play, () => enabled));
            return tile;
        }

        private VisualElement QuickCardElement(QuickCard card)
        {
            var w = card.Workout;
            var el = Kit.Card(null);
            el.style.paddingLeft = 16;
            el.style.paddingRight = 16;
            el.style.paddingTop = 14;
            el.style.paddingBottom = 14;
            if (card.Highlight) el.AddToClassList("fv-quick--highlight");
            var overline = Kit.Overline(card.Overline);
            if (!card.Highlight) overline.style.color = Theme.Muted;
            el.Add(overline);
            el.Add(Kit.Text(w.Name.Get(AppSettings.Language), "fv-body fv-strong fv-one-line fv-gap-top-small"));
            el.Add(Kit.Text(Meta(w) + card.Note, "fv-hint fv-one-line"));
            var spacer = new VisualElement { pickingMode = PickingMode.Ignore };
            spacer.AddToClassList("fv-grow");
            el.Add(spacer);
            var bottom = new VisualElement();
            bottom.AddToClassList("fv-bottom-row");
            bottom.Add(Kit.Canvas((p, r) => DrawWorkoutProfile(p, r, w), "fv-quick-profile"));
            double intensity = card.Intensity;
            bottom.Add(Kit.Button(null, null, () => _ride.StartRide(w, intensity), () => ButtonKind.Primary, Icon.Play));
            el.Add(bottom);
            return el;
        }

        /// <summary>Trainer, power meter and heart rate at a glance, with a way to the devices page.</summary>
        private VisualElement DeviceStatusCard(Binder b)
        {
            var card = Kit.Card(null);
            card.AddToClassList("fv-card--row");
            card.AddToClassList("fv-gap-top");
            var items = new VisualElement { pickingMode = PickingMode.Ignore };
            items.AddToClassList("fv-texts");
            items.style.flexDirection = FlexDirection.Row;
            items.style.flexWrap = Wrap.Wrap;
            var hub = _ble.Hub;
            foreach (var (icon, label, address) in new (Icon, string, System.Func<string>)[]
            {
                (Icon.Trainer, L.Get("trainer"), () => hub.TrainerAddress),
                (Icon.Bolt, L.Get("power_meter"), () => hub.PowerMeterAddress),
                (Icon.Heart, L.Get("heart_rate"), () => hub.HeartRateSource),
            })
            {
                var item = new VisualElement { pickingMode = PickingMode.Ignore };
                item.AddToClassList("fv-status-item");
                item.Add(Kit.IconImage(icon));
                var dot = new VisualElement { pickingMode = PickingMode.Ignore };
                dot.AddToClassList("fv-dot");
                item.Add(dot);
                var text = Kit.Text(label, "fv-body fv-one-line");
                item.Add(text);
                b.Add(() =>
                {
                    string a = address();
                    bool ok = a != null;
                    item.EnableInClassList("fv-status-item--on", ok);
                    dot.EnableInClassList("fv-dot--on", ok);
                    Kit.SetText(text, ok ? _ble.NameOf(a) : label);
                    text.EnableInClassList("fv-muted", !ok);
                });
                items.Add(item);
            }

            card.Add(items);
            card.Add(Kit.Button(L.Get("manage"), () => Navigate(Page.Devices)));
            return card;
        }

        private void BuildClimbCards(VisualElement box)
        {
            bool inGroup = _group?.Lobby != null;
            box.Add(Section(L.Get("climbs"), inGroup ? Kit.Text(L.Get("climb_group_hint"), "fv-hint") : null));
            var records = ClimbRecords();
            var grid = Kit.Grid(260, 12);
            foreach (string id in ClimbIds)
            {
                var data = ClimbData.Load(id);
                var card = Kit.Card(null);
                card.Add(Kit.Text(data.Name, "fv-card-title"));
                card.Add(Kit.Text($"{data.Length / 1000:0.0} km · {data.Gain:0} m ↑ · Ø {data.Gain / data.Length * 100:0.0} %", "fv-hint"));
                var bottom = new VisualElement();
                bottom.AddToClassList("fv-bottom-row");
                var left = new VisualElement { pickingMode = PickingMode.Ignore };
                left.AddToClassList("fv-grow");
                left.Add(Kit.Canvas((p, r) => DrawClimbProfile(p, r, data), "fv-climb-profile"));
                left.Add(records.TryGetValue(data.Id, out var rec)
                    ? Kit.Text($"{L.Get("best_time")} <b>{Ui.Clock(rec.BestS)}</b> · {string.Format(L.Get("ascents"), rec.Count)}", "fv-hint fv-gap-top-small")
                    : Kit.Text(L.Get("no_ascent_yet"), "fv-hint fv-gap-top-small"));
                bottom.Add(left);
                string climbId = data.Id;
                bottom.Add(Kit.Button(null, null, () => _ride.StartClimb(climbId), () => ButtonKind.Primary, Icon.Play, () => !inGroup));
                card.Add(bottom);
                grid.Add(card);
            }

            box.Add(grid);
        }

        /// <summary>Elevation profile of a climb as bars, coloured by gradient (like the signs at the roadside).</summary>
        private static void DrawClimbProfile(Painter2D p, Rect r, ClimbData data)
        {
            const int n = 40;
            double min = data.E.Min(), max = data.E.Max();
            float bw = r.width / n;
            int last = data.E.Length - 1;
            for (int i = 0; i < n; i++)
            {
                int a = (int)((long)last * i / n), c = (int)((long)last * (i + 1) / n);
                double grade = (data.E[c] - data.E[a]) / System.Math.Max(1, data.D[c] - data.D[a]) * 100;
                float h = 4 + ((float)((data.E[c] - min) / System.Math.Max(1, max - min)) * (r.height - 4));
                var color = grade < 5 ? Theme.Success : grade < 8 ? Theme.Warning : grade < 10 ? Theme.Danger : new Color(0.55f, 0.15f, 0.2f);
                Kit.FillRect(p, new Rect(r.x + (i * bw), r.yMax - h, Mathf.Max(1, bw - 1), h), color);
            }
        }
    }
}
