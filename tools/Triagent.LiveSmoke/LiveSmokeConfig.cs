using System.Globalization;
using Triagent.Application.Llm;

namespace Triagent.LiveSmoke;

public sealed record LiveSmokeConfig(
    string Provider,
    string BaseUrl,
    string Endpoint,
    string Deployment,
    string ApiVersion,
    string Model,
    string ApiKey,
    decimal SpendCapUsd,
    decimal InputPerMillionUsd,
    decimal OutputPerMillionUsd,
    int MaxTokens,
    string LedgerPath,
    bool DryRun);

public static class LiveSmokeEnvironment
{
    public const string Prefix = "TRIAGENT_LIVE_SMOKE_";
    public const string DefaultLedgerRelativePath = ".tmp/live-smoke-spend-ledger.jsonl";

    public const string Provider = Prefix + "PROVIDER";
    public const string BaseUrl = Prefix + "BASE_URL";
    public const string Endpoint = Prefix + "ENDPOINT";
    public const string Deployment = Prefix + "DEPLOYMENT";
    public const string ApiVersion = Prefix + "API_VERSION";
    public const string Model = Prefix + "MODEL";
    public const string ApiKey = Prefix + "API_KEY";
    public const string SpendCapUsd = Prefix + "SPEND_CAP_USD";
    public const string InputUsdPerMillion = Prefix + "INPUT_USD_PER_MILLION";
    public const string OutputUsdPerMillion = Prefix + "OUTPUT_USD_PER_MILLION";
    public const string MaxTokens = Prefix + "MAX_TOKENS";
    public const string LedgerPath = Prefix + "LEDGER_PATH";
}

public sealed record LiveSmokeConfigResult(LiveSmokeConfig? Config, IReadOnlyList<string> Errors);

public static class LiveSmokeConfigLoader
{
    public static LiveSmokeConfigResult Load(IReadOnlyDictionary<string, string?> environment, string[] args, string repoRoot)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(repoRoot);

        var errors = new List<string>();
        var dryRun = false;
        foreach (var arg in args)
        {
            if (arg == "--dry-run") dryRun = true;
            else errors.Add($"Unknown argument '{arg}'. Supported arguments: --dry-run.");
        }

