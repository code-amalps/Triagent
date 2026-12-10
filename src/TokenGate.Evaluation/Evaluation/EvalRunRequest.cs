namespace TokenGate.Evaluation.Evaluation;

/// <summary>A manual evaluation batch queued by the admin API.</summary>
public sealed record EvalRunRequest(
    string RunId,
    string TenantId,
    DateTimeOffset From,
    DateTimeOffset To,
    string? ExperimentId,
    int Limit,
    bool Automatic = false,
    double SampleRate = 1.0);
