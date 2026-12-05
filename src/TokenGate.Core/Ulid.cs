using System.Security.Cryptography;
using System.Text;

namespace TokenGate.Core;

/// <summary>Minimal ULID generator: 48-bit timestamp + 80 bits of randomness, Crockford base32.</summary>
public static class Ulid
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>Creates a new, time-sortable ULID string.</summary>
    public static string NewUlid(DateTimeOffset? now = null)
    {
        var timestamp = (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        Span<byte> random = stackalloc byte[10];
        RandomNumberGenerator.Fill(random);
        return Encode(timestamp, random);
    }

    private static string Encode(long timestamp, ReadOnlySpan<byte> random)
    {
        Span<char> chars = stackalloc char[26];

        for (var i = 0; i < 10; i++)
        {
            chars[i] = Alphabet[(int)((timestamp >> (45 - (i * 5))) & 31)];
        }

        var buffer = 0;
        var bits = 0;
        var index = 10;
        foreach (var b in random)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5 && index < 26)
            {
                bits -= 5;
                chars[index++] = Alphabet[(buffer >> bits) & 31];
            }
        }

        return new string(chars);
    }
}
