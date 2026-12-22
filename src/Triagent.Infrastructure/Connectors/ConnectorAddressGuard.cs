using System.Net;
using System.Net.Sockets;

namespace Triagent.Infrastructure.Connectors;

public interface IConnectorDnsResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);
}

public sealed class SystemConnectorDnsResolver : IConnectorDnsResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => Dns.GetHostAddressesAsync(host, cancellationToken);
}

public sealed class ConnectorAddressGuard(IConnectorDnsResolver resolver)
{
    public async Task ValidateAsync(Uri address, bool allowPrivateNetworks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Connector addresses must use HTTP or HTTPS.");
        if (!string.IsNullOrEmpty(address.UserInfo)) throw new InvalidOperationException("Connector addresses cannot include user information.");
        IPAddress[] addresses;
        try { addresses = await resolver.ResolveAsync(address.DnsSafeHost, cancellationToken); }
        catch (SocketException exception) { throw new InvalidOperationException("Connector host could not be resolved.", exception); }
        if (addresses.Length == 0) throw new InvalidOperationException("Connector host did not resolve to an address.");
        if (!allowPrivateNetworks && addresses.Any(IsNonPublicAddress)) throw new InvalidOperationException("Connector host resolves to a loopback, link-local, or private address.");
    }

    public static bool IsNonPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast;
        if (address.AddressFamily != AddressFamily.InterNetwork) return true;

        var bytes = address.GetAddressBytes();
        return bytes[0] == 0 || bytes[0] == 10 || bytes[0] == 127 ||
               (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) ||
               (bytes[0] == 169 && bytes[1] == 254) ||
               (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168) ||
               (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0) ||
               (bytes[0] == 198 && bytes[1] is 18 or 19) ||
               (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) ||
               (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113) || bytes[0] >= 224;
    }
}
