using FluentAssertions;
using TokenGate.Core;

namespace TokenGate.Core.Tests;

public sealed class UlidTests
{
    [Fact]
    public void Ulid_is_26_crockford_characters()
    {
        var ulid = Ulid.NewUlid();

        ulid.Should().HaveLength(26);
        ulid.Should().MatchRegex("^[0-9A-HJKMNP-TV-Z]{26}$");
    }

    [Fact]
    public void Ulids_are_unique()
    {
        var values = Enumerable.Range(0, 1_000).Select(_ => Ulid.NewUlid()).ToHashSet();

        values.Should().HaveCount(1_000);
    }

    [Fact]
    public void Ulids_created_later_sort_after_earlier_ones()
    {
        var earlier = Ulid.NewUlid(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var later = Ulid.NewUlid(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));

        string.CompareOrdinal(earlier, later).Should().BeLessThan(0);
    }
}
