using System.Text;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Core.Caching;
using TokenGate.Core.Models;

namespace TokenGate.Cache.Tests;

public sealed class CacheKeyBuilderTests
{
    private const string Tenant = "01JDEV0000000000000000000";
    private const string Deployment = "mock-small";

    [Fact]
    public void Key_is_stable_under_json_reordering_and_whitespace()
    {
        var baseline = CacheKeyBuilder.Build(Tenant, Deployment, Parse(FixedJson()));

        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var request = Parse(RandomizedJson(random));
            var key = CacheKeyBuilder.Build(Tenant, Deployment, request);
            key.Should().Be(baseline, "the canonical key must not depend on JSON formatting");
        }
    }

    [Fact]
    public void Key_is_stable_when_tool_definitions_are_reordered()
    {
        var first = Parse(FixedJson(toolsReversed: false));
        var second = Parse(FixedJson(toolsReversed: true));

        CacheKeyBuilder.Build(Tenant, Deployment, first)
            .Should().Be(CacheKeyBuilder.Build(Tenant, Deployment, second));
    }

    [Fact]
    public void Key_ignores_user_and_stream_fields()
    {
        var first = Parse("""
            {"model":"mock-small","messages":[{"role":"user","content":"Hello world"}],"temperature":0.1,"user":"alice","stream":false}
            """);
        var second = Parse("""
            {"model":"mock-small","messages":[{"role":"user","content":"Hello world"}],"temperature":0.1,"user":"bob","stream":true}
            """);

        CacheKeyBuilder.Build(Tenant, Deployment, first)
            .Should().Be(CacheKeyBuilder.Build(Tenant, Deployment, second));
    }

    [Fact]
    public void Key_differs_by_tenant_deployment_prompt_temperature_and_seed()
    {
        var request = Parse(FixedJson());
        var baseline = CacheKeyBuilder.Build(Tenant, Deployment, request);

        CacheKeyBuilder.Build("01JDEV0000000000000000001", Deployment, request)
            .Should().NotBe(baseline);
        CacheKeyBuilder.Build(Tenant, "mock-large", request)
            .Should().NotBe(baseline);

        var differentPrompt = Parse(FixedJson(content: "Hello there"));
        CacheKeyBuilder.Build(Tenant, Deployment, differentPrompt)
            .Should().NotBe(baseline);

        var differentTemperature = Parse(FixedJson());
        differentTemperature.Temperature = 0.2;
        CacheKeyBuilder.Build(Tenant, Deployment, differentTemperature)
            .Should().NotBe(baseline);

        var differentSeed = Parse(FixedJson());
        differentSeed.Seed = 43;
        CacheKeyBuilder.Build(Tenant, Deployment, differentSeed)
            .Should().NotBe(baseline);
    }

    [Fact]
    public void Key_normalizes_whitespace_inside_message_text()
    {
        var first = Parse(FixedJson(content: "Hello world"));
        var second = Parse(FixedJson(content: "  Hello\\t\\tworld \\n"));

        CacheKeyBuilder.Build(Tenant, Deployment, first)
            .Should().Be(CacheKeyBuilder.Build(Tenant, Deployment, second));
    }

    [Fact]
    public void Key_is_a_tenant_prefixed_sha256_digest()
    {
        var key = CacheKeyBuilder.Build(Tenant, Deployment, Parse(FixedJson()));

        key.Should().StartWith($"tg:cache:{Tenant}:");
        key[(key.LastIndexOf(':') + 1)..].Should().MatchRegex("^[0-9a-f]{64}$");
    }

    private static ChatRequest Parse(string json) =>
        JsonSerializer.Deserialize<ChatRequest>(json, JsonDefaults.Api)
        ?? throw new InvalidOperationException("Could not parse test request.");

    private static string FixedJson(
        string content = "Hello world",
        bool toolsReversed = false)
    {
        const string lookup = """
            {"type":"function","function":{"name":"lookup","description":"Look up a value","parameters":{"type":"object","properties":{"q":{"type":"string"}}}}}
            """;
        const string calc = """
            {"type":"function","function":{"name":"calc","description":"Do math","parameters":{"type":"object","properties":{"x":{"type":"number"}}}}}
            """;
        var tools = toolsReversed ? $"[{calc},{lookup}]" : $"[{lookup},{calc}]";

        return $$"""
            {
              "model": "mock-small",
              "messages": [{"role": "user", "content": "{{content}}"}],
              "temperature": 0.1,
              "top_p": 0.9,
              "tools": {{tools}},
              "tool_choice": "auto",
              "response_format": {"type": "text"},
              "seed": 42
            }
            """;
    }

    private static string RandomizedJson(Random random)
    {
        var content = Escape("  Hello" + Whitespace(random) + "world" + Whitespace(random));
        var messageProperties = new List<string>
        {
            "\"role\":\"user\"",
            $"\"content\":\"{content}\""
        };

        var tools = random.Next(2) == 0
            ? new[] { Tool(random, "lookup"), Tool(random, "calc") }
            : new[] { Tool(random, "calc"), Tool(random, "lookup") };

        var properties = new List<string>
        {
            "\"model\":\"mock-small\"",
            $"\"messages\":[{Object(messageProperties, random)}]",
            "\"temperature\":0.1",
            "\"top_p\":0.9",
            $"\"tools\":[{string.Join(",", tools)}]",
            "\"tool_choice\":\"auto\"",
            "\"response_format\":" + Object(["\"type\":\"text\""], random),
            "\"seed\":42",
            $"\"user\":\"user-{random.Next(1000)}\"",
            $"\"stream\":{(random.Next(2) == 0 ? "true" : "false")}"
        };

        return Object(properties, random);
    }

    private static string Tool(Random random, string name)
    {
        var (description, parameterName, parameterType) = name switch
        {
            "lookup" => ("Look up a value", "q", "string"),
            _ => ("Do math", "x", "number")
        };

        var parameterValue = Object([$"\"type\":\"{parameterType}\""], random);
        var properties = Object([$"\"{parameterName}\":{parameterValue}"], random);
        var parameters = Object(["\"type\":\"object\"", $"\"properties\":{properties}"], random);
        var function = Object(
            [$"\"name\":\"{name}\"", $"\"description\":\"{description}\"", $"\"parameters\":{parameters}"],
            random);
        return Object(["\"type\":\"function\"", $"\"function\":{function}"], random);
    }

    private static string Object(IReadOnlyList<string> parts, Random random) =>
        "{" + Join(parts, random) + "}";

    private static string Join(IReadOnlyList<string> parts, Random random)
    {
        var ordered = parts.OrderBy(_ => random.Next()).ToList();
        var builder = new StringBuilder();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',').Append(Whitespace(random));
            }

            builder.Append(ordered[i]);
        }

        builder.Append(Whitespace(random));
        return builder.ToString();
    }

    private static string Whitespace(Random random) => random.Next(4) switch
    {
        0 => " ",
        1 => "   ",
        2 => "\n  ",
        _ => "\t"
    };

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
}
