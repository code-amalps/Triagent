using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Triagent.Application.Connectors;

namespace Triagent.Infrastructure.Connectors;

public static class ConnectorCredentialContext
{
    public static string For(Guid tenantId, Guid connectorId) => $"triagent-connector:{tenantId:N}:{connectorId:N}";
}

public sealed class AesGcmConnectorCredentialProtector : IConnectorCredentialProtector, IDisposable
{
    private const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] _key;
    private bool _disposed;

    public AesGcmConnectorCredentialProtector(string base64Key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base64Key);
        _key = Convert.FromBase64String(base64Key);
        if (_key.Length != 32)
        {
            CryptographicOperations.ZeroMemory(_key);
            throw new ArgumentException("Encryption:Key must be a base64 encoded 32-byte key.", nameof(base64Key));
        }
    }

    public byte[] Protect(string plaintext, string context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(plaintext);
        var cleartext = Encoding.UTF8.GetBytes(plaintext);
        var envelope = new byte[1 + NonceSize + TagSize + cleartext.Length];
        var nonce = envelope.AsSpan(1, NonceSize);
        var tag = envelope.AsSpan(1 + NonceSize, TagSize);
        var encrypted = envelope.AsSpan(1 + NonceSize + TagSize);
        envelope[0] = FormatVersion;
        RandomNumberGenerator.Fill(nonce);
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Encrypt(nonce, cleartext, encrypted, tag, Encoding.UTF8.GetBytes(context));
            return envelope;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(envelope);
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(cleartext); }
    }

    public string Unprotect(ReadOnlySpan<byte> ciphertext, string context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ciphertext.Length < 1 + NonceSize + TagSize || ciphertext[0] != FormatVersion)
            throw new CryptographicException("Connector credential envelope is invalid or uses an unsupported version.");
        var nonce = ciphertext.Slice(1, NonceSize);
        var tag = ciphertext.Slice(1 + NonceSize, TagSize);
        var encrypted = ciphertext[(1 + NonceSize + TagSize)..];
        var cleartext = new byte[encrypted.Length];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(nonce, encrypted, tag, cleartext, Encoding.UTF8.GetBytes(context));
            return Encoding.UTF8.GetString(cleartext);
        }
        finally { CryptographicOperations.ZeroMemory(cleartext); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        CryptographicOperations.ZeroMemory(_key);
        _disposed = true;
    }
}

public static class ConnectorCredentialProtectionServiceCollectionExtensions
{
    public static IServiceCollection AddConnectorCredentialProtection(this IServiceCollection services, IConfiguration configuration)
    {
        var key = configuration["Encryption:Key"];
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Encryption:Key must be configured from an environment variable or Key Vault.");
        services.AddSingleton<IConnectorCredentialProtector>(_ => new AesGcmConnectorCredentialProtector(key));
        return services;
    }
}
