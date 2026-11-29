using System;
using System.Collections.Generic;
using Hakutaku;
using Hakutaku.ClientModels;
using UnityEngine;
#if UNITY_EDITOR || UNITY_SERVER || HAKUTAKU_SERVER
using Hakutaku.ServerModels;
using Hakutaku.Unity;
#endif

// The Hakutaku showcase. There's no real game server yet, so this one screen plays both sides:
//   the player, through the client SDK: register a guest, or log back in with the saved device token
//   the game server, through the server SDK: let the player join with a join ticket, read their XP, add 100
//   the server browser: list this editor as a server (official with a key, community without), then
//   fetch the list as the player, ping every server on it over UDP, and join one with a join ticket
//
// The player never gives a game server their session ticket: they get a join ticket from Hakutaku for
// the one server they're joining, and that server trades it for who they are.
//
// Press Play in any scene and it builds itself (see Spawn). Pick the server, and save a server key for
// the game-server half, in Window > Hakutaku > Settings.
public class HakutakuDemo : MonoBehaviour
{
    // the guest's device token is its only credential, so it's kept between runs like a game would
    const string DeviceTokenKey = "hakutaku_demo_device_token";
    const int XpPerClick = 100;
    const int MaxLogLines = 8;
    const int MaxServersShown = 4;
    // the ports the demo lists itself on. the game port is only a number here (nothing listens on it);
    // the query port is really opened, and answers pings
    const int DemoGamePort = 7777;
    const int DemoQueryPort = 7778;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Spawn()
    {
        if (FindAnyObjectByType<HakutakuDemo>() == null)
            new GameObject("Hakutaku Demo").AddComponent<HakutakuDemo>();
    }

    string playerId;
    string displayName;
    string sessionTicket;

    bool busy;
    List<ServerListing> servers = new List<ServerListing>();
    Dictionary<string, PingServerResult> pings = new Dictionary<string, PingServerResult>();
    readonly List<string> log = new List<string>();
    GUIStyle titleStyle, sectionStyle, textStyle, bigStyle, buttonStyle, logStyle;

#if UNITY_EDITOR || UNITY_SERVER || HAKUTAKU_SERVER
    HakutakuServerInstanceAPI server;

    // only a successful read sets the total (docs/reference/api.md). until then XP is unknown and is
    // never written, so a failed read can't wipe out the player's real total
    bool xpKnown;
    long xp;
    float xpChangedAt = -10f;

    HakutakuServerListing listing;
#endif

