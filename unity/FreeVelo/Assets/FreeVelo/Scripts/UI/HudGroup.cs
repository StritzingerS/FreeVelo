using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Net;
using FreeVelo.Shared.Api;
using FreeVelo.Shared.Live;
using FreeVelo.World;
using FreeVelo.Core.World;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>
    /// Group rides in the interface: first start (server + name), create or join with the 4-letter code, the waiting
    /// room with the code to share, and during the ride the rider list, name tags above the others and emojis.
    /// </summary>
    public sealed partial class Hud
    {
        private static readonly (Emoji Emoji, Icon Icon, Color Color)[] Emojis =
        {
            (Emoji.ThumbsUp, Icon.ThumbsUp, Theme.Warning),
            (Emoji.Fire, Icon.Fire, Theme.Accent),
            (Emoji.Heart, Icon.Heart, Theme.HeartRed),
            (Emoji.Bolt, Icon.Bolt, Theme.Warning),
            (Emoji.Sweat, Icon.Drop, Theme.Info),
            (Emoji.Wave, Icon.Hand, Theme.Success),
        };

        private GroupRideService _group;
        private GroupAvatars _groupAvatars;
        private string _nameInput;
        private string _codeInput = string.Empty;
        private string _rideNameInput;
        private int _newMode;
        private int _newVisibility;
        private float _nextListRefresh;
        private float _guiScale = 1f;
        private Vector2 _guiOffset;

        public void InitializeGroup(GroupRideService group, GroupAvatars avatars)
        {
            _group = group;
            _groupAvatars = avatars;
        }

        private static string ServerHost()
        {
            string url = AppSettings.ServerUrl;
            return System.Uri.TryCreate(url, System.UriKind.Absolute, out var uri) ? uri.Host + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port) : url;
        }

        /// <summary>Not in a ride: join with a code, create one, or pick an open ride.</summary>
        private int _newRoute;

        /// <summary>Routes a group ride can take: the valley round, the Alm round or round the mountain from either climb.</summary>
        private static readonly string[] RouteIds = { BuiltInRoutes.DefaultId, BuiltInRoutes.AlmId, BuiltInRoutes.StelvioId, BuiltInRoutes.AlpeId };

        private static string RouteName(string id) => id == BuiltInRoutes.StelvioId ? "Stelvio" : id == BuiltInRoutes.AlpeId ? "Alpe d'Huez" : id == BuiltInRoutes.AlmId ? L.Get("alm_loop") : L.Get("main_loop");

        private string _confirmRemoveFriend;
        private bool _confirmFriendReset;

        /// <summary>Friend requests (on every screen): accept or decline.</summary>
        private void DrawFriendRequests()
        {
            if (_group == null || _group.FriendRequests.Count == 0) return;
            var request = _group.FriendRequests[0];
            float w = Mathf.Min(560, _w - 48);
            var card = new Rect((_w - w) / 2f, 150, w, 132);
            Ui.Card(card, Theme.Surface, 20);
            Ui.Outline(card, Theme.Alpha(Theme.Accent, 0.6f), 2, 20);
            Ui.DrawIcon(new Rect(card.x + 24, card.y + 24, 28, 28), Icon.Group, Theme.Accent);
            GUI.Label(new Rect(card.x + 64, card.y + 18, card.width - 88, 40), string.Format(L.Get("friend_request"), request.fromName), Clip(Theme.With(Theme.H3, size: 19)));
            if (Ui.Button(new Rect(card.x + 24, card.yMax - 64, (card.width - 64) / 2f, 48), L.Get("decline"), ButtonKind.Secondary)) _group.DeclineFriend(request);
            if (Ui.Button(new Rect(card.center.x + 8, card.yMax - 64, (card.width - 64) / 2f, 48), L.Get("accept"), ButtonKind.Primary, Icon.Check)) _group.AcceptFriend(request);
        }

        // ------------------------------------------------------------------ during the ride

        private void DrawGroupOverlay()
        {
            double now = GroupRideService.NowS;
            var riders = _group.State.Riders(now);
            bool hasMe = _group.State.TryGetMine(now, out var me);

            // Name tags (and fresh emojis) above the other riders.
            var cam = Camera.main;
            var recent = _group.State.EmojisSince(now - 3.5);
            if (cam != null && _groupAvatars != null)
            {
                foreach (var (rider, head) in _groupAvatars.Visible)
                {
                    var sp = cam.WorldToScreenPoint(head);
                    if (sp.z <= 0.5f || sp.z > 160f) continue;
                    var gp = new Vector2((sp.x - _guiOffset.x) / _guiScale, (Screen.height - sp.y - _guiOffset.y) / _guiScale);
                    float alpha = Mathf.Clamp01((160f - sp.z) / 40f);
                    var old = GUI.color;
                    GUI.color = new Color(1, 1, 1, alpha);
                    var style = Theme.With(Theme.Caption, Theme.Text, 15, TextAnchor.MiddleLeft);
                    string text = rider.DisplayName;
                    float w = style.CalcSize(new GUIContent(text)).x + 34;
                    var tag = new Rect(gp.x - (w / 2), gp.y - 30, w, 30);
                    Ui.Rect(tag, Theme.Alpha(Theme.Background, 0.8f), 15);
                    Ui.Dot(new Vector2(tag.x + 14, tag.center.y), 5, GroupAvatars.JerseyOf(rider.Slot));
                    GUI.Label(new Rect(tag.x + 24, tag.y, w - 24, tag.height), text, style);
                    foreach (var e in recent.Where(e => e.Slot == rider.Slot).Take(1))
                    {
                        float rise = (float)(now - e.ReceivedS) * 12f;
                        EmojiBubble(new Rect(gp.x - 24, tag.y - 56 - rise, 48, 48), e.Emoji);
                    }

                    GUI.color = old;
                }
            }

            // Status: connecting, or towed at the back (a chip under the list).
            string status = !_group.IsConnected ? L.Get("connecting")
                : hasMe && (me.Flags & RiderFlags.Towed) != 0 && _group.Mode == LobbyMode.KeepTogether ? L.Get("towed")
                : null;

            // Rider list (left): who is where, relative to me. It takes the room that is left in the column: up to 8
            // riders, fewer when a climb timer or junction card is above it – then those around me.
            float statusH = status != null ? 44 : 0;
            int rows = Mathf.Clamp(Mathf.FloorToInt((_leftBottom - _leftY - 44 - statusH) / 38f), 1, Mathf.Min(riders.Count, 8));
            rows = Mathf.Max(1, Mathf.Min(rows, riders.Count));
            var ordered = riders.OrderByDescending(r => r.DistanceM).ToList();
            int mine = Mathf.Max(0, ordered.FindIndex(r => r.IsMe));
            int first = Mathf.Clamp(mine - (rows / 2), 0, Mathf.Max(0, ordered.Count - rows));
            var panel = new Rect(24, _leftY, 300, 44 + (rows * 38));
            _leftY += panel.height + statusH + 12;
            Ui.Card(panel, Theme.Alpha(Theme.Background, 0.85f));
            GUI.Label(new Rect(panel.x + 16, panel.y + 12, panel.width - 32, 20), (_group.Lobby?.name ?? L.Get("group")).ToUpperInvariant(), Clip(Theme.Overline));
            float y = panel.y + 40;
            foreach (var r in ordered.Skip(first).Take(rows))
            {
                var row = new Rect(panel.x + 12, y, panel.width - 24, 34);
                if (r.IsMe) Ui.Rect(row, Theme.Alpha(Theme.Accent, 0.15f), 8);
                Ui.Dot(new Vector2(row.x + 14, row.center.y), 6, GroupAvatars.JerseyOf(r.Slot, r.IsMe));
                bool towed = (r.Flags & RiderFlags.Towed) != 0;
                bool away = (r.Flags & RiderFlags.Connected) == 0;
                var nameColor = away ? Theme.Faint : Theme.Text;
                GUI.Label(new Rect(row.x + 28, row.y, 130, row.height), r.DisplayName, Clip(Theme.With(Theme.Body, nameColor, 15)));
                GUI.Label(new Rect(row.x + 154, row.y, 54, row.height), $"{r.Wkg:0.0}", Theme.With(Theme.Caption, Theme.Muted, 14, TextAnchor.MiddleRight));
                string gap = r.IsMe || !hasMe ? string.Empty : $"{r.DistanceM - me.DistanceM:+0;-0;0} m";
                if (towed) Ui.DrawIcon(new Rect(row.xMax - 24, row.center.y - 9, 18, 18), Icon.Tow, Theme.Info);
                else GUI.Label(new Rect(row.x + 206, row.y, row.width - 210, row.height), gap, Theme.With(Theme.Caption, Theme.Muted, 14, TextAnchor.MiddleRight));
                y += 38;
            }

            if (status != null)
            {
                var style = Theme.With(Theme.Caption, Theme.Background, 15, TextAnchor.MiddleCenter);
                float w = style.CalcSize(new GUIContent(status)).x + 32;
                var chip = new Rect(panel.x, panel.yMax + 10, Mathf.Max(panel.width, w), 34);
                Ui.Rect(chip, _group.IsConnected ? Theme.Info : Theme.Warning, 17);
                GUI.Label(chip, status, style);
            }

            // Emoji buttons (bottom left, above the route / workout strip).
            float bx = 24, by = _h - 136 - 70;
            foreach (var (emoji, icon, color) in Emojis)
            {
                var b = new Rect(bx, by, 56, 56);
                Ui.Rect(b, Theme.Alpha(Theme.Background, 0.85f), 28);
                Ui.DrawIcon(new Rect(b.center.x - 14, b.center.y - 14, 28, 28), icon, color);
                if (GUI.Button(b, GUIContent.none, GUIStyle.none)) _group.SendEmoji(emoji);
                bx += 64;
            }

            // Own emojis rise from the buttons, so the rider sees they were sent.
            if (hasMe)
            {
                foreach (var e in recent.Where(e => e.Slot == _group.State.MySlot))
                {
                    float age = (float)(now - e.ReceivedS);
                    int index = System.Array.FindIndex(Emojis, x => x.Emoji == e.Emoji);
                    EmojiBubble(new Rect(24 + (Mathf.Max(0, index) * 64) + 4, by - 56 - (age * 30f), 48, 48), e.Emoji);
                }
            }
        }

        private static void EmojiBubble(Rect r, Emoji emoji)
        {
            var e = Emojis.FirstOrDefault(x => x.Emoji == emoji);
            Ui.Rect(r, Theme.Alpha(Theme.Surface, 0.95f), r.height / 2);
            Ui.DrawIcon(new Rect(r.center.x - (r.width * 0.3f), r.center.y - (r.height * 0.3f), r.width * 0.6f, r.height * 0.6f), e.Icon, e.Color);
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>"freevelo.example.org" → "https://freevelo.example.org" (without a trailing slash).</summary>
        private static string NormalizeServer(string input)
        {
            string s = (input ?? string.Empty).Trim().TrimEnd('/');
            if (s.Length > 0 && !s.StartsWith("http://", System.StringComparison.OrdinalIgnoreCase) && !s.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase))
            {
                s = "https://" + s;
            }

            return s;
        }
    }
}
