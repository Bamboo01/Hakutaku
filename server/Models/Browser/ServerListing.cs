/*!************************************************************************
\file   ServerListing.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines the ServerListing model: one game server in the
        server browser. The address is the IP Hakutaku saw the heartbeat
        come from, never one the server sent, and (address, game port) is
        what identifies a listing. A keyed listing belongs to its server
        key; a keyless (community) one to whoever holds its listing token,
        of which only the SHA-256 is stored.

        Table mapped in Db.cs. Written by ServerBrowserService from the
        heartbeat routes, read by the list route.
**************************************************************************/
namespace server.Models
{
    public class ServerListing
    {
        public long Id { get; set; }

        // the ip the heartbeat came from, as text (ipv4, or ipv6 when it really was ipv6)
        public string Address { get; set; } = "";
        // where players connect. claimed by the server, but it can only point at its own address
        public int GamePort { get; set; }
        // where the server answers HKQ pings (udp). hakutaku checks it before the listing is shown
        public int QueryPort { get; set; }

        // set for an official listing: the key that sent the heartbeat. null for a community one
        public long? ServerKeyId { get; set; }
        // a community listing's owner: sha-256 of the listing token handed out on its first heartbeat.
        // null for an official listing
        public byte[]? OwnerTokenSha256 { get; set; }

        // what the server last said about itself. every heartbeat sends all of it and replaces it
        public string Name { get; set; } = "";
        public string Map { get; set; } = "";
        public string Mode { get; set; } = "";
        public string Version { get; set; } = "";
        public int Players { get; set; }
        public int MaxPlayers { get; set; }
        public bool HasPassword { get; set; }
        public List<string> Tags { get; set; } = [];

        public DateTime CreatedAt { get; set; }
        // hidden from the list once this is 90 seconds old, deleted once it's 10 minutes old
        public DateTime LastHeartbeatAt { get; set; }
        // the last time the query port answered hakutaku's ping. hidden once this is 25 minutes old
        public DateTime LastVerifiedAt { get; set; }
    }
}
