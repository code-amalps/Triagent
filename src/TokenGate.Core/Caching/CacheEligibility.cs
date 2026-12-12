using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Caching;

/// <summary>Exact-cache eligibility rules shared by the request pipeline and tests.</summary>
public static class CacheEligibility
{
    public const string BypassDirective = "bypass";
    public const string RefreshDirective = "refresh";

    public static bool IsBypass(string? cacheDirective) =>
        string.Equals(cacheDirective?.Trim(), BypassDirective, StringComparison.OrdinalIgnoreCase);

    public static bool IsRefresh(string? cacheDirective) =>
        string.Equals(cacheDirective?.Trim(), RefreshDirective, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A request is eligible when caching is enabled, the client did not ask to bypass,
    /// <c>n</c> is not greater than one, the request contains only text content, and the
    /// effective temperature is at or below the configured maximum. An absent temperature means
    /// the provider default of 1.0. Vision and other non-text content parts are never cached by
    /// default because their extraction semantics are provider-specific.
    /// </summary>
    public static bool IsEligible(CacheOptions options, ChatRequest request, string? cacheDirective)
    {
        if (!options.Enabled || IsBypass(cacheDirective))
        {
            return false;
        }

        if (request.N is > 1)
        {
            return false;
        }

        if (request.Messages.Any(message => message.HasNonTextContent()))
        {
            return false;
        }

        var effectiveTemperature = request.Temperature ?? 1.0d;
        return effectiveTemperature <= options.MaxTemperature;
    }

    /// <summary>
    /// Only complete, non-truncated, non-filtered answers may be stored. This protects
    /// clients from replaying content-filtered or length-truncated output.
    /// </summary>
    public static bool IsStorable(CacheOptions options, string? finishReason)
    {
        if (string.IsNullOrWhiteSpace(finishReason))
        {
            return false;
        }

        return options.CacheableFinishReasons.Any(reason =>
            string.Equals(reason, finishReason, StringComparison.OrdinalIgnoreCase));
    }
}