    void Awake()
    {
        // a plain dark background, so the text reads better than it does over the default sky
        var cam = Camera.main;
        if (cam == null)
        {
            cam = new GameObject("Camera").AddComponent<Camera>();
            cam.tag = "MainCamera";
        }
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.09f, 0.10f, 0.12f);
#if UNITY_EDITOR || UNITY_SERVER || HAKUTAKU_SERVER
        server = HakutakuServerSettings.CreateApi();
#endif
        Log("Talking to " + HakutakuSettings.staticSettings.ServerUrl);
    }

    // ---- The player, through the client SDK ------------------------------------------------

    void RegisterGuest()
    {
        busy = true;
        HakutakuClientAPI.RegisterGuest(
            new RegisterGuestRequest { HardwareId = SystemInfo.deviceUniqueIdentifier, DisplayName = "Demo player" },
            result =>
            {
                PlayerPrefs.SetString(DeviceTokenKey, result.DeviceToken);
                PlayerPrefs.Save();
                LoggedIn("Registered a new guest", result);
            },
            error => ClientFailed("RegisterGuest", error));
    }

    void LogBackIn()
    {
        busy = true;
        HakutakuClientAPI.LoginWithDeviceToken(
            new LoginWithDeviceTokenRequest { DeviceToken = PlayerPrefs.GetString(DeviceTokenKey) },
            result => LoggedIn("Logged back in with the saved device token", result),
            error =>
            {
                // an unknown token never makes a new player, so the game offers "new game" instead
                if (error.Error == HakutakuErrorCode.NotAuthenticated) PlayerPrefs.DeleteKey(DeviceTokenKey);
                ClientFailed("LoginWithDeviceToken", error);
            });
    }

    void LoggedIn(string what, LoginResult result)
    {
        busy = false;
        playerId = result.PlayerId;
        displayName = result.DisplayName;
        sessionTicket = result.SessionTicket;
#if UNITY_EDITOR || UNITY_SERVER || HAKUTAKU_SERVER
        xpKnown = false;
#endif
        Log(what + ": player " + playerId);
    }

    // the list comes from Hakutaku, the pings go straight to each server
    void RefreshServers()
    {
        busy = true;
        HakutakuClientAPI.GetServerList(new GetServerListRequest(),
            async result =>
            {
                servers = result.Servers;
                var pinged = await HakutakuClientAPI.PingServersAsync(new PingServersRequest { Servers = servers });
                pings = pinged.Result.Pings;
                busy = false;
                Log("Server list: " + servers.Count + " server(s), " + pings.Count + " answered a ping");
            },
            error => ClientFailed("GetServerList", error));
    }

    // what a client does as it connects to a server from the list: get a join ticket for that listing and send
    // it to the server. this editor can only play the server too when the row is its own listing
    void JoinListed(ServerListing s)
    {
        busy = true;
        HakutakuClientAPI.GetJoinTicket(new GetJoinTicketRequest { ListingId = s.ListingId },
            ticket =>
            {
#if UNITY_EDITOR || UNITY_SERVER || HAKUTAKU_SERVER
                if (listing != null && listing.ListingId == s.ListingId)
                {
                    // the server redeems it, then the same ticket is tried again, as a replayed join would be
                    RedeemTicket(ticket.JoinTicket, "Join this server", listing,
                        () => RedeemTicket(ticket.JoinTicket, "Same ticket again", listing, null));
                    return;
                }
#endif
                busy = false;
                Log("Got a join ticket for " + s.Name + ": a real client sends it to " + s.Address + ":" + s.GamePort + " as it connects");
            },
            error => ClientFailed("GetJoinTicket", error));
    }

    void ClientFailed(string call, HakutakuError error)
    {
        busy = false;
        var meaning = error.Error == HakutakuErrorCode.ServerNotJoinable ? " (it left the list: refresh it)" : "";
        Log("FAILED " + call + ": " + error.Error + meaning + ", " + error.ErrorMessage);
    }

    // ---- The game server, through the server SDK ---------------------------------------------
    // not in client builds: the server SDK and its key only exist in the editor and server builds

