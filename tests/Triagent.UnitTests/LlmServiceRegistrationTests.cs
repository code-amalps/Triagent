using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class LlmServiceRegistrationTests
{
    [Fact]
    public void Default_configuration_registers_heuristic_mock_and_structured_service()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>());

        provider.GetRequiredService<ILlmClient>().ShouldBeOfType<HeuristicMockLlmClient>();
        provider.GetRequiredService<ILlmStructuredClient>().ShouldBeOfType<StructuredLlmService>();
        provider.GetRequiredService<LlmOptions>().StorePrompts.ShouldBeFalse();
        provider.GetRequiredService<LlmOptions>().UseJsonSchema.ShouldBeTrue();
    }

    [Fact]
    public void Scripted_mock_is_a_singleton_shared_by_interfaces()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "ScriptedMock",
            ["Llm:StorePrompts"] = "true"
        });

        var scripted = provider.GetRequiredService<ILlmClient>().ShouldBeOfType<ScriptedMockLlmClient>();
        provider.GetRequiredService<ScriptedMockLlmClient>().ShouldBeSameAs(scripted);
        provider.GetRequiredService<LlmOptions>().StorePrompts.ShouldBeTrue();
    }

    [Fact]
    public void OpenAi_compatible_registration_resolves_client_and_binds_pricing()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAiCompatible",
            ["Llm:BaseUrl"] = "https://llm.example.test/v1",
            ["Llm:ApiKey"] = "test-key",
            ["Llm:Model"] = "gpt-test",
            ["Llm:Pricing:gpt-test:InputPerMillionUsd"] = "1.5",
            ["Llm:Pricing:gpt-test:OutputPerMillionUsd"] = "3"
        });

        provider.GetRequiredService<ILlmClient>().ShouldBeOfType<OpenAiCompatibleLlmClient>();
        var options = provider.GetRequiredService<LlmOptions>();
        var price = provider.GetRequiredService<LlmPriceTable>().Price("gpt-test", 1_000_000, 1_000_000);
        price.PricingConfigured.ShouldBeTrue();
        price.CostUsd.ShouldBe(4.5m);
        options.Pricing.ContainsKey("gpt-test").ShouldBeTrue();
    }

    [Fact]
    public void Fallback_provider_is_off_by_default_and_wraps_the_primary_provider_when_configured()
    {
        using (var withoutFallback = BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAiCompatible",
            ["Llm:BaseUrl"] = "https://llm.example.test/v1",
            ["Llm:ApiKey"] = "test-key",
            ["Llm:Model"] = "gpt-test"
        }))
        {
            withoutFallback.GetRequiredService<ILlmClient>().ShouldBeOfType<OpenAiCompatibleLlmClient>();
            withoutFallback.GetRequiredService<LlmOptions>().FallbackProvider.ShouldBeNull();
        }

        using var withFallback = BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAiCompatible",
            ["Llm:BaseUrl"] = "https://llm.example.test/v1",
            ["Llm:ApiKey"] = "test-key",
            ["Llm:Model"] = "gpt-test",
            ["Llm:FallbackProvider"] = "OpenAiCompatible",
            ["Llm:FallbackBaseUrl"] = "https://fallback.example.test/v1",
            ["Llm:FallbackApiKey"] = "fallback-key",
            ["Llm:FallbackModel"] = "fallback-model"
        });
        withFallback.GetRequiredService<ILlmClient>().ShouldBeOfType<FallbackLlmClient>();
        withFallback.GetRequiredService<LlmOptions>().FallbackProvider.ShouldBe("OpenAiCompatible");
    }

    [Fact]
    public void Azure_registration_supports_entra_auth_without_a_key_or_custom_token_provider()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "AzureOpenAi",
            ["Llm:Endpoint"] = "https://resource.openai.azure.com",
            ["Llm:Deployment"] = "deploy-1",
            ["Llm:UseEntraAuth"] = "true"
        });

        provider.GetRequiredService<ILlmClient>().ShouldBeOfType<AzureOpenAiLlmClient>();
    }

    [Fact]
    public async Task Azure_entra_registration_without_token_provider_fails_clearly_at_call_time()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "AzureOpenAi",
            ["Llm:Endpoint"] = "https://resource.openai.azure.com",
            ["Llm:Deployment"] = "deploy-1",
            ["Llm:UseEntraAuth"] = "true"
        });
        var client = provider.GetRequiredService<ILlmClient>();

        var exception = await Should.ThrowAsync<LlmProviderException>(
            () => client.CompleteAsync(LlmTestHelpers.Request(LlmOutputSchemas.Classification)));

        exception.ErrorCode.ShouldBe(LlmFailureCodes.ProviderError);
        exception.Message.ShouldContain("IAzureAccessTokenProvider");
    }

    [Fact]
    public void Invalid_configuration_fails_fast()
    {
        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "UnknownVendor"
        }).Dispose()).Message.ShouldContain("Unsupported LLM provider");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAiCompatible",
            ["Llm:Model"] = "gpt-test"
        }).Dispose()).Message.ShouldContain("Llm:BaseUrl");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAiCompatible",
            ["Llm:BaseUrl"] = "https://llm.example.test/v1"
        }).Dispose()).Message.ShouldContain("Llm:Model");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAiCompatible",
            ["Llm:BaseUrl"] = "ftp://llm.example.test/v1",
            ["Llm:Model"] = "gpt-test"
        }).Dispose()).Message.ShouldContain("absolute http(s) URL");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "OpenAiCompatible",
            ["Llm:BaseUrl"] = "https://user:pass@llm.example.test/v1",
            ["Llm:Model"] = "gpt-test"
        }).Dispose()).Message.ShouldContain("absolute http(s) URL");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "AzureOpenAi",
            ["Llm:Endpoint"] = "https://resource.openai.azure.com",
            ["Llm:Deployment"] = "deploy-1"
        }).Dispose()).Message.ShouldContain("Llm:ApiKey");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Provider"] = "AzureOpenAi",
            ["Llm:Endpoint"] = "https://resource.openai.azure.com",
            ["Llm:ApiKey"] = "key"
        }).Dispose()).Message.ShouldContain("Llm:Deployment");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:TimeoutSeconds"] = "0"
        }).Dispose()).Message.ShouldContain("Llm:TimeoutSeconds");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:MaxRetries"] = "6"
        }).Dispose()).Message.ShouldContain("Llm:MaxRetries");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:Pricing:gpt-test:InputPerMillionUsd"] = "-1"
        }).Dispose()).Message.ShouldContain("non-negative");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:CircuitBreakerFailureThreshold"] = "0"
        }).Dispose()).Message.ShouldContain("Llm:CircuitBreakerFailureThreshold");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:CircuitBreakerBreakSeconds"] = "0"
        }).Dispose()).Message.ShouldContain("Llm:CircuitBreakerBreakSeconds");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:FallbackProvider"] = "ScriptedMock"
        }).Dispose()).Message.ShouldContain("Unsupported LLM fallback provider");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:FallbackProvider"] = "OpenAiCompatible",
            ["Llm:FallbackModel"] = "fallback-model"
        }).Dispose()).Message.ShouldContain("Llm:FallbackBaseUrl");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:FallbackProvider"] = "OpenAiCompatible",
            ["Llm:FallbackBaseUrl"] = "https://fallback.example.test/v1"
        }).Dispose()).Message.ShouldContain("Llm:FallbackModel");

        Should.Throw<InvalidOperationException>(() => BuildProvider(new Dictionary<string, string?>
        {
            ["Llm:FallbackProvider"] = "AzureOpenAi",
            ["Llm:FallbackEndpoint"] = "https://resource.openai.azure.com",
            ["Llm:FallbackDeployment"] = "deploy-1"
        }).Dispose()).Message.ShouldContain("Llm:FallbackApiKey");
    }

    private static ServiceProvider BuildProvider(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<TriagentDbContext>(options => options.UseInMemoryDatabase("llm-di"));
        services.AddSingleton(TimeProvider.System);
        services.AddTriagentLlm(configuration);
        return services.BuildServiceProvider();
    }
}
