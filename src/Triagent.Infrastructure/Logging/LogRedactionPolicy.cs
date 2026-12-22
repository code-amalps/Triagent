namespace Triagent.Infrastructure.Logging;

public static class LogRedactionPolicy
{
    public const string RedactedValue = "[REDACTED]";

    public static bool IsSensitiveProperty(string? propertyName)
    {
        var normalizedName = propertyName?.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();

        return normalizedName is "password" or "token" or "accesstoken" or "refreshtoken"
            or "authorization" or "cookie" or "setcookie" or "apikey" or "secret"
            or "clientsecret" or "credential" or "credentials" or "encryptedcredentials" or "encryptionkey";
    }

    public static object? Redact(string? propertyName, object? value)
    {
        return IsSensitiveProperty(propertyName) ? RedactedValue : value;
    }
}
