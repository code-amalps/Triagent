using System.Net;
using Shouldly;
using Triagent.Application.Connectors;
using Triagent.Infrastructure.Connectors;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ConnectorFrameworkTests
{
    [Fact]
    public async Task Address_guard_blocks_private_dns_answers_and_unsafe_schemes()
    {
        var guard = new ConnectorAddressGuard(new StaticResolver(IPAddress.Parse("10.20.30.40")));
        await Should.ThrowAsync<InvalidOperationException>(() => guard.ValidateAsync(new Uri("https://connector.example.test"), false));
        await guard.ValidateAsync(new Uri("http://connector.example.test"), true);
        await Should.ThrowAsync<InvalidOperationException>(() => guard.ValidateAsync(new Uri("file:///etc/passwd"), true));
        await Should.ThrowAsync<InvalidOperationException>(() => guard.ValidateAsync(new Uri("http://user:pass@connector.example.test"), true));
    }

    [Fact]
    public async Task Connector_retries_transient_reads_but_does_not_retry_writes_without_idempotency()
    {
        var readHandler = new SequenceHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var readConnector = CreateConnector(readHandler);
        using var readResponse = await readConnector.SendAsync(new ConnectorRequest(HttpMethod.Get, "customers"));
        readResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        readHandler.RequestCount.ShouldBe(2);

        var writeHandler = new SequenceHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var writeConnector = CreateConnector(writeHandler);
        using var writeResponse = await writeConnector.SendAsync(new ConnectorRequest(HttpMethod.Post, "customers", "{}"u8.ToArray()));
        writeResponse.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        writeHandler.RequestCount.ShouldBe(1);

        var idempotentWriteHandler = new SequenceHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var idempotentWriteConnector = CreateConnector(idempotentWriteHandler);
        using var idempotentWriteResponse = await idempotentWriteConnector.SendAsync(new ConnectorRequest(HttpMethod.Post, "customers", "{}"u8.ToArray(), Headers: new Dictionary<string, string> { ["Idempotency-Key"] = "stable-key" }));
        idempotentWriteResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        idempotentWriteHandler.RequestCount.ShouldBe(2);
    }

    [Fact]
    public async Task Connector_enforces_its_configured_timeout()
    {
        var handler = new SlowHandler();
        var connector = CreateConnector(handler, TimeSpan.FromMilliseconds(20));
        await Should.ThrowAsync<TimeoutException>(() => connector.SendAsync(new ConnectorRequest(HttpMethod.Get, "customers")));
        await Should.ThrowAsync<ArgumentException>(() => connector.SendAsync(new ConnectorRequest(HttpMethod.Get, "//attacker.example.test/customers")));
    }

    private static ConnectorHttpClient CreateConnector(HttpMessageHandler handler, TimeSpan? timeout = null) => new(
        new ConnectorOptions("crm", new Uri("https://connector.example.test/"), timeout ?? TimeSpan.FromSeconds(2), MaxRetries: 2),
        new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan },
        new ConnectorAddressGuard(new StaticResolver(IPAddress.Parse("8.8.8.8"))));

    private sealed class StaticResolver(IPAddress address) : IConnectorDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => Task.FromResult(new[] { address });
    }

    private sealed class SequenceHandler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var status = statuses[Math.Min(RequestCount, statuses.Length - 1)]; RequestCount++;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
