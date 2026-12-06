namespace TokenGate.Api.Tests.Fixtures;

/// <summary>
/// Runs timing-sensitive tests alone so other test classes cannot perturb the measurement.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OverheadCollection
{
    public const string Name = "Overhead";
}
