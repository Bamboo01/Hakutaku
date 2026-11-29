/*!************************************************************************
\file   ServerBrowserRules.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   28th November 2026
\brief  This file defines ServerBrowserRules, the plain checks behind the
        server browser: what a heartbeat may say about a server (name, map,
        mode, version, ports, player counts, tags), how the caller's IP is
        turned into the address a listing is stored under, and which
        addresses players could never reach (loopback, private, link-local
        and the like). No database, so they are easy to test on their own.

        Used by ServerBrowserService and the browser routes. The numbers
        come from Limits.cs.
**************************************************************************/
using System.Net;
using System.Net.Sockets;
using server.Constants;

namespace server.Services
{
    // what a heartbeat says about the server, checked and trimmed
    public sealed record ListingInfo(
        int GamePort, int QueryPort, string Name, string Map, string Mode, string Version,
        int Players, int MaxPlayers, bool HasPassword, List<string> Tags);

    internal static class ServerBrowserRules
    {
        // checks a heartbeat's fields. on success info is set, with the text trimmed, tags deduplicated and
        // missing optional fields empty; otherwise it's null and the caller answers 400 ListingInvalid
        internal static bool TryReadInfo(
            int? gamePort, int? queryPort, string? name, string? map, string? mode, string? version,
            int? players, int? maxPlayers, bool? hasPassword, List<string>? tags, out ListingInfo? info)
        {
            info = null;
            if (!IsPort(gamePort) || !IsPort(queryPort)) return false;
            if (maxPlayers is not int max || max < 1 || max > Limits.ListingMaxPlayers) return false;
            if (players is not int count || count < 0 || count > max) return false;

            var cleanName = name?.Trim() ?? "";
            if (cleanName.Length == 0 || !IsText(cleanName, Limits.ListingNameMaxLength)) return false;
            var cleanMap = map?.Trim() ?? "";
            var cleanMode = mode?.Trim() ?? "";
            var cleanVersion = version?.Trim() ?? "";
            if (!IsText(cleanMap, Limits.ListingMapMaxLength) || !IsText(cleanMode, Limits.ListingModeMaxLength)
                || !IsText(cleanVersion, Limits.ListingVersionMaxLength))
                return false;

            var cleanTags = new List<string>();
            foreach (var tag in tags ?? [])
            {
                if (!IsTag(tag)) return false;
                if (!cleanTags.Contains(tag)) cleanTags.Add(tag);
            }
            if (cleanTags.Count > Limits.ListingMaxTags) return false;

            info = new ListingInfo(gamePort!.Value, queryPort!.Value, cleanName, cleanMap, cleanMode, cleanVersion,
                count, max, hasPassword ?? false, cleanTags);
            return true;
        }

        internal static bool IsPort(int? port) => port is >= 1 and <= 65535;

        // the address a listing is stored under: an ipv4 address that arrived as ipv4-mapped ipv6
        // (::ffff:1.2.3.4) is stored as plain ipv4, and ::1 as 127.0.0.1, so a local dev server is the same
        // listing whichever way the request came in and its responder answers on either
        internal static IPAddress Normalize(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
            if (address.Equals(IPAddress.IPv6Loopback)) return IPAddress.Loopback;
            return address;
        }

        // false for every address a player on the internet couldn't reach: unspecified, loopback, the private
        // ranges, carrier-grade nat, link-local, multicast, and their ipv6 equivalents (ula, link-local, site-local).
        // on the public domain every request comes through caddy from a public address, so a non-public one
        // means the request came in some other way (the ssh tunnel, a container on the compose network)
        internal static bool IsPublic(IPAddress address)
        {
            address = Normalize(address);
            if (IPAddress.IsLoopback(address)) return false;

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = address.GetAddressBytes();
                return !(b[0] == 0
                    || b[0] == 10
                    || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                    || (b[0] == 169 && b[1] == 254)
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 168)
                    || b[0] >= 224);
            }

            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (address.Equals(IPAddress.IPv6None) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal
                    || address.IsIPv6Multicast || address.IsIPv6UniqueLocal)
                    return false;
                return true;
            }

            return false;
        }

        // shown to every player, so no control characters (which also rules out newlines and nulls)
        static bool IsText(string value, int maxLength) => value.Length <= maxLength && !value.Any(char.IsControl);

        static bool IsTag(string? tag) =>
            tag is { Length: > 0 } && tag.Length <= Limits.ListingTagMaxLength
            && tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '-');
    }
}