        string? Get(string key)
        {
            if (!environment.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value)) return null;
            return value.Trim();
        }

        var providerRaw = Get(LiveSmokeEnvironment.Provider);
        var provider = providerRaw switch
        {
            null => null,
            _ when providerRaw.Equals(LlmProviders.OpenAiCompatible, StringComparison.OrdinalIgnoreCase) => LlmProviders.OpenAiCompatible,
            _ when providerRaw.Equals(LlmProviders.AzureOpenAi, StringComparison.OrdinalIgnoreCase) => LlmProviders.AzureOpenAi,
            _ => null
        };
        if (providerRaw is null)
            errors.Add($"{LiveSmokeEnvironment.Provider} is required (OpenAiCompatible or AzureOpenAi only).");
        else if (provider is null)
            errors.Add($"{LiveSmokeEnvironment.Provider} must be OpenAiCompatible or AzureOpenAi; mock providers are refused.");

        var apiKey = Get(LiveSmokeEnvironment.ApiKey);
        if (apiKey is null) errors.Add($"{LiveSmokeEnvironment.ApiKey} is required.");

        string? baseUrl = null;
        string? endpoint = null;
        string? deployment = null;
        var apiVersion = Get(LiveSmokeEnvironment.ApiVersion) ?? "2024-10-21";
        string? model = Get(LiveSmokeEnvironment.Model);

        if (provider == LlmProviders.OpenAiCompatible)
        {
            baseUrl = Get(LiveSmokeEnvironment.BaseUrl);
            if (baseUrl is null) errors.Add($"{LiveSmokeEnvironment.BaseUrl} is required for OpenAiCompatible.");
            else if (!IsValidHttpUrl(baseUrl)) errors.Add($"{LiveSmokeEnvironment.BaseUrl} must be an absolute http(s) URL without user information, query, or fragment.");
            if (model is null) errors.Add($"{LiveSmokeEnvironment.Model} is required for OpenAiCompatible.");
        }
        else if (provider == LlmProviders.AzureOpenAi)
        {
            endpoint = Get(LiveSmokeEnvironment.Endpoint);
            deployment = Get(LiveSmokeEnvironment.Deployment);
            if (endpoint is null) errors.Add($"{LiveSmokeEnvironment.Endpoint} is required for AzureOpenAi.");
            else if (!IsValidHttpUrl(endpoint)) errors.Add($"{LiveSmokeEnvironment.Endpoint} must be an absolute http(s) URL without user information, query, or fragment.");
            if (deployment is null) errors.Add($"{LiveSmokeEnvironment.Deployment} is required for AzureOpenAi.");
            model ??= deployment;
            if (string.IsNullOrWhiteSpace(apiVersion)) errors.Add($"{LiveSmokeEnvironment.ApiVersion} cannot be blank when set.");
        }

        var capText = Get(LiveSmokeEnvironment.SpendCapUsd);
        decimal cap = 0m;
        if (capText is null) errors.Add($"{LiveSmokeEnvironment.SpendCapUsd} is required and must be a positive number.");
        else if (!TryDecimal(capText, out cap)) errors.Add($"{LiveSmokeEnvironment.SpendCapUsd} must be a positive number.");
        else if (cap <= 0m) errors.Add($"{LiveSmokeEnvironment.SpendCapUsd} must be positive.");

        var inputText = Get(LiveSmokeEnvironment.InputUsdPerMillion);
        decimal inputPrice = 0m;
        if (inputText is null) errors.Add($"{LiveSmokeEnvironment.InputUsdPerMillion} is required (use 0 only if output pricing is positive).");
        else if (!TryDecimal(inputText, out inputPrice)) errors.Add($"{LiveSmokeEnvironment.InputUsdPerMillion} must be a non-negative number.");
        else if (inputPrice < 0m) errors.Add($"{LiveSmokeEnvironment.InputUsdPerMillion} must be non-negative.");

        var outputText = Get(LiveSmokeEnvironment.OutputUsdPerMillion);
        decimal outputPrice = 0m;
        if (outputText is null) errors.Add($"{LiveSmokeEnvironment.OutputUsdPerMillion} is required (use 0 only if input pricing is positive).");
        else if (!TryDecimal(outputText, out outputPrice)) errors.Add($"{LiveSmokeEnvironment.OutputUsdPerMillion} must be a non-negative number.");
        else if (outputPrice < 0m) errors.Add($"{LiveSmokeEnvironment.OutputUsdPerMillion} must be non-negative.");

        if (inputText is not null && outputText is not null && inputPrice == 0m && outputPrice == 0m)
            errors.Add("At least one of the input/output prices must be positive so projected spend can be estimated.");

        var maxTokens = 400;
        var maxTokensText = Get(LiveSmokeEnvironment.MaxTokens);
        if (maxTokensText is not null)
        {
            if (!int.TryParse(maxTokensText, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxTokens) || maxTokens is < 1 or > 4096)
                errors.Add($"{LiveSmokeEnvironment.MaxTokens} must be an integer between 1 and 4096.");
        }

        var ledgerPath = Get(LiveSmokeEnvironment.LedgerPath);
        ledgerPath = string.IsNullOrWhiteSpace(ledgerPath)
            ? Path.Combine(repoRoot, ".tmp", "live-smoke-spend-ledger.jsonl")
            : Path.GetFullPath(ledgerPath, repoRoot);

        if (errors.Count > 0 || provider is null || apiKey is null || model is null || cap <= 0m)
            return new LiveSmokeConfigResult(null, errors);

        var config = new LiveSmokeConfig(
            provider,
            baseUrl ?? string.Empty,
            endpoint ?? string.Empty,
            deployment ?? string.Empty,
            apiVersion,
            model,
            apiKey,
            cap,
            inputPrice,
            outputPrice,
            maxTokens,
            ledgerPath,
            dryRun);
        return new LiveSmokeConfigResult(config, []);
    }

    private static bool TryDecimal(string text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    private static bool IsValidHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) &&
        string.IsNullOrEmpty(uri.Fragment);
}
