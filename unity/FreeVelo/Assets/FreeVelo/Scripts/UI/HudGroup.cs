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
