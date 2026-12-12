using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;
using TokenGate.Core.Providers;
using TokenGate.Providers;

namespace TokenGate.Providers.Tests;

/// <summary>Provider-level compatibility checks for passthrough parameters and Azure URLs.</summary>
public sealed class ProviderCompatibilityTests
{
    [Fact]
    public void Provider_body_preserves_request_parameters()
    {
        var request = new ChatRequest
        {
            Model = "client-model",
            Messages = [ChatMessage.Text("user", "Hello")],
            Tools =
            [
                JsonSerializer.SerializeToElement(new
                {
                    type = "function",
                    function = new { name = "lookup", parameters = new { type = "object" } }
                })
            ],
            ToolChoice = JsonSerializer.SerializeToElement("required"),
            ResponseFormat = JsonSerializer.SerializeToElement(new { type = "json_object" }),
            Stop = JsonSerializer.SerializeToElement(new[] { "END", "STOP" }),
            Logprobs = true,
            TopLogprobs = 3,
            N = 2
        };

        var body = ProviderHttp.BuildBody(
            request,
            new DeploymentConfig { Model = "mock-small" },
            stream: true);

        body["model"]!.GetValue<string>().Should().Be("mock-small");
        body["stream"]!.GetValue<bool>().Should().BeTrue();
        body["stream_options"]!["include_usage"]!.GetValue<bool>().Should().BeTrue();
        body["tools"]!.AsArray().Should().HaveCount(1);
        body["tool_choice"]!.GetValue<string>().Should().Be("required");
        body["response_format"]!["type"]!.GetValue<string>().Should().Be("json_object");
        body["stop"]!.AsArray().Should().HaveCount(2);
        body["logprobs"]!.GetValue<bool>().Should().BeTrue();
        body["top_logprobs"]!.GetValue<int>().Should().Be(3);
        body["n"]!.GetValue<int>().Should().Be(2);
    }

    [Fact]
    public async Task Azure_provider_uses_deployment_and_api_version_override()
    {
        var handler = new CaptureHandler();
        var provider = new AzureOpenAiProvider(
            new SingleClientFactory(handler),
            Options.Create(new AzureOpenAiOptions
            {
                Endpoint = "https://example.openai.azure.com",
                ApiKey = "azure-key",
                ApiVersion = "2024-10-21"
            }));

        var call = new ProviderCall(
            new ChatRequest
            {
                Model = "client-model",
                Messages = [ChatMessage.Text("user", "Hello")],
                Stop = JsonSerializer.SerializeToElement("END")
            },
            new DeploymentConfig
            {
                Provider = "azure-openai",
                Deployment = "support-gpt",
                Model = "gpt-4o-mini",
                ApiVersion = "2024-12-01-preview"
            },
            new Dictionary<string, string>());

        var response = await provider.CompleteAsync(call, CancellationToken.None);

        response.Id.Should().Be("chatcmpl-test");
        handler.RequestUri!.AbsoluteUri.Should().Be(
            "https://example.openai.azure.com/openai/deployments/support-gpt/chat/completions?api-version=2024-12-01-preview");
        handler.ApiKey.Should().Be("azure-key");
        handler.Body.Should().Contain("\"stop\":\"END\"");
        handler.Body.Should().Contain("\"model\":\"gpt-4o-mini\"");
    }

    [Fact]
    public async Task Openai_compatible_provider_uses_bearer_auth_and_base_url()
    {
        var handler = new CaptureHandler();
        var provider = new OpenAiCompatibleProvider(
            new SingleClientFactory(handler),
            Options.Create(new OpenAiCompatibleOptions
            {
                BaseUrl = "https://api.example.test/v1",
                ApiKey = "provider-key"
            }));

        var call = new ProviderCall(
            new ChatRequest
            {
                Model = "client-model",
                Messages = [ChatMessage.Text("user", "Hello")],
                ResponseFormat = JsonSerializer.SerializeToElement(new { type = "json_object" })
            },
            new DeploymentConfig { Provider = "openai-compatible", Model = "gpt-4o-mini" },
            new Dictionary<string, string>());

        var response = await provider.CompleteAsync(call, CancellationToken.None);

        response.Id.Should().Be("chatcmpl-test");
        handler.RequestUri!.AbsoluteUri.Should().Be("https://api.example.test/v1/chat/completions");
        handler.Authorization.Should().Be("Bearer provider-key");
        handler.Body.Should().Contain("\"response_format\":{\"type\":\"json_object\"}");
    }

    private sealed class SingleClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public SingleClientFactory(HttpMessageHandler handler)
        {
            _handler = handler;
        }

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        public string? Authorization { get; private set; }

        public string? ApiKey { get; private set; }

        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            ApiKey = request.Headers.TryGetValues("api-key", out var values)
                ? values.SingleOrDefault()
                : null;
            Body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"id\":\"chatcmpl-test\",\"object\":\"chat.completion\",\"created\":1,\"model\":\"m\",\"choices\":[]}",
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }
}