#if UNITY_EDITOR || UNITY_SERVER || HAKUTAKU_SERVER
    // a player joining an official server that isn't in the list (direct connect, matchmaking): the client asks
    // for a ticket any official server may redeem, and the server redeems it as a Mirror authenticator would
    void JoinOfficial()
    {
        busy = true;
        HakutakuClientAPI.GetJoinTicket(new GetJoinTicketRequest { AnyOfficialServer = true },
            ticket => RedeemTicket(ticket.JoinTicket, "Join", null, null),
            error => ClientFailed("GetJoinTicket", error));
    }

    // through the listing for its own tickets, otherwise straight through the server API. then runs only if
    // the player got in
    void RedeemTicket(string ticket, string what, HakutakuServerListing via, Action then)
    {
        busy = true;
        Action<RedeemJoinTicketResult> joined = result =>
        {
            busy = false;
            Log(what + ": the server sees player " + result.PlayerId);
            then?.Invoke();
        };
        Action<HakutakuServerError> failed = error => ServerFailed(what, error);
        if (via != null) via.RedeemJoinTicket(ticket, joined, failed);
        else server.RedeemJoinTicket(new RedeemJoinTicketRequest { JoinTicket = ticket }, joined, failed);
    }

    // then runs only after a successful read, never after a failed one
    void ReadXp(bool justWritten = false, Action then = null)
    {
        busy = true;
        server.GetUserReadOnlyData(new GetUserDataRequest { PlayerId = playerId, Keys = new List<string> { "Xp" } },
            result =>
            {
                busy = false;
                // a key never set is left out, which means 0. a failed read is not 0 (see ServerFailed)
                xp = result.Data.TryGetValue("Xp", out var text) && long.TryParse(text, out var value) ? value : 0;
                xpKnown = true;
                xpChangedAt = Time.time;
                Log(justWritten ? "Read it back from Hakutaku: XP is " + xp : "Read XP: " + xp);
                then?.Invoke();
            },
            error => ServerFailed("Read XP", error));
    }

    // a write sends the new total and never "+100", so repeating it is harmless
    void AddXp()
    {
        // never write a total that wasn't read first: if the read fails, nothing is written
        if (!xpKnown)
        {
            ReadXp(then: AddXp);
            return;
        }
        busy = true;
        var total = xp + XpPerClick;
        server.UpdateUserReadOnlyData(new UpdateUserDataRequest
            {
                PlayerId = playerId,
                Data = new Dictionary<string, string> { ["Xp"] = total.ToString() },
            },
            _ =>
            {
                Log("Wrote XP = " + total);
                ReadXp(justWritten: true);
            },
            error => ServerFailed("Write XP", error));
    }

    // what a game server does on start: a server with a key lists as official, one without as community
    void ToggleListing()
    {
        if (listing != null)
        {
            listing.Dispose();
            listing = null;
            Log("Took this server off the list");
            return;
        }

        var community = HakutakuServerSettings.ResolveKey() == null;
        listing = new HakutakuServerListing(server, new ServerHeartbeatRequest
        {
            GamePort = DemoGamePort,
            QueryPort = DemoQueryPort,
            Name = "Hakutaku demo server",
            Map = "Demo",
            Version = Application.version,
            MaxPlayers = 8,
            Community = community,
        });
        listing.Heartbeat += r => Log("Listed as " + r.Address + ":" + DemoGamePort + (r.Official ? " (official)" : " (community)"));
        listing.Error += e => Log("Listing: " + e.Error + ", " + e.ErrorMessage);
        try
        {
            listing.Start();
            Log("Listing this server" + (community ? " without a key, as a community server" : " with its key") + ", query port " + DemoQueryPort);
        }
        catch (System.Net.Sockets.SocketException e)
        {
            listing = null;
            Log("Couldn't open query port " + DemoQueryPort + ": " + e.Message);
        }
    }

    void OnDestroy()
    {
        listing?.Dispose();
        listing = null;
    }

    void ServerFailed(string call, HakutakuServerError error)
    {
        busy = false;
        if (call == "Read XP") xpKnown = false;
        var meaning =
            error.Error == HakutakuServerErrorCode.InvalidSessionTicket ? " (the game turns this player away)" :
            error.IsHakutakuUnavailable ? " (Hakutaku is down: the game can let them play offline, without saving XP)" :
            error.Error == HakutakuServerErrorCode.MissingServerKey ? " (save a key in Window > Hakutaku > Settings)" :
            error.Error == HakutakuServerErrorCode.ServerKeyRejected ? " (this game server's key was refused)" :
            error.Error == HakutakuServerErrorCode.NotListed || error.Error == HakutakuServerErrorCode.ListingOwned
                ? " (this server's own listing, not the player's fault)" :
            error.Error == HakutakuServerErrorCode.TooManyRequests ? " (a rate limit: hold the player and try a new ticket)" : "";
        Log(call + ": " + error.Error + meaning);
    }
#endif

    // ---- Screen ---------------------------------------------------------------------------------

    // the screen is laid out for a 720-pixel-tall window and scaled up to the real one, so it's the
    // same size on screen at 1080p, 1440p or 4K
    const float DesignHeight = 720f;

    void OnGUI()
    {
        MakeStyles();
        var scale = Mathf.Max(1f, Screen.height / DesignHeight);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        var screenWidth = Screen.width / scale;
        var screenHeight = Screen.height / scale;
        var width = Mathf.Min(660f, screenWidth - 40f);
        GUILayout.BeginArea(new Rect((screenWidth - width) / 2f, 20f, width, screenHeight - 40f));

        GUILayout.Label("Hakutaku demo", titleStyle);
        GUILayout.Label("Server: " + HakutakuSettings.staticSettings.ServerUrl, textStyle);
        GUILayout.Space(14f);

        GUILayout.Label("Player  (client SDK)", sectionStyle);
        GUILayout.Label(playerId == null ? "Not logged in" : (displayName ?? "No name") + "   " + playerId, textStyle);
        GUILayout.BeginHorizontal();
        GUI.enabled = !busy;
        if (GUILayout.Button("Register a new guest", buttonStyle)) RegisterGuest();
        GUI.enabled = !busy && PlayerPrefs.HasKey(DeviceTokenKey);
        if (GUILayout.Button("Log back in", buttonStyle)) LogBackIn();
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        GUILayout.Space(18f);

        GUILayout.Label("Game server  (server SDK)", sectionStyle);
#if UNITY_EDITOR || UNITY_SERVER || HAKUTAKU_SERVER
        // the number goes green for a moment whenever a value comes back from Hakutaku
        var flash = Mathf.Clamp01(1f - (Time.time - xpChangedAt) / 1.5f);
        GUI.color = Color.Lerp(Color.white, new Color(0.45f, 1f, 0.55f), flash);
        GUILayout.Label("XP  " + (xpKnown ? xp.ToString() : "?"), bigStyle);
        GUI.color = Color.white;

        GUILayout.BeginHorizontal();
        GUI.enabled = !busy && sessionTicket != null;
        if (GUILayout.Button("Join", buttonStyle)) JoinOfficial();
        if (GUILayout.Button("Read XP", buttonStyle)) ReadXp();
        if (GUILayout.Button("+" + XpPerClick + " XP", buttonStyle)) AddXp();
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        GUI.enabled = !busy;
        if (GUILayout.Button("Try a fake ticket", buttonStyle)) RedeemTicket("hkj_not-a-real-ticket", "Fake ticket", null, null);
        GUI.enabled = true;
#else
        GUILayout.Label("Not in this build: the server SDK is only in the editor and in game server builds.", textStyle);
#endif
        GUILayout.Space(18f);

        GUILayout.Label("Server browser", sectionStyle);
        GUILayout.BeginHorizontal();
        GUI.enabled = !busy && sessionTicket != null;
        if (GUILayout.Button("Refresh list", buttonStyle)) RefreshServers();
        GUI.enabled = true;
#if UNITY_EDITOR || UNITY_SERVER || HAKUTAKU_SERVER
        if (GUILayout.Button(listing == null ? "List this server" : "Unlist this server", buttonStyle)) ToggleListing();
#endif
        GUILayout.EndHorizontal();
        for (var i = 0; i < servers.Count && i < MaxServersShown; i++)
        {
            var s = servers[i];
            var ping = pings.TryGetValue(s.ListingId, out var p) ? Mathf.RoundToInt((float)p.RoundTripMs) + " ms" : "no ping";
            var count = p != null ? p.Players : s.Players;
            GUILayout.BeginHorizontal();
            GUILayout.Label((s.Official ? "[official] " : "[community] ") + s.Name + "   " + count + "/" + s.MaxPlayers + "   " + ping
                + "   " + s.Address + ":" + s.GamePort, logStyle);
            GUI.enabled = !busy && sessionTicket != null;
            if (GUILayout.Button("Join", GUILayout.Width(60f))) JoinListed(s);
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }
        if (servers.Count > MaxServersShown) GUILayout.Label("... and " + (servers.Count - MaxServersShown) + " more", logStyle);
        GUILayout.Space(18f);

        GUILayout.Label("Log", sectionStyle);
        foreach (var line in log) GUILayout.Label(line, logStyle);
        GUILayout.EndArea();
    }

    void Log(string line)
    {
        Debug.Log("[Hakutaku demo] " + line);
        log.Insert(0, DateTime.Now.ToString("HH:mm:ss") + "  " + line);
        if (log.Count > MaxLogLines) log.RemoveAt(log.Count - 1);
    }

    // GUI.skin only exists inside OnGUI, so the styles are made on the first call
    void MakeStyles()
    {
        if (titleStyle != null) return;
        titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 32, fontStyle = FontStyle.Bold };
        sectionStyle = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold };
        textStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true };
        bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 52, fontStyle = FontStyle.Bold };
        buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 17, fixedHeight = 44f };
        logStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
    }
}
