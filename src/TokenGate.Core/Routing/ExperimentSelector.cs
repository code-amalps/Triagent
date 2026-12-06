using System.Security.Cryptography;
using System.Text;
using TokenGate.Core.Configuration;

namespace TokenGate.Core.Routing;

/// <summary>
/// Deterministic weighted variant selection. The same sticky key always maps to the same
/// variant, and the distribution matches the configured weights.
/// </summary>
public static class ExperimentSelector
{
    /// <summary>Returns the selected variant name, or null when the experiment has no usable variants.</summary>
    public static string? Select(ExperimentConfig experiment, string stickyKey)
    {
        if (experiment.Variants.Count == 0)
        {
            return null;
        }

        var variants = experiment.Variants
            .Where(pair => pair.Value > 0)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToList();

        if (variants.Count == 0)
        {
            return null;
        }

        var total = variants.Sum(pair => pair.Value);
        var bucket = (int)(StableHash(stickyKey) % (uint)total);
        var cumulative = 0;
        foreach (var variant in variants)
        {
            cumulative += variant.Value;
            if (bucket < cumulative)
            {
                return variant.Key;
            }
        }

        return variants[^1].Key;
    }

    /// <summary>Maps a sticky key to a stable unsigned 32-bit hash.</summary>
    public static uint StableHash(string value)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(value ?? string.Empty));
        return (uint)(digest[0] << 24 | digest[1] << 16 | digest[2] << 8 | digest[3]);
    }
}
