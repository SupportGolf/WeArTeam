using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PubgShare.Network;

internal static class LanGuard
{
    public static bool IsLanAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
            return true;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            if (bytes[0] == 10)
                return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                return true;
            if (bytes[0] == 192 && bytes[1] == 168)
                return true;
            if (bytes[0] == 169 && bytes[1] == 254)
                return true;
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)
                return true;

            var bytes = address.GetAddressBytes();
            // Unique local addresses fc00::/7
            return (bytes[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    public static bool IsLanEndPoint(EndPoint? endPoint)
    {
        return endPoint is IPEndPoint ip && IsLanAddress(ip.Address);
    }

    public static IReadOnlyList<IPAddress> GetLanIPv4Addresses()
    {
        var result = new List<IPAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback)
                continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (!IsLanAddress(unicast.Address) || IPAddress.IsLoopback(unicast.Address))
                    continue;
                if (!result.Contains(unicast.Address))
                    result.Add(unicast.Address);
            }
        }

        return result;
    }

    public static IReadOnlyList<IPEndPoint> GetBroadcastEndPoints(int port)
    {
        var endpoints = new List<IPEndPoint>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback)
                continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (!IsLanAddress(unicast.Address) || unicast.IPv4Mask is null)
                    continue;

                var ip = unicast.Address.GetAddressBytes();
                var mask = unicast.IPv4Mask.GetAddressBytes();
                var broadcast = new byte[4];
                for (var i = 0; i < 4; i++)
                    broadcast[i] = (byte)(ip[i] | ~mask[i]);

                var endpoint = new IPEndPoint(new IPAddress(broadcast), port);
                if (!endpoints.Any(e => e.Address.Equals(endpoint.Address)))
                    endpoints.Add(endpoint);
            }
        }

        if (endpoints.Count == 0)
            endpoints.Add(new IPEndPoint(IPAddress.Broadcast, port));

        return endpoints;
    }
}
