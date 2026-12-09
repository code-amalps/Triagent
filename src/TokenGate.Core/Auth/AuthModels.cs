using System.Security.Cryptography;
using System.Text;

namespace TokenGate.Core.Auth;

/// <summary>Configuration-based bootstrap keys used before the database seed runs.</summary>
public sealed class AuthOptions
{
    public string? DevAdminKey { get; set; }

    public string? DevTenantKey { get; set; }

    public string DevTenantId { get; set; } = "01JDEV0000000000000000000";

    public string DevTenantName { get; set; } = "Demo";

    public string UserHashSecret { get; set; } = "dev-only-secret-change-me";
}

/// <summary>The authenticated caller context derived from a gateway key.</summary>
public sealed record GatewayPrincipal(
    string KeyId,
    string TenantId,
    string? TeamId,
    string? DefaultApp,
    bool IsAdmin,
    bool AllowLogging,
    string KeyPrefix,
    bool IsViewer = false)
{
    /// <summary>One of <c>admin</c>, <c>viewer</c> or <c>gateway</c>.</summary>
    public string Role => IsAdmin ? "admin" : IsViewer ? "viewer" : "gateway";

    /// <summary>Admin and viewer keys may read the admin API; gateway keys may not.</summary>
    public bool CanReadAdmin => IsAdmin || IsViewer;
}

/// <summary>Looks up an API key by its SHA-256 hash.</summary>
public interface IApiKeyStore
{
    Task<GatewayPrincipal?> FindByHashAsync(string keyHash, CancellationToken cancellationToken);
}

/// <summary>Hashes and prefixes gateway keys. Raw keys are never stored.</summary>
public static class ApiKeyHasher
{
    /// <summary>Returns the lowercase hex SHA-256 hash of a raw key.</summary>
    public static string Hash(string rawKey)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawKey));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Returns the display prefix of a raw key, for example <c>tg_live_ab</c>.</summary>
    public static string Prefix(string rawKey) =>
        rawKey.Length <= 12 ? rawKey : rawKey[..12];

    /// <summary>Creates a new random gateway key with the product prefix.</summary>
    public static string CreateKey(bool admin = false)
    {
        Span<byte> bytes = stackalloc byte[24];
        RandomNumberGenerator.Fill(bytes);
        var secret = Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        return ProductInfo.KeyPrefix + (admin ? "admin_" : "live_") + secret;
    }
}
