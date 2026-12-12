using TokenGate.Core.Configuration;

namespace TokenGate.Core.Routing;

/// <summary>
/// SSRF guard for provider endpoints. Only hosts on the configured allowlist may be called.
/// An empty allowlist means "no restriction" for backward compatibility, but the shipped
/// configuration and the production template always set one. Local plain-HTTP endpoints are
/// allowed for development; every other endpoint must use HTTPS.
/// </summary>
public static class ProviderHostPolicy
{
    public static bool IsAllowed(string? url, IReadOnlyCollection<string> allowedHosts)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return true;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var local = uri.IsLoopback ||
                    string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        if (uri.Scheme != Uri.UriSchemeHttps &&
            !(uri.Scheme == Uri.UriSchemeHttp && local))
        {
            return false;
        }

        if (allowedHosts.Count == 0)
        {
            return true;
        }

        return allowedHosts.Any(pattern => HostMatches(uri.Host, pattern.Trim()));
    }

    public static IReadOnlyList<string> Validate(RoutingOptions options, IReadOnlyCollection<string> allowedHosts)
    {
        var errors = new List<string>();
        if (allowedHosts.Count == 0)
        {
            return errors;
        }

        foreach (var pair in options.Deployments)
        {
            if (!IsAllowed(pair.Value.BaseUrl, allowedHosts))
            {
                errors.Add(
                    $"Deployment '{pair.Key}' has a BaseUrl host that is not on Providers:AllowedHosts: {pair.Value.BaseUrl}");
            }
        }

        return errors;
    }

    private static bool HostMatches(string host, string pattern)
    {
        if (pattern.Length == 0)
        {
            return false;
        }

        if (pattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var suffix = pattern[1..];
            return host.Length > suffix.Length &&
                   host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(host, pattern, StringComparison.OrdinalIgnoreCase);
    }
}
