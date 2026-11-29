using System.Collections.Generic;
using Hakutaku.ServerModels;
using UnityEngine;

namespace Hakutaku.Unity
{
    // Puts this game server in the server browser while the component is enabled: answers pings on the query
    // port, sends Hakutaku a heartbeat every 30 seconds and takes the listing down when it's disabled or the
    // application quits. Call SetPlayers whenever someone joins or leaves, and RedeemJoinTicket with the
    // join ticket each joining player sends.
    //
    // With a server key (HAKUTAKU_SERVER_KEY, or the editor's saved one) the listing is official. Without
    // one it is only listed if Community is ticked; otherwise every heartbeat fails with MissingServerKey, so
    // an official server that lost its key never shows up as a community one by accident.
    //
    // Like the rest of Hakutaku.Unity.Server, this only exists in the editor, a Dedicated Server build and a
    // build with HAKUTAKU_SERVER defined. A game where a player hosts (a listen server) needs HAKUTAKU_SERVER
    // in its client build too. That doesn't put a key in the build: the key still only comes from the
    // environment, and a community listing needs none.
    [AddComponentMenu("Hakutaku/Server Listing")]
    public class HakutakuServerListingBehaviour : MonoBehaviour
    {
        [Tooltip("Shown in the browser. 1-64 characters.")]
        public string serverName = "My server";
        public string map = "";
        public string mode = "";
        [Tooltip("Empty means Application.version. Players can filter the list by it.")]
        public string version = "";
        [Tooltip("Where players connect: the game's own transport port.")]
        public int gamePort = 7777;
        [Tooltip("Where pings are answered (UDP). Forward it as well as the game port.")]
        public int queryPort = 7778;
        [Range(1, 1024)] public int maxPlayers = 16;
        public bool hasPassword;
        [Tooltip("Up to 10 tags of letters, digits, _ . : or -")]
        public List<string> tags = new List<string>();
        [Tooltip("List without a server key, as a community server.")]
        public bool community;
        [Tooltip("Log every heartbeat, not only the problems.")]
        public bool verbose;

        HakutakuServerListing listing;
        int players;

        // The listing's id once a heartbeat got through, otherwise empty.
        public string ListingId => listing == null ? "" : listing.ListingId;

        void OnEnable()
        {
            listing = new HakutakuServerListing(HakutakuServerSettings.CreateApi(), new ServerHeartbeatRequest
            {
                GamePort = gamePort,
                QueryPort = queryPort,
                Name = serverName,
                Map = map,
                Mode = mode,
                Version = string.IsNullOrEmpty(version) ? Application.version : version,
                Players = players,
                MaxPlayers = maxPlayers,
                HasPassword = hasPassword,
                Tags = new List<string>(tags),
                Community = community,
            });
            listing.Error += e => Debug.LogWarning("[Hakutaku] server listing: " + e.GenerateErrorReport());
            listing.Heartbeat += r =>
            {
                if (verbose) Debug.Log("[Hakutaku] listed as " + r.Address + ":" + gamePort + (r.Official ? " (official)" : " (community)"));
            };
            try
            {
                listing.Start();
            }
            catch (System.Net.Sockets.SocketException e)
            {
                Debug.LogError("[Hakutaku] couldn't open query port " + queryPort + ": " + e.Message);
                listing = null;
            }
        }

        // OnDisable runs on quit too. Dispose waits at most two seconds for the listing to come down; if it
        // doesn't make it, the listing expires on its own 90 seconds later
        void OnDisable()
        {
            listing?.Dispose();
            listing = null;
        }

        public void SetPlayers(int count)
        {
            players = count;
            listing?.SetPlayers(count);
        }

        // Who a joining player is, from the join ticket their client got with GetJoinTicket. Hold the
        // connection until this answers (NGO's ConnectionApproval with Pending, or a Mirror authenticator).
        // On InvalidSessionTicket turn the player away; on IsHakutakuUnavailable decide whether to let them
        // in offline; NotListed, ListingOwned and anything else are this server's setup, not the player's
        // fault. Never call it twice with one ticket: a ticket works once.
        public void RedeemJoinTicket(string joinTicket, System.Action<RedeemJoinTicketResult> onPlayer, System.Action<HakutakuServerError> onError)
        {
            if (listing == null)
            {
                onError?.Invoke(new HakutakuServerError
                {
                    Error = HakutakuServerErrorCode.NotListed,
                    ErrorMessage = "the Server Listing component isn't running",
                });
                return;
            }
            listing.RedeemJoinTicket(joinTicket, onPlayer, onError);
        }

        // Sends the inspector's current values (name, map, mode, max players, password, tags) at once.
        // The ports and Community can only change by disabling and enabling the component.
        public void PushInfo()
        {
            listing?.UpdateInfo(i =>
            {
                i.Name = serverName;
                i.Map = map;
                i.Mode = mode;
                i.MaxPlayers = maxPlayers;
                i.HasPassword = hasPassword;
                i.Tags = new List<string>(tags);
            });
        }
    }
}
