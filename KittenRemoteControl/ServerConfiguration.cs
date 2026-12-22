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

    internal static readonly string[] DefaultAllowedOrigins =
    {
        "http://localhost:8000",
        "http://127.0.0.1:8000",
        "http://0.0.0.0:8000"
    };

    internal static string[] ParseAllowedOrigins(string? origins)
        => string.IsNullOrWhiteSpace(origins)
            ? Array.Empty<string>()
            : origins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static string[] NormalizeAllowedOrigins(IEnumerable<string>? origins)
    {
        if (origins == null)
            return Array.Empty<string>();

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var origin in origins)
        {
            var value = NormalizeOrigin(origin);
            if (seen.Add(value))
                normalized.Add(value);
        }

        return normalized.ToArray();
    }

    private static string NormalizeOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException($"Invalid allowed origin: {origin}", nameof(origin));

        return uri.GetLeftPart(UriPartial.Authority);
    }

    internal static IPAddress BindAddressFromEnvironment()
    {
        var allowUnsafeLan = Environment.GetEnvironmentVariable("KRC_ALLOW_UNSAFE_LAN") is { } value &&
            (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1");
        return ResolveBindAddress(Environment.GetEnvironmentVariable("KRC_LISTEN_ADDRESS"), allowUnsafeLan);
    }

    internal static string[] AllowedOriginsFromEnvironment()
    {
        var value = Environment.GetEnvironmentVariable("KRC_ALLOWED_ORIGINS");
        return string.IsNullOrWhiteSpace(value)
            ? DefaultAllowedOrigins.ToArray()
            : ParseAllowedOrigins(value);
    }
}