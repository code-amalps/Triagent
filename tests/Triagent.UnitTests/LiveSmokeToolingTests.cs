using System.Text;
using System.Text.Json;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.LiveSmoke;
using Xunit;

namespace Triagent.UnitTests;

public sealed class LiveSmokeToolingTests
{
    private const string SecretKey = "sk-test-secret-do-not-log";

    private static Dictionary<string, string?> ValidEnv(string ledgerPath) => new(StringComparer.Ordinal)
    {
        [LiveSmokeEnvironment.Provider] = "OpenAiCompatible",
        [LiveSmokeEnvironment.BaseUrl] = "https://llm.example.test/v1",
        [LiveSmokeEnvironment.Model] = "test-model",
        [LiveSmokeEnvironment.ApiKey] = SecretKey,
        [LiveSmokeEnvironment.SpendCapUsd] = "1.00",
        [LiveSmokeEnvironment.InputUsdPerMillion] = "1.00",
        [LiveSmokeEnvironment.OutputUsdPerMillion] = "2.00",
        [LiveSmokeEnvironment.LedgerPath] = ledgerPath
    };

    [Fact]
    public async Task Missing_or_invalid_opt_in_configuration_refuses_without_network_call_or_ledger()
    {
        using var temp = new TempDirectory();
        var cases = new List<(string Name, Action<Dictionary<string, string?>> Mutate)>
        {
            ("missing provider", env => env.Remove(LiveSmokeEnvironment.Provider)),
            ("mock provider", env => env[LiveSmokeEnvironment.Provider] = "HeuristicMock"),
            ("scripted mock provider", env => env[LiveSmokeEnvironment.Provider] = "ScriptedMock"),
            ("missing base url", env => env.Remove(LiveSmokeEnvironment.BaseUrl)),
            ("invalid base url", env => env[LiveSmokeEnvironment.BaseUrl] = "ftp://llm.example.test"),
            ("missing model", env => env.Remove(LiveSmokeEnvironment.Model)),
            ("missing api key", env => env.Remove(LiveSmokeEnvironment.ApiKey)),
            ("blank api key", env => env[LiveSmokeEnvironment.ApiKey] = "   "),
            ("missing spend cap", env => env.Remove(LiveSmokeEnvironment.SpendCapUsd)),
            ("zero spend cap", env => env[LiveSmokeEnvironment.SpendCapUsd] = "0"),
            ("negative spend cap", env => env[LiveSmokeEnvironment.SpendCapUsd] = "-0.01"),
            ("non-numeric spend cap", env => env[LiveSmokeEnvironment.SpendCapUsd] = "lots"),
            ("missing input price", env => env.Remove(LiveSmokeEnvironment.InputUsdPerMillion)),
            ("missing output price", env => env.Remove(LiveSmokeEnvironment.OutputUsdPerMillion)),
            ("negative input price", env => env[LiveSmokeEnvironment.InputUsdPerMillion] = "-1"),
            ("negative output price", env => env[LiveSmokeEnvironment.OutputUsdPerMillion] = "-1"),
            ("both prices zero", env => { env[LiveSmokeEnvironment.InputUsdPerMillion] = "0"; env[LiveSmokeEnvironment.OutputUsdPerMillion] = "0"; }),
            ("zero max tokens", env => env[LiveSmokeEnvironment.MaxTokens] = "0"),
            ("azure missing endpoint", env => SetAzure(env, removeEndpoint: true)),
            ("azure missing deployment", env => SetAzure(env, removeDeployment: true))
        };

        foreach (var (name, mutate) in cases)
        {
            var ledgerPath = Path.Combine(temp.Path, name.Replace(' ', '-') + ".jsonl");
            var env = ValidEnv(ledgerPath);
            mutate(env);
            var factory = new CountingFactory();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exitCode = await LiveSmokeCommand.RunAsync([], env, temp.Path, stdout, stderr, factory.Create);

            exitCode.ShouldNotBe(0, $"case '{name}' should be refused");
            factory.Calls.ShouldBe(0, $"case '{name}' must not create or call a provider");
            File.Exists(ledgerPath).ShouldBeFalse($"case '{name}' must not write a ledger");
            stderr.ToString().ShouldContain("Refusing live smoke", customMessage: $"case '{name}'");
            (stdout.ToString() + stderr.ToString()).ShouldNotContain(SecretKey, customMessage: $"case '{name}'");
        }
    }

    [Fact]
    public async Task Dry_run_requires_full_opt_in_configuration_prints_projection_and_makes_no_call_or_ledger_entry()
    {
        using var temp = new TempDirectory();
        var ledgerPath = Path.Combine(temp.Path, "ledger.jsonl");
        var factory = new CountingFactory();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await LiveSmokeCommand.RunAsync(["--dry-run"], ValidEnv(ledgerPath), temp.Path, stdout, stderr, factory.Create);

        exitCode.ShouldBe(0);
        stderr.ToString().ShouldBeEmpty();
        factory.Calls.ShouldBe(0);
        File.Exists(ledgerPath).ShouldBeFalse();
        var output = stdout.ToString();
        output.ShouldContain("Dry run");
        output.ShouldContain("no provider call");
        output.ShouldContain("Provider: OpenAiCompatible");
        output.ShouldContain("Model: test-model");
        output.ShouldContain("Projected call spend (USD):");
        output.ShouldContain("Spend cap (USD): 1.000000");
        output.ShouldNotContain(SecretKey);

        using var dryStdout = new StringWriter();
        using var dryStderr = new StringWriter();
        var dryRefusal = await LiveSmokeCommand.RunAsync(["--dry-run"], new Dictionary<string, string?>(), temp.Path, dryStdout, dryStderr, factory.Create);
        dryRefusal.ShouldNotBe(0);
        factory.Calls.ShouldBe(0);
        dryStderr.ToString().ShouldContain("Refusing live smoke");
    }

    [Fact]
    public async Task Refuses_before_call_when_projected_spend_would_exceed_the_spend_cap()
    {
        using var temp = new TempDirectory();
        var ledgerPath = Path.Combine(temp.Path, "ledger.jsonl");
        var env = ValidEnv(ledgerPath);
        env[LiveSmokeEnvironment.SpendCapUsd] = "0.0001";
        var factory = new CountingFactory();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await LiveSmokeCommand.RunAsync([], env, temp.Path, stdout, stderr, factory.Create);

        exitCode.ShouldBe(3);
        factory.Calls.ShouldBe(0);
        File.Exists(ledgerPath).ShouldBeFalse();
        stderr.ToString().ShouldContain("would exceed the spend cap");
        stderr.ToString().ShouldContain("No network call was made");
        stdout.ToString().ShouldContain("Projected call spend (USD):");
    }

