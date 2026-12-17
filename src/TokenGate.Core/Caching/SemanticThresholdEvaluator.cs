namespace TokenGate.Core.Caching;

/// <summary>One labeled pair for offline semantic-threshold tuning.</summary>
public sealed record SemanticPair(
    string Id,
    string Query,
    string Candidate,
    bool SameAnswer,
    string? Category = null);

/// <summary>Similarity score and guard outcome for one labeled pair.</summary>
public sealed record SemanticPairScore(
    string Id,
    bool SameAnswer,
    double Similarity,
    bool NumericConflict,
    string? Category = null);

/// <summary>Confusion-matrix row at one similarity threshold.</summary>
public sealed record SemanticThresholdPoint(
    double Threshold,
    int PredictedReuse,
    int TruePositives,
    int FalsePositives,
    int FalseNegatives,
    int TrueNegatives,
    int SameAnswerPairs,
    int DifferentAnswerPairs)
{
    public double Precision => TruePositives + FalsePositives == 0
        ? 0d
        : (double)TruePositives / (TruePositives + FalsePositives);

    public double Recall => SameAnswerPairs == 0 ? 0d : (double)TruePositives / SameAnswerPairs;

    public double F1 => Precision + Recall == 0d ? 0d : 2d * Precision * Recall / (Precision + Recall);

    /// <summary>Share of reuse decisions that were wrong. This is the headline safety number.</summary>
    public double FalseReuseRate => PredictedReuse == 0 ? 0d : (double)FalsePositives / PredictedReuse;

    /// <summary>Share of genuinely reusable pairs that were rejected.</summary>
    public double FalseRejectRate => SameAnswerPairs == 0 ? 0d : (double)FalseNegatives / SameAnswerPairs;

    public double Accuracy
    {
        get
        {
            var total = SameAnswerPairs + DifferentAnswerPairs;
            return total == 0 ? 0d : (double)(TruePositives + TrueNegatives) / total;
        }
    }
}

/// <summary>The full curve plus the selected operating point.</summary>
public sealed record SemanticThresholdEvaluation(
    IReadOnlyList<SemanticPairScore> Scores,
    IReadOnlyList<SemanticThresholdPoint> Points,
    SemanticThresholdPoint Chosen,
    double MaximumFalseReuseRate);

/// <summary>
/// Offline threshold tuning over a labeled paraphrase set. The async overload accepts any
/// <see cref="IEmbedder"/> so the same labeled set can be scored with the offline deterministic
/// embedder or a configured production embedding provider.
/// </summary>
public static class SemanticThresholdEvaluator
{
    /// <summary>Synchronous convenience overload for the deterministic offline embedder.</summary>
    public static IReadOnlyList<SemanticPairScore> ScorePairs(
        IEnumerable<SemanticPair> pairs,
        DeterministicEmbedder embedder)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(embedder);

        var scores = new List<SemanticPairScore>();
        foreach (var pair in pairs)
        {
            scores.Add(Score(pair, embedder.Embed(pair.Query), embedder.Embed(pair.Candidate)));
        }

        return scores;
    }

    /// <summary>Scores pairs with any embedder implementation, including remote providers.</summary>
    public static async Task<IReadOnlyList<SemanticPairScore>> ScorePairsAsync(
        IEnumerable<SemanticPair> pairs,
        IEmbedder embedder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(embedder);

        var scores = new List<SemanticPairScore>();
        foreach (var pair in pairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var queryVector = await embedder.EmbedAsync(pair.Query, cancellationToken).ConfigureAwait(false);
            var candidateVector = await embedder.EmbedAsync(pair.Candidate, cancellationToken).ConfigureAwait(false);
            scores.Add(Score(pair, queryVector, candidateVector));
        }

        return scores;
    }

    private static SemanticPairScore Score(
        SemanticPair pair,
        IReadOnlyList<float> queryVector,
        IReadOnlyList<float> candidateVector)
    {
        var similarity = Similarity(queryVector, candidateVector);
        var conflict = SemanticGuard.Conflicts(
            SemanticGuard.ExtractNumericSignature(pair.Query),
            SemanticGuard.ExtractNumericSignature(pair.Candidate));

        return new SemanticPairScore(
            pair.Id,
            pair.SameAnswer,
            Math.Clamp(similarity, 0d, 1d),
            conflict,
            pair.Category);
    }

    private static double Similarity(IReadOnlyList<float> left, IReadOnlyList<float> right)
    {
        if (left.Count != right.Count || left.Count == 0)
        {
            return 0d;
        }

        double dot = 0d;
        double leftNorm = 0d;
        double rightNorm = 0d;
        for (var i = 0; i < left.Count; i++)
        {
            dot += left[i] * (double)right[i];
            leftNorm += left[i] * (double)left[i];
            rightNorm += right[i] * (double)right[i];
        }

        return leftNorm <= 0d || rightNorm <= 0d
            ? 0d
            : Math.Clamp(dot / Math.Sqrt(leftNorm * rightNorm), -1d, 1d);
    }

    public static SemanticThresholdEvaluation Evaluate(
        IReadOnlyList<SemanticPairScore> scores,
        double from = 0.5d,
        double to = 0.99d,
        double step = 0.01d,
        double maximumFalseReuseRate = 0.02d)
    {
        ArgumentNullException.ThrowIfNull(scores);
        if (scores.Count == 0)
        {
            throw new ArgumentException("At least one labeled pair is required.", nameof(scores));
        }

        from = Math.Clamp(from, 0d, 1d);
        to = Math.Clamp(to, from, 1d);
        step = Math.Max(0.001d, step);

        var sameTotal = scores.Count(score => score.SameAnswer);
        var differentTotal = scores.Count - sameTotal;
        var points = new List<SemanticThresholdPoint>();

        for (var threshold = from; threshold <= to + (step / 2d); threshold += step)
        {
            var rounded = Math.Round(threshold, 4);
            var tp = 0;
            var fp = 0;
            var fn = 0;
            var tn = 0;

            foreach (var score in scores)
            {
                var predicted = !score.NumericConflict && score.Similarity >= rounded;
                if (predicted && score.SameAnswer)
                {
                    tp++;
                }
                else if (predicted)
                {
                    fp++;
                }
                else if (score.SameAnswer)
                {
                    fn++;
                }
                else
                {
                    tn++;
                }
            }

            points.Add(new SemanticThresholdPoint(
                rounded,
                tp + fp,
                tp,
                fp,
                fn,
                tn,
                sameTotal,
                differentTotal));
        }

        var feasible = points
            .Where(point => point.PredictedReuse > 0 && point.FalseReuseRate <= maximumFalseReuseRate)
            .OrderByDescending(point => point.F1)
            .ThenByDescending(point => point.Threshold)
            .FirstOrDefault();

        var chosen = feasible ?? points
            .OrderBy(point => point.FalseReuseRate)
            .ThenByDescending(point => point.F1)
            .ThenByDescending(point => point.Threshold)
            .First();

        return new SemanticThresholdEvaluation(scores, points, chosen, maximumFalseReuseRate);
    }
}
