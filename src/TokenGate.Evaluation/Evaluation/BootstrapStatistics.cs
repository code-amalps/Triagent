namespace TokenGate.Evaluation.Evaluation;

/// <summary>A mean and percentile-based bootstrap confidence interval.</summary>
public sealed record ConfidenceInterval(
    double Mean,
    double StandardDeviation,
    double Lower,
    double Upper,
    int SampleSize);

/// <summary>Deterministic bootstrap helpers used by the evaluation comparison endpoint.</summary>
public static class BootstrapStatistics
{
    public const int DefaultResamples = 1_000;
    public const double DefaultConfidence = 0.95;
    private const int DefaultSeed = 20_261_209;

    /// <summary>
    /// Bootstraps the mean by resampling with replacement. The seed is fixed so repeated
    /// dashboard loads produce the same interval for the same data.
    /// </summary>
    public static ConfidenceInterval MeanConfidenceInterval(
        IReadOnlyList<double> values,
        int resamples = DefaultResamples,
        double confidence = DefaultConfidence,
        int seed = DefaultSeed)
    {
        if (values.Count == 0)
        {
            return new ConfidenceInterval(0, 0, 0, 0, 0);
        }

        var mean = values.Average();
        var standardDeviation = StandardDeviation(values, mean);
        if (values.Count == 1)
        {
            return new ConfidenceInterval(mean, 0, mean, mean, 1);
        }

        resamples = Math.Max(1, resamples);
        confidence = Math.Clamp(confidence, 0.5, 0.999);
        var random = new Random(seed);
        var means = new double[resamples];

        for (var sample = 0; sample < resamples; sample++)
        {
            var sum = 0d;
            for (var index = 0; index < values.Count; index++)
            {
                sum += values[random.Next(values.Count)];
            }

            means[sample] = sum / values.Count;
        }

        Array.Sort(means);
        var alpha = (1 - confidence) / 2;
        return new ConfidenceInterval(
            mean,
            standardDeviation,
            PercentileSorted(means, alpha),
            PercentileSorted(means, 1 - alpha),
            values.Count);
    }

    public static double StandardDeviation(IReadOnlyList<double> values, double? mean = null)
    {
        if (values.Count < 2)
        {
            return 0;
        }

        var average = mean ?? values.Average();
        var sum = values.Sum(value => (value - average) * (value - average));
        return Math.Sqrt(sum / (values.Count - 1));
    }

    /// <summary>Nearest-rank percentile. Input must already be sorted ascending.</summary>
    public static double PercentileSorted(IReadOnlyList<double> sortedValues, double percentile)
    {
        if (sortedValues.Count == 0)
        {
            return 0;
        }

        if (sortedValues.Count == 1)
        {
            return sortedValues[0];
        }

        percentile = Math.Clamp(percentile, 0, 1);
        var rank = percentile * (sortedValues.Count - 1);
        var lower = (int)Math.Floor(rank);
        var upper = (int)Math.Ceiling(rank);
        if (lower == upper)
        {
            return sortedValues[lower];
        }

        var weight = rank - lower;
        return sortedValues[lower] * (1 - weight) + sortedValues[upper] * weight;
    }

    public static double Percentile(IEnumerable<double> values, double percentile) =>
        PercentileSorted(values.OrderBy(value => value).ToArray(), percentile);
}
