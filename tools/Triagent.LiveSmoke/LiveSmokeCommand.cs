using Triagent.Application.Llm;

namespace Triagent.LiveSmoke;

public static class LiveSmokeCommand
{
    public static async Task<int> RunAsync(string[] args, IReadOnlyDictionary<string, string?> environment, string repoRoot,
        TextWriter stdout, TextWriter stderr, Func<LiveSmokeConfig, ILlmClient>? clientFactory = null,
        TimeProvider? timeProvider = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(repoRoot);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Contains("--help", StringComparer.Ordinal) || args.Contains("-h", StringComparer.Ordinal))
        {
            stdout.WriteLine(LiveSmokeRunner.Usage);
            return 0;
        }

        var loaded = LiveSmokeConfigLoader.Load(environment, args, repoRoot);
        if (loaded.Config is null)
        {
            foreach (var error in loaded.Errors) stderr.WriteLine("Refusing live smoke: " + error);
            stderr.WriteLine("Refusing live smoke: required opt-in configuration is missing or invalid; no network call was made.");
            return 1;
        }

        return await LiveSmokeRunner.RunAsync(loaded.Config, clientFactory ?? LiveSmokeRunner.CreateClient, stdout, stderr,
            timeProvider, cancellationToken);
    }
}
