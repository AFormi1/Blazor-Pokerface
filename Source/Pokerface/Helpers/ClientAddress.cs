using System.Net;
using System.Net.Sockets;

namespace Pokerface.Helpers
{
    public static class ClientAddress
    {
        private const int Ipv6NetworkBytes = 8;

        // One IPv6 connection owns a whole /64 network, so single addresses would be no limit at all
        public static string GetKey(IPAddress? address)
        {
            if (address == null)
                return string.Empty;

            if (address.IsIPv4MappedToIPv6)
                address = address.MapToIPv4();

            return address.AddressFamily == AddressFamily.InterNetworkV6
                ? Convert.ToHexString(address.GetAddressBytes(), 0, Ipv6NetworkBytes)
                : address.ToString();
        }
    }
}
