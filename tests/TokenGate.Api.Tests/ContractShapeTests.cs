using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TokenGate.Api.Tests;

public sealed class ContractShapeTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;

    public ContractShapeTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Response_shape_matches_recorded_openai_fixture()
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "openai-chat-completion.json");
        using var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(fixturePath));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "tg-cheap",
                messages = new[] { new { role = "user", content = "Hello" } }
            })
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "tg_live_dev_only_change_me");

        using var response = await _client.SendAsync(request);
        using var actual = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        AssertShape(fixture.RootElement, actual.RootElement, "$");
    }

    private static void AssertShape(JsonElement expected, JsonElement actual, string path)
    {
        if (expected.ValueKind == JsonValueKind.Object)
        {
            actual.ValueKind.Should().Be(JsonValueKind.Object, path);
            foreach (var property in expected.EnumerateObject())
            {
                actual.TryGetProperty(property.Name, out var child)
                    .Should().BeTrue($"{path}.{property.Name} should exist");
                AssertShape(property.Value, child, $"{path}.{property.Name}");
            }

            return;
        }

        if (expected.ValueKind == JsonValueKind.Array)
        {
            actual.ValueKind.Should().Be(JsonValueKind.Array, path);
            if (expected.GetArrayLength() > 0 && actual.GetArrayLength() > 0)
            {
                AssertShape(expected[0], actual[0], path + "[0]");
            }
        }
    }
}