    [Fact]
    public async Task Refuses_before_call_when_existing_ledger_spend_plus_projection_exceeds_the_spend_cap()
    {
        using var temp = new TempDirectory();
        var ledgerPath = Path.Combine(temp.Path, "ledger.jsonl");
        File.WriteAllText(ledgerPath,
            """{"timestamp":"2026-12-25T00:00:00Z","provider":"OpenAiCompatible","model":"test-model","promptTokens":1,"completionTokens":1,"estimatedUsd":0.9995,"capUsd":1.00,"cumulativeUsd":0.9995}""" + "\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var env = ValidEnv(ledgerPath);
        env[LiveSmokeEnvironment.SpendCapUsd] = "1.00";
        var factory = new CountingFactory();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await LiveSmokeCommand.RunAsync([], env, temp.Path, stdout, stderr, factory.Create);

        exitCode.ShouldBe(3);
        factory.Calls.ShouldBe(0);
        stderr.ToString().ShouldContain("would exceed the spend cap");
        File.ReadAllLines(ledgerPath).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Successful_fake_provider_call_appends_spend_ledger_with_provider_model_tokens_and_estimates_but_no_credentials()
    {
        using var temp = new TempDirectory();
        var ledgerPath = Path.Combine(temp.Path, "nested", "ledger.jsonl");
        var factory = new CountingFactory();
        var time = new FixedTime(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var firstExit = await LiveSmokeCommand.RunAsync([], ValidEnv(ledgerPath), temp.Path, stdout, stderr, factory.Create, time);
        firstExit.ShouldBe(0, stderr.ToString());
        factory.Calls.ShouldBe(1);
        var request = factory.Requests.ShouldHaveSingleItem();
        request.Purpose.ShouldBe(LlmPurposes.Eval);
        request.PromptVersion.ShouldBe(LiveSmokeRunner.PromptVersion);
        request.Model.ShouldBe("test-model");
        request.MaxTokens.ShouldBe(400);
        request.ResponseSchema.Name.ShouldBe(LlmOutputSchemas.ClassificationName);
        request.Messages.ShouldHaveSingleItem();
        request.Messages[0].Content.ShouldNotContain(SecretKey);

        var lines = File.ReadAllLines(ledgerPath);
        lines.ShouldHaveSingleItem();
        using (var entry = JsonDocument.Parse(lines[0]))
        {
            entry.RootElement.GetProperty("timestamp").GetDateTimeOffset().ShouldBe(time.GetUtcNow());
            entry.RootElement.GetProperty("provider").GetString().ShouldBe("OpenAiCompatible");
            entry.RootElement.GetProperty("model").GetString().ShouldBe("test-model");
            entry.RootElement.GetProperty("promptTokens").GetInt32().ShouldBe(120);
            entry.RootElement.GetProperty("completionTokens").GetInt32().ShouldBe(40);
            entry.RootElement.GetProperty("estimatedUsd").GetDecimal().ShouldBe(0.0002m);
            entry.RootElement.GetProperty("capUsd").GetDecimal().ShouldBe(1.00m);
            entry.RootElement.GetProperty("cumulativeUsd").GetDecimal().ShouldBe(0.0002m);
        }

        // A second run reads the existing ledger and appends a cumulative entry.
        var secondStdout = new StringWriter();
        var secondStderr = new StringWriter();
        var secondExit = await LiveSmokeCommand.RunAsync([], ValidEnv(ledgerPath), temp.Path, secondStdout, secondStderr, factory.Create, time);
        secondExit.ShouldBe(0, secondStderr.ToString());
        factory.Calls.ShouldBe(2);
        var secondLines = File.ReadAllLines(ledgerPath);
        secondLines.Length.ShouldBe(2);
        using (var secondEntry = JsonDocument.Parse(secondLines[1]))
        {
            secondEntry.RootElement.GetProperty("cumulativeUsd").GetDecimal().ShouldBe(0.0004m);
        }

        var allOutput = stdout.ToString() + stderr.ToString() + secondStdout.ToString() + secondStderr.ToString() + File.ReadAllText(ledgerPath);
        allOutput.ShouldNotContain(SecretKey);
        stdout.ToString().ShouldContain("Ledger appended:");
        stdout.ToString().ShouldNotContain("Dry run");
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("{\"estimatedUsd\":\"lots\"}")]
    [InlineData("{\"estimatedUsd\":-1}")]
    public async Task Corrupt_or_unreadable_ledger_fails_closed_without_a_call(string ledgerContent)
    {
        using var temp = new TempDirectory();
        var ledgerPath = Path.Combine(temp.Path, "ledger.jsonl");
        File.WriteAllText(ledgerPath, ledgerContent + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var factory = new CountingFactory();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await LiveSmokeCommand.RunAsync([], ValidEnv(ledgerPath), temp.Path, stdout, stderr, factory.Create);

        exitCode.ShouldBe(2);
        factory.Calls.ShouldBe(0);
        stderr.ToString().ShouldContain("ledger is corrupt or unreadable");
        File.ReadAllText(ledgerPath).ShouldBe(ledgerContent + "\n");
    }

    [Fact]
    public async Task Azure_openai_configuration_uses_deployment_as_model_when_model_is_not_set()
    {
        using var temp = new TempDirectory();
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [LiveSmokeEnvironment.Provider] = "AzureOpenAi",
            [LiveSmokeEnvironment.Endpoint] = "https://example.openai.azure.com",
            [LiveSmokeEnvironment.Deployment] = "smoke-deployment",
            [LiveSmokeEnvironment.ApiKey] = SecretKey,
            [LiveSmokeEnvironment.SpendCapUsd] = "1.00",
            [LiveSmokeEnvironment.InputUsdPerMillion] = "1.00",
            [LiveSmokeEnvironment.OutputUsdPerMillion] = "2.00",
            [LiveSmokeEnvironment.LedgerPath] = Path.Combine(temp.Path, "ledger.jsonl")
        };
        var loaded = LiveSmokeConfigLoader.Load(env, ["--dry-run"], temp.Path);
        loaded.Errors.ShouldBeEmpty();
        var config = loaded.Config.ShouldNotBeNull();
        config.Provider.ShouldBe(LlmProviders.AzureOpenAi);
        config.Model.ShouldBe("smoke-deployment");
        config.Deployment.ShouldBe("smoke-deployment");
        config.ApiVersion.ShouldBe("2024-10-21");
        config.DryRun.ShouldBeTrue();

        var factory = new CountingFactory(LlmProviders.AzureOpenAi);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exitCode = await LiveSmokeCommand.RunAsync([], env, temp.Path, stdout, stderr, factory.Create);
        exitCode.ShouldBe(0, stderr.ToString());
        factory.Calls.ShouldBe(1);
        factory.Requests[0].Model.ShouldBe("smoke-deployment");

        using var helpOut = new StringWriter();
        using var helpErr = new StringWriter();
        var helpExit = await LiveSmokeCommand.RunAsync(["--help"], new Dictionary<string, string?>(), temp.Path, helpOut, helpErr);
        helpExit.ShouldBe(0);
        helpOut.ToString().ShouldContain("TRIAGENT_LIVE_SMOKE_PROVIDER");
        helpOut.ToString().ShouldContain("--dry-run");
    }

    private static void SetAzure(Dictionary<string, string?> env, bool removeEndpoint = false, bool removeDeployment = false)
    {
        env[LiveSmokeEnvironment.Provider] = "AzureOpenAi";
        env.Remove(LiveSmokeEnvironment.BaseUrl);
        env.Remove(LiveSmokeEnvironment.Model);
        if (removeEndpoint) env.Remove(LiveSmokeEnvironment.Endpoint);
        else env[LiveSmokeEnvironment.Endpoint] = "https://example.openai.azure.com";
        if (removeDeployment) env.Remove(LiveSmokeEnvironment.Deployment);
        else env[LiveSmokeEnvironment.Deployment] = "smoke-deployment";
    }

    private sealed class CountingFactory(string provider = LlmProviders.OpenAiCompatible) : ILlmClient
    {
        public int Calls { get; private set; }
        public List<LlmRequest> Requests { get; } = [];
        public string Provider { get; } = provider;

        public ILlmClient Create(LiveSmokeConfig config)
        {
            Calls++;
            return this;
        }

        public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new LlmCompletion("test-model", "{\"category\":\"billing_refund\"}", 120, 40, 12));
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "triagent-live-smoke-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
