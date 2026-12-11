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
/// Offline threshold tuning over a labeled paraphrase set. The evaluator is intentionally
/// embedder-agnostic inside the tool, but this Core helper uses the deterministic mock embedder
/// so the reported numbers are reproducible without provider credentials.
/// </summary>
public static class SemanticThresholdEvaluator
{
    public static IReadOnlyList<SemanticPairScore> ScorePairs(
        IEnumerable<SemanticPair> pairs,
        DeterministicEmbedder embedder)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(embedder);

        var scores = new List<SemanticPairScore>();
        foreach (var pair in pairs)
        {
            var queryVector = embedder.Embed(pair.Query);
            var candidateVector = embedder.Embed(pair.Candidate);
            var similarity = DeterministicEmbedder.Similarity(queryVector, candidateVector);
            var conflict = SemanticGuard.Conflicts(
                SemanticGuard.ExtractNumericSignature(pair.Query),
                SemanticGuard.ExtractNumericSignature(pair.Candidate));

            scores.Add(new SemanticPairScore(
                pair.Id,
                pair.SameAnswer,
                Math.Clamp(similarity, 0d, 1d),
                conflict,
                pair.Category));
        }

        return scores;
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
