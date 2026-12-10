namespace TokenGate.Core.Configuration;

/// <summary>Controls redacted payload capture, sampling and retention.</summary>
public sealed class PayloadLoggingOptions
{
    /// <summary>Global switch. A key must also have logging enabled.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Fraction of eligible requests whose payloads are captured (0..1).</summary>
    public double SampleRate { get; set; } = 1.0;

    /// <summary>Days a redacted payload is retained before the retention job deletes it.</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>Hard cap on stored prompt characters. Longer prompts are trimmed.</summary>
    public int MaxPromptChars { get; set; } = 20_000;

    /// <summary>Hard cap on stored response characters. Longer responses are trimmed.</summary>
    public int MaxResponseChars { get; set; } = 20_000;
}

/// <summary>Background judge sampling and worker tuning.</summary>
public sealed class EvaluationOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Fraction of logged requests automatically judged by the worker (0..1).</summary>
    public double SampleRate { get; set; } = 0.05;

    /// <summary>How often the automatic sampler runs.</summary>
    public int WorkerIntervalSeconds { get; set; } = 60;

    /// <summary>Maximum requests judged per worker pass or manual run.</summary>
    public int BatchSize { get; set; } = 25;

    /// <summary>Deployment name used as the judge. Must exist in routing.</summary>
    public string JudgeDeployment { get; set; } = "mock-large";
}
