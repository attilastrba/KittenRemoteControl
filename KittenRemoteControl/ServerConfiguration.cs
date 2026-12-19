using System.Net;

namespace KittenRemoteControl;

internal static class ServerConfiguration
{
    internal static IPAddress ResolveBindAddress(string? listenAddress, bool allowUnsafeLan)
    {
        if (string.IsNullOrWhiteSpace(listenAddress))
            return allowUnsafeLan ? IPAddress.Any : IPAddress.Loopback;

        if (!IPAddress.TryParse(listenAddress, out var address))
            throw new ArgumentException("KRC_LISTEN_ADDRESS must be an IP address", nameof(listenAddress));

        if (!IPAddress.IsLoopback(address) && !allowUnsafeLan)
            throw new InvalidOperationException("Non-loopback binding requires KRC_ALLOW_UNSAFE_LAN=true");

        return address;
    }

    internal static string[] ParseAllowedOrigins(string? origins)
        => string.IsNullOrWhiteSpace(origins)
            ? Array.Empty<string>()
            : origins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static IPAddress BindAddressFromEnvironment()
    {
        var allowUnsafeLan = Environment.GetEnvironmentVariable("KRC_ALLOW_UNSAFE_LAN") is { } value &&
            (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1");
        return ResolveBindAddress(Environment.GetEnvironmentVariable("KRC_LISTEN_ADDRESS"), allowUnsafeLan);
    }

    internal static string[] AllowedOriginsFromEnvironment()
        => ParseAllowedOrigins(Environment.GetEnvironmentVariable("KRC_ALLOWED_ORIGINS"));
}