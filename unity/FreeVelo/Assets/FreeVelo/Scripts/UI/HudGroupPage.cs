using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Net;
using FreeVelo.Shared.Api;
using FreeVelo.Shared.Live;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// Group rides page on UI Toolkit: first start (name), join with a code, create a ride, open rides and friends,
    /// and the waiting room with the code to share.
    /// </summary>
    public sealed partial class Hud
    {
        private void BuildGroupPage(VisualElement page, Binder b)
        {
            page.Add(Kit.PageHeader(L.Get("group_rides"), L.Get("group_intro")));

            // The public list is fetched every 10 s while the page is open.
            b.Add(() =>
            {
                if (_group == null || !_group.HasServer || !_group.HasIdentity || _group.Lobby != null || Time.unscaledTime <= _nextListRefresh) return;
                _nextListRefresh = Time.unscaledTime + 10f;
                _group.RefreshPublicLobbies();
            });

            page.Add(Kit.Dynamic(b, () => _group == null ? "none" : !_group.HasServer || !_group.HasIdentity ? "setup" : _group.Lobby != null ? "lobby" : "start", (box, bb) =>
            {
                if (_group == null) return;
                if (!_group.HasServer || !_group.HasIdentity) BuildGroupSetup(box, bb);
                else if (_group.Lobby != null) box.Add(Kit.Dynamic(bb, WaitingRoomKey, BuildWaitingRoom));
                else BuildGroupStart(box, bb);
            }));
        }

        /// <summary>First start: what the others call you (the server is preset; an own one is set in Settings).</summary>
        private void BuildGroupSetup(VisualElement page, Binder b)
        {
            var card = Kit.Card(L.Get("your_name"), Icon.Group);
            card.style.maxWidth = 640;
            var input = Kit.Input(_nameInput ?? string.Empty, RiderRules.MaxDisplayNameLength, L.Get("name_example"));
            input.RegisterValueChangedCallback(e =>
            {
                _nameInput = e.newValue;
                b.Run();
            });
            card.Add(Kit.Field(null, input, L.Get("name_hint")));
            card.Add(Kit.Text($"{L.Get("server")}: {ServerHost()}", "fv-hint fv-gap-top"));
            card.Add(Kit.Text(L.Get("server_change_hint"), "fv-hint"));
            card.Add(Kit.Actions(Kit.Button(b, () => L.Get("continue"), () => _group.CreateIdentity(input.value), () => ButtonKind.Primary, Icon.ChevronRight,
                () => RiderRules.MinDisplayNameLength <= input.value.Trim().Length && !_group.Busy)));
            page.Add(card);
        }

        /// <summary>
        /// Not in a ride. Left: join with a code (one line), the open rides and the friends; right: a new ride with
        /// its mode and route as tiles that explain themselves. Stacked when narrow.
        /// </summary>
        private void BuildGroupStart(VisualElement page, Binder b)
        {
            var split = Kit.Grid(300, 16, 2);
            var left = new VisualElement();
            left.AddToClassList("fv-stack");
            var right = new VisualElement();
            right.AddToClassList("fv-stack");
            split.Add(left);
            split.Add(right);
            page.Add(split);

            // Join with code: the field and the button in one row.
            var join = Kit.Card(L.Get("join_with_code"), Icon.Group);
            join.Add(Kit.Text(L.Get("code_hint"), "fv-hint"));
            var row = new VisualElement();
            row.AddToClassList("fv-join");
            var code = Kit.Input(GroupRideService.FormatCode(_codeInput), 6, "AB CD");
            code.AddToClassList("fv-input--code");
            code.RegisterValueChangedCallback(e =>
            {
                string normalized = LobbyRules.NormalizeCode(e.newValue);
                if (normalized.Length > LobbyRules.CodeLength) normalized = normalized.Substring(0, LobbyRules.CodeLength);
                _codeInput = normalized;
                string shown = GroupRideService.FormatCode(normalized);
                if (shown != e.newValue) code.SetValueWithoutNotify(shown);
                b.Run();
            });
            row.Add(code);
            row.Add(Kit.Button(b, () => L.Get("join"), () =>
            {
                _group.JoinByCode(_codeInput);
                _codeInput = string.Empty;
                code.SetValueWithoutNotify(string.Empty);
            }, () => ButtonKind.Primary, Icon.ChevronRight, () => _codeInput.Length == LobbyRules.CodeLength && !_group.Busy));
            join.Add(row);
            left.Add(join);

            // Open rides (friends' private ones first) and the friends.
            left.Add(Section(L.Get("open_rides"), Kit.Button(L.Get("refresh"), () => _nextListRefresh = 0, ButtonKind.Ghost, Icon.Reset)));
            left.Add(Kit.Dynamic(b, () => string.Join(";", _group.PublicLobbies.Select(l => $"{l.id}|{l.riderCount}|{l.name}|{l.friends?.Length}")) + _group.Busy, (box, _) =>
            {
                var lobbies = _group.PublicLobbies;
                if (lobbies.Length == 0)
                {
                    box.Add(Kit.Text(L.Get("no_open_rides"), "fv-body fv-muted"));
                    return;
                }

                foreach (var lobby in lobbies.OrderByDescending(l => l.isPrivate).Take(4)) box.Add(LobbyRow(lobby));
            }));
            left.Add(Section(L.Get("friends")).WithMarginTop(16));
            left.Add(Kit.Dynamic(b, () => string.Join(";", AppSettings.Friends.Select(f => f.code)) + "|" + _confirmRemoveFriend, (box, _) => BuildFriends(box)));

            // New ride
            string me = AppSettings.Rider?.displayName ?? string.Empty;
            _rideNameInput ??= string.Format(L.Get("default_ride_name"), me);
            var create = Kit.Card(L.Get("create_ride"), Icon.Plus);
            var name = Kit.Input(_rideNameInput, LobbyRules.MaxNameLength, L.Get("ride_name"));
            name.RegisterValueChangedCallback(e =>
            {
                _rideNameInput = e.newValue;
                b.Run();
            });
            create.Add(Kit.Field(L.Get("ride_name"), name));

            var modes = Kit.Grid(180, 8, 2);
            modes.Add(Kit.Choice(b, L.Get("keep_together"), L.Get("keep_together_hint"), () => _newMode == 0, () => _newMode = 0));
            modes.Add(Kit.Choice(b, L.Get("free_mode"), L.Get("free_mode_hint"), () => _newMode == 1, () => _newMode = 1));
            create.Add(Kit.Field(L.Get("group_mode_label"), modes));

            var routes = Kit.Grid(150, 8, 2);
            for (int i = 0; i < RouteIds.Length; i++)
            {
                int index = i;
                routes.Add(Kit.Choice(b, RouteName(RouteIds[i]), RouteInfo(RouteIds[i]), () => _newRoute == index, () => _newRoute = index));
            }

            create.Add(Kit.Field(L.Get("group_route_label"), routes));
            create.Add(Kit.Field(L.Get("group_visibility_label"), Kit.Segmented(b, new[] { L.Get("private"), L.Get("public") }, () => _newVisibility, i => _newVisibility = i)));
            create.Add(Kit.Actions(Kit.Button(b, () => L.Get("create"), () => _group.CreateLobby(new CreateLobbyRequest
            {
                name = _rideNameInput.Trim(),
                mode = _newMode == 0 ? LobbyMode.KeepTogether : LobbyMode.Free,
                isPrivate = _newVisibility == 0,
                routeId = RouteIds[_newRoute],
            }), () => ButtonKind.Primary, Icon.Plus, () => _rideNameInput.Trim().Length >= LobbyRules.MinNameLength && !_group.Busy)));
            right.Add(create);
        }

        /// <summary>"27.6 km · flat" for a route tile (empty if the route is not known here).</summary>
        private static string RouteInfo(string id)
        {
            FreeVelo.Core.World.Route route;
            try
            {
                route = FreeVelo.Core.World.BuiltInRoutes.Get(id);
            }
            catch (System.Exception)
            {
                return string.Empty;
            }

            if (route == null) return string.Empty;
            string climb = route.TotalAscentM < 1 ? L.Get("flat") : $"{route.TotalAscentM:0} m ↑";
            return $"{route.LengthM / 1000:0.0} km · {climb}";
        }
        private VisualElement LobbyRow(LobbySummary lobby)
        {
            bool friendsRide = lobby.isPrivate;
            var row = Kit.Card(null);
            row.AddToClassList("fv-card--row");
            if (friendsRide) row.AddToClassList("fv-card--friends");
            var icon = Kit.IconImage(friendsRide ? Icon.Heart : lobby.mode == LobbyMode.KeepTogether ? Icon.Group : Icon.Bike);
            icon.style.unityBackgroundImageTintColor = friendsRide ? Theme.Success : Theme.Accent;
            icon.style.width = 24;
            icon.style.height = 24;
            row.Add(icon);
            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            texts.AddToClassList("fv-texts");
            var title = Kit.Row();
            title.Add(Kit.Text(lobby.name, "fv-body fv-strong fv-one-line"));
            if (friendsRide) title.Add(Kit.Chip(L.Get("friends_ride"), Theme.Success, null, true).WithMarginLeft(8));
            texts.Add(title);
            string riders = string.Format(L.Get("riders_count"), lobby.riderCount, lobby.maxRiders);
            texts.Add(lobby.friends != null && lobby.friends.Length > 0
                ? Kit.Text($"<color=#35C97D>{L.Get("friends")}: {string.Join(", ", lobby.friends)}</color> · {riders}", "fv-hint")
                : Kit.Text($"{lobby.hostName} · {RouteName(lobby.routeId)} · {L.Get(lobby.mode == LobbyMode.KeepTogether ? "keep_together" : "free_mode")} · {riders}", "fv-hint"));
            row.Add(texts);
            bool full = lobby.riderCount >= lobby.maxRiders;
            string id = lobby.id;
            row.Add(Kit.Button(null, () => L.Get("join"), () => _group.JoinPublic(id), null, null, () => !full && !_group.Busy));
            return row;
        }

        /// <summary>The friends stored on this phone (tap × to remove, then confirm).</summary>
        private void BuildFriends(VisualElement box)
        {
            var friends = AppSettings.Friends;
            if (friends.Count == 0)
            {
                box.Add(Kit.Text(L.Get("no_friends"), "fv-hint"));
                return;
            }

            foreach (var friend in friends.Take(6))
            {
                string friendCode = friend.code;
                var row = Kit.Row("fv-friend");
                var dot = new VisualElement { pickingMode = PickingMode.Ignore };
                dot.AddToClassList("fv-dot");
                dot.AddToClassList("fv-dot--on");
                row.Add(dot);
                row.Add(Kit.Text(friend.name, "fv-body fv-one-line fv-grow fv-gap-left"));
                bool confirm = _confirmRemoveFriend == friendCode;
                row.Add(confirm
                    ? Kit.Button(L.Get("remove"), () =>
                    {
                        AppSettings.RemoveFriend(friendCode);
                        _confirmRemoveFriend = null;
                    }, ButtonKind.Danger)
                    : Kit.Button(null, null, () => _confirmRemoveFriend = friendCode, () => ButtonKind.Ghost, Icon.Close));
                box.Add(row);
            }
        }

        private string WaitingRoomKey()
        {
            var lobby = _group.Lobby;
            if (lobby == null) return "none";
            string friends = string.Join(",", AppSettings.Friends.Select(f => f.name));
            return $"{lobby.code}|{lobby.name}|{lobby.hostRiderId}|{string.Join(",", lobby.riders.Select(r => r.id + r.displayName))}|{friends}|{_group.AskedRiders.Count}";
        }

        /// <summary>In a group ride, before or after riding: the code to share, who is there, start or leave.</summary>
        private void BuildWaitingRoom(VisualElement page, Binder b)
        {
            var lobby = _group.Lobby;
            if (lobby == null) return;
            var grid = Kit.Grid(300);

            var info = Kit.Card(null);
            info.Add(Kit.Text(lobby.name, "fv-title fv-one-line"));
            var chips = new VisualElement { pickingMode = PickingMode.Ignore };
            chips.AddToClassList("fv-chips");
            chips.Add(Kit.Chip(L.Get(lobby.mode == LobbyMode.KeepTogether ? "keep_together" : "free_mode"), Theme.Accent, Icon.Group));
            chips.Add(Kit.Chip(L.Get(lobby.isPrivate ? "private" : "public"), Theme.Muted));
            info.Add(chips);
            info.Add(Kit.Field(L.Get("code"), Kit.Text(GroupRideService.FormatCode(lobby.code), "fv-code")));
            info.Add(Kit.Actions(Kit.Button(L.Get("share_code"), () =>
            {
                GUIUtility.systemCopyBuffer = _group.InviteText();
                string error = FileActions.ShareText(_group.InviteText(), L.Get("share_code"));
                Ui.Toast(error ?? "✓ " + L.Get("code_copied"));
            }, ButtonKind.Secondary, Icon.Share)));
            info.Add(Kit.Text(L.Get("group_waiting"), "fv-hint fv-gap-top"));
            grid.Add(info);

            // Riders and actions
            var people = Kit.Card($"{L.Get("riders")} · {lobby.riders.Length}/{lobby.maxRiders}", Icon.Group);
            string myId = AppSettings.Rider?.riderId;
            foreach (var rider in lobby.riders.Take(8))
            {
                var row = Kit.Row("fv-friend");
                var dot = new VisualElement { pickingMode = PickingMode.Ignore };
                dot.AddToClassList("fv-dot");
                dot.style.backgroundColor = rider.id == lobby.hostRiderId ? Theme.Accent : Theme.Success;
                row.Add(dot);
                row.Add(Kit.Text(rider.displayName + (rider.id == myId ? $"  <color=#8A96A3>({L.Get("you")})</color>" : string.Empty), "fv-body fv-one-line fv-grow fv-gap-left"));
                if (rider.id == lobby.hostRiderId) row.Add(Kit.Text(L.Get("host"), "fv-hint fv-gap-left"));
                if (rider.id != myId)
                {
                    // Befriend: "+" (unless already a friend or asked in this session).
                    bool friend = AppSettings.Friends.Any(f => f.name == rider.displayName);
                    bool asked = _group.AskedRiders.Contains(rider.id);
                    string riderId = rider.id, riderName = rider.displayName;
                    if (friend) row.Add(Kit.Chip("✓", Theme.Success).WithMarginLeft(8));
                    else if (asked) row.Add(Kit.Text(L.Get("asked"), "fv-hint fv-gap-left"));
                    else row.Add(Kit.Button(b, null, () => _group.RequestFriend(riderId, riderName), () => ButtonKind.Ghost, Icon.Plus, () => !_group.Busy).WithMarginLeft(8));
                }

                people.Add(row);
            }

            var spacer = new VisualElement { pickingMode = PickingMode.Ignore };
            spacer.AddToClassList("fv-grow");
            people.Add(spacer);
            people.Add(Kit.Actions(
                Kit.Button(b, () => L.Get("leave"), () => _group.Leave(), null, null, () => !_group.Busy),
                Kit.Button(L.Get("start_riding"), () => _ride.StartRide(null), ButtonKind.Primary, Icon.Play)));
            grid.Add(people);
            page.Add(grid);
        }
    }
}
