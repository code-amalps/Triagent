using FluentAssertions;
using TokenGate.Core.Caching;

namespace TokenGate.Core.Tests;

public sealed class SemanticThresholdEvaluatorTests
{
    [Fact]
    public void Evaluator_reports_a_curve_and_selects_a_low_false_reuse_point()
    {
        var pairs = new[]
        {
            new SemanticPair("same-1", "How do I reset my password?", "Please change my passcode.", true),
            new SemanticPair("same-2", "When is support available?", "What are customer support hours?", true),
            new SemanticPair("different-1", "How do I reset my password?", "How do I reset my PIN?", false),
            new SemanticPair("different-2", "Cancel order 100", "Cancel order 200", false),
            new SemanticPair("different-3", "What is the refund price?", "What is the shipping price?", false)
        };

        var scores = SemanticThresholdEvaluator.ScorePairs(pairs, new DeterministicEmbedder(256));
        var evaluation = SemanticThresholdEvaluator.Evaluate(scores);

        evaluation.Points.Should().NotBeEmpty();
        evaluation.Chosen.FalseReuseRate.Should().Be(0d);
        evaluation.Chosen.Recall.Should().Be(1d);
        evaluation.Chosen.Threshold.Should().BeGreaterThanOrEqualTo(0.5d);
        scores.Single(score => score.Id == "different-2").NumericConflict.Should().BeTrue();
    }

    [Fact]
    public void Threshold_point_metrics_match_a_hand_computed_confusion_matrix()
    {
        var point = new SemanticThresholdPoint(
            Threshold: 0.9,
            PredictedReuse: 8,
            TruePositives: 7,
            FalsePositives: 1,
            FalseNegatives: 3,
            TrueNegatives: 9,
            SameAnswerPairs: 10,
            DifferentAnswerPairs: 10);

        point.Precision.Should().BeApproximately(0.875d, 1e-9);
        point.Recall.Should().BeApproximately(0.7d, 1e-9);
        point.FalseReuseRate.Should().BeApproximately(0.125d, 1e-9);
        point.FalseRejectRate.Should().BeApproximately(0.3d, 1e-9);
        point.Accuracy.Should().BeApproximately(0.8d, 1e-9);
        point.F1.Should().BeApproximately(0.7777777778d, 1e-8);
    }

    [Fact]
    public void Empty_input_is_rejected()
    {
        var act = () => SemanticThresholdEvaluator.Evaluate([]);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Async_scoring_accepts_any_embedder_and_matches_the_deterministic_overload()
    {
        var pairs = new[]
        {
            new SemanticPair("same-1", "How do I reset my password?", "Please change my passcode.", true),
            new SemanticPair("different-1", "Cancel order 100", "Cancel order 200", false)
        };
        var embedder = new DeterministicEmbedder(128);

        var typed = SemanticThresholdEvaluator.ScorePairs(pairs, embedder);
        var async = await SemanticThresholdEvaluator.ScorePairsAsync(pairs, new CountingEmbedder(embedder));

        async.Select(score => (score.Id, score.Similarity, score.NumericConflict))
            .Should().Equal(typed.Select(score => (score.Id, score.Similarity, score.NumericConflict)));
    }

    private sealed class CountingEmbedder : IEmbedder
    {
        private readonly IEmbedder _inner;

        public CountingEmbedder(IEmbedder inner)
        {
            _inner = inner;
        }

        public int Calls { get; private set; }

        public string Name => _inner.Name;

        public int Dimensions => _inner.Dimensions;

        public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
        {
            Calls++;
            return _inner.EmbedAsync(text, cancellationToken);
        }
    }
}
