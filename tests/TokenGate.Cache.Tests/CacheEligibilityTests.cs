using FluentAssertions;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache.Tests;

public sealed class CacheEligibilityTests
{
    private static readonly CacheOptions Options = new()
    {
        Enabled = true,
        MaxTemperature = 0.2,
        CacheableFinishReasons = ["stop", "tool_calls"]
    };

    [Fact]
    public void Requests_without_temperature_use_the_provider_default_and_are_not_eligible()
    {
        CacheEligibility.IsEligible(Options, Request(temperature: null), cacheDirective: null)
            .Should().BeFalse();
    }

    [Theory]
    [InlineData(0.0, true)]
    [InlineData(0.2, true)]
    [InlineData(0.21, false)]
    [InlineData(1.0, false)]
    public void Temperature_gate_matches_the_configured_maximum(double temperature, bool expected)
    {
        CacheEligibility.IsEligible(Options, Request(temperature), cacheDirective: null)
            .Should().Be(expected);
    }

    [Fact]
    public void Bypass_and_disabled_cache_are_not_eligible()
    {
        CacheEligibility.IsEligible(Options, Request(0.1), "bypass").Should().BeFalse();
        CacheEligibility.IsEligible(Options, Request(0.1), "BYPASS").Should().BeFalse();
        CacheEligibility.IsEligible(Options, Request(0.1), "refresh").Should().BeTrue();

        var disabled = new CacheOptions { Enabled = false, MaxTemperature = 0.2 };
        CacheEligibility.IsEligible(disabled, Request(0.1), cacheDirective: null).Should().BeFalse();
    }

    [Fact]
    public void N_greater_than_one_is_not_eligible()
    {
        var request = Request(0.1);
        request.N = 2;
        CacheEligibility.IsEligible(Options, request, cacheDirective: null).Should().BeFalse();
    }

    [Fact]
    public void Image_and_other_non_text_parts_are_not_eligible()
    {
        var request = Request(0.1);
        request.Messages[0].Content = System.Text.Json.JsonSerializer.SerializeToElement(new object[]
        {
            new { type = "text", text = "Describe this" },
            new { type = "image_url", image_url = new { url = "https://example.test/a.png" } }
        });

        CacheEligibility.IsEligible(Options, request, cacheDirective: null).Should().BeFalse();
    }

    [Theory]
    [InlineData("stop", true)]
    [InlineData("tool_calls", true)]
    [InlineData("length", false)]
    [InlineData("content_filter", false)]
    [InlineData(null, false)]
    public void Only_complete_finish_reasons_are_storable(string? finishReason, bool expected)
    {
        CacheEligibility.IsStorable(Options, finishReason).Should().Be(expected);
    }

    private static ChatRequest Request(double? temperature) => new()
    {
        Model = "mock-small",
        Temperature = temperature,
        Messages = [ChatMessage.Text("user", "Hello world")]
    };
}
