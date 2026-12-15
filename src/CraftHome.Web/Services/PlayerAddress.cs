using System.Net;
using System.Net.Sockets;

namespace CraftHome.Web.Services;

public enum AddressScope { Unknown, Local, Lan, Public }

public static class PlayerAddress
{
    // Classify the display address only. No DNS or connectivity check is made here.
    public static AddressScope Classify(string value)
    {
        if (value.Length == 0 || value.EndsWith(':') || value.Any(char.IsWhiteSpace)
            || value.IndexOfAny(['/', '\\', '@', '?', '#', '%']) >= 0
            || !Uri.TryCreate("minecraft://" + value, UriKind.Absolute, out var uri)
            || uri.Port == 0 || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            return AddressScope.Unknown;

        string host;
        try { host = uri.IdnHost.TrimEnd('.'); }
        catch (UriFormatException) { return AddressScope.Unknown; }
        if (uri.IsLoopback || host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))
            return AddressScope.Local;
        if (!IPAddress.TryParse(host, out var ip))
            return !host.Contains('.') || host.EndsWith(".local", StringComparison.Ordinal) ? AddressScope.Lan : AddressScope.Public;

        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return AddressScope.Local;
        var bytes = ip.GetAddressBytes();
        var internalIp = ip.AddressFamily == AddressFamily.InterNetworkV6
            ? ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal
            : bytes is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [169, 254, ..] or [100, >= 64 and <= 127, ..];
        return internalIp ? AddressScope.Lan : AddressScope.Public;
    }
}
