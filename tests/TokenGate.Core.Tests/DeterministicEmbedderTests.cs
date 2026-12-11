using FluentAssertions;
using TokenGate.Core.Caching;

namespace TokenGate.Core.Tests;

public sealed class DeterministicEmbedderTests
{
    private readonly DeterministicEmbedder _embedder = new(256);

    [Fact]
    public void Embedding_is_deterministic_and_normalized()
    {
        var first = _embedder.Embed("How do I reset my password?");
        var second = _embedder.Embed("How do I reset my password?");

        first.Should().Equal(second);
        first.Should().HaveCount(256);
        var norm = Math.Sqrt(first.Sum(value => value * (double)value));
        norm.Should().BeApproximately(1d, 1e-5);
    }

    [Fact]
    public void Synonym_paraphrases_score_higher_than_an_entity_change()
    {
        var original = _embedder.Embed("How do I reset my password?");
        var paraphrase = _embedder.Embed("Please change my passcode.");
        var different = _embedder.Embed("How do I reset my PIN?");

        var paraphraseScore = DeterministicEmbedder.Similarity(original, paraphrase);
        var differentScore = DeterministicEmbedder.Similarity(original, different);

        paraphraseScore.Should().BeGreaterThan(0.85);
        differentScore.Should().BeLessThan(paraphraseScore);
    }

    [Fact]
    public void Numeric_tokens_reduce_similarity_and_are_caught_by_the_guard()
    {
        var first = SemanticGuard.ExtractNumericSignature("Reset the password for order 12345.");
        var second = SemanticGuard.ExtractNumericSignature("Reset the password for order 54321.");

        first.Should().NotBeEmpty();
        SemanticGuard.Conflicts(first, second).Should().BeTrue();
        SemanticGuard.Conflicts(first, first).Should().BeFalse();
    }

    [Fact]
    public void Empty_text_produces_a_zero_vector()
    {
        _embedder.Embed("   ").Should().OnlyContain(value => value == 0f);
    }

    [Theory]
    [InlineData("How do I reset my password?", "reset", "password")]
    [InlineData("When is customer support available?", "support", "hours")]
    [InlineData("What does the premium plan cost?", "plan", "price")]
    public void Concept_extraction_applies_the_lexicon(string text, params string[] expected)
    {
        DeterministicEmbedder.ExtractConcepts(text).Should().Contain(expected);
    }
}
