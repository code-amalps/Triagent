using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Application.Connectors;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ToolExecutorTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid OtherTenantId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [Fact]
    public async Task Crm_find_customer_reads_the_tenant_scoped_crm_record()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"cust-1","email":"alice@example.test","plan":"gold","status":"active","creditBalance":12.5}"""));

        var result = await harness.Executor.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""));

        result.Succeeded.ShouldBeTrue();
        result.Status.ShouldBe(ToolExecutionStatuses.Succeeded);
        result.Tool.ShouldBe("crm.find_customer");
        result.Risk.ShouldBe(ToolRiskLevels.Read);
        result.ErrorCode.ShouldBeNull();
        var output = result.Output!.Value;
        output.GetProperty("id").GetString().ShouldBe("cust-1");
        output.GetProperty("email").GetString().ShouldBe("alice@example.test");
        output.GetProperty("creditBalance").GetDecimal().ShouldBe(12.5m);

        var factoryCall = harness.Factory.Calls.ShouldHaveSingleItem();
        factoryCall.Name.ShouldBe("tool-crm");
        factoryCall.BaseAddress.ToString().ShouldBe("https://crm.example.test/");
        factoryCall.Timeout.ShouldBe(TimeSpan.FromSeconds(10));
        factoryCall.AllowPrivateNetworks.ShouldBeFalse();
        factoryCall.MaxRetries.ShouldBe(2);
        var connector = harness.Factory.LastConnector!;
        connector.Disposed.ShouldBeTrue();
        var request = connector.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Get);
        request.Path.ShouldBe("api/acme-retail/crm/customers/by-email/alice%40example.test");
    }

    [Fact]
    public async Task Crm_find_customer_returns_not_found_for_unknown_email()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await harness.Executor.ExecuteAsync("crm.find_customer", Args("""{"email":"missing@example.test"}"""));

        result.Status.ShouldBe(ToolExecutionStatuses.NotFound);
        result.ErrorCode.ShouldBe(ToolErrorCodes.NotFound);
        result.Output.ShouldBeNull();
        result.Succeeded.ShouldBeFalse();
        harness.Factory.LastConnector!.Disposed.ShouldBeTrue();
    }

    [Fact]
    public async Task Billing_read_tools_quote_limits_and_select_the_active_subscription()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        harness.Factory.Responder = (request, _) => Task.FromResult(request.RelativePath.Contains("orders", StringComparison.Ordinal)
            ? JsonResponse("""[{"id":"order-1","customerId":"cust-1","productId":"sku-1","status":"Delivered","deliveryDate":"2026-12-01","total":149.99,"refunded":0}]""")
            : JsonResponse("""[{"id":"sub-old","customerId":"cust-1","status":"cancelled","monthlyAmount":19,"renewalDate":"2027-01-01"},{"id":"sub-active","customerId":"cust-1","status":"active","monthlyAmount":29,"renewalDate":"2027-01-01"}]"""));

        var orders = await harness.Executor.ExecuteAsync("billing.get_orders", Args("""{"customer_id":"cust-1","limit":3}"""));
        var subscription = await harness.Executor.ExecuteAsync("billing.get_subscription", Args("""{"customer_id":"cust-1"}"""));

        orders.Succeeded.ShouldBeTrue();
        orders.Output!.Value.GetArrayLength().ShouldBe(1);
        orders.Output!.Value[0].GetProperty("id").GetString().ShouldBe("order-1");
        subscription.Succeeded.ShouldBeTrue();
        subscription.Output!.Value.GetProperty("id").GetString().ShouldBe("sub-active");
        harness.Factory.Calls.Count.ShouldBe(2);
        harness.Factory.Calls.ShouldAllBe(call => call.Name == "tool-billing");
        var requests = harness.Factory.LastConnector!.Requests;
        requests[0].Path.ShouldBe("api/acme-retail/billing/subscriptions?customerId=cust-1");
    }

    [Fact]
    public async Task Billing_get_orders_forwards_the_customer_and_limit_to_the_connector()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse("[]"));

        var result = await harness.Executor.ExecuteAsync("billing.get_orders", Args("""{"customer_id":"cust-1","limit":3}"""));

        result.Succeeded.ShouldBeTrue();
        result.Output!.Value.GetArrayLength().ShouldBe(0);
        var request = harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Get);
        request.Path.ShouldBe("api/acme-retail/billing/orders?customerId=cust-1&limit=3");
    }

    [Fact]
    public async Task Helpdesk_get_ticket_reads_the_tenant_scoped_ticket()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"New","priority":"Normal","tags":["delivery"],"notes":[],"replies":[]}"""));

        var result = await harness.Executor.ExecuteAsync("helpdesk.get_ticket", Args("""{"ticket_id":"ticket-1"}"""));

        result.Succeeded.ShouldBeTrue();
        result.Output!.Value.GetProperty("subject").GetString().ShouldBe("Where is my order?");
        harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem().Path.ShouldBe("api/acme-retail/helpdesk/tickets/ticket-1");
    }

    [Fact]
    public async Task Write_low_tools_are_executed_through_the_helpdesk_connector()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"Triaging","priority":"High","tags":["billing"],"notes":["Checked order."],"replies":[]}"""));

        var note = await harness.Executor.ExecuteAsync("helpdesk.add_internal_note",
            Args("""{"ticket_id":"ticket-1","note":"Checked order."}"""));
        var noteConnector = harness.Factory.LastConnector!;
        var update = await harness.Executor.ExecuteAsync("helpdesk.update_ticket",
            Args("""{"ticket_id":"ticket-1","status":"Triaging","priority":"High","add_tags":["billing"]}"""));
        var updateConnector = harness.Factory.LastConnector!;

        note.Succeeded.ShouldBeTrue();
        note.Risk.ShouldBe(ToolRiskLevels.WriteLow);
        update.Succeeded.ShouldBeTrue();
        update.Risk.ShouldBe(ToolRiskLevels.WriteLow);
        update.Output!.Value.GetProperty("status").GetString().ShouldBe("Triaging");
        harness.Factory.Calls.Count.ShouldBe(2);
        noteConnector.Disposed.ShouldBeTrue();
        updateConnector.Disposed.ShouldBeTrue();
        var noteRequest = noteConnector.Requests.ShouldHaveSingleItem();
        noteRequest.Method.ShouldBe(HttpMethod.Post);
        noteRequest.Path.ShouldBe("api/acme-retail/helpdesk/tickets/ticket-1/notes");
        using (var body = JsonDocument.Parse(noteRequest.Body!)) body.RootElement.GetProperty("body").GetString().ShouldBe("Checked order.");
        var updateRequest = updateConnector.Requests.ShouldHaveSingleItem();
        updateRequest.Method.ShouldBe(HttpMethod.Put);
        updateRequest.Path.ShouldBe("api/acme-retail/helpdesk/tickets/ticket-1");
        using (var body = JsonDocument.Parse(updateRequest.Body!))
        {
            body.RootElement.GetProperty("status").GetString().ShouldBe("Triaging");
            body.RootElement.GetProperty("priority").GetString().ShouldBe("High");
            body.RootElement.GetProperty("addTags").EnumerateArray().Select(item => item.GetString()).ShouldBe(["billing"]);
        }
    }

    [Theory]
    [InlineData("helpdesk.add_reply")]
    [InlineData("email.send")]
    [InlineData("billing.issue_refund")]
    [InlineData("billing.apply_credit")]
    [InlineData("billing.cancel_subscription")]
    public async Task Write_medium_and_high_tools_return_not_enabled_yet_before_validation_or_lookup(string toolName)
    {
        await using var harness = await Harness.CreateAsync(hasTenant: false, seedTenant: false);

        var result = await harness.Executor.ExecuteAsync(toolName, Args("""{"unexpected":true}"""));

        result.Status.ShouldBe(ToolExecutionStatuses.NotEnabledYet);
        result.ErrorCode.ShouldBe(ToolErrorCodes.NotEnabledYet);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("M4");
        result.Output.ShouldBeNull();
        new[] { ToolRiskLevels.WriteMedium, ToolRiskLevels.WriteHigh }.ShouldContain(result.Risk);
        harness.Factory.Calls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("crm.delete_customer")]
    [InlineData("KB.SEARCH")]
    public async Task Unregistered_tools_are_rejected(string toolName)
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);

        var result = await harness.Executor.ExecuteAsync(toolName, Args("{}"));

        result.Status.ShouldBe(ToolExecutionStatuses.UnknownTool);
        result.ErrorCode.ShouldBe(ToolErrorCodes.UnknownTool);
        result.Risk.ShouldBe(ToolRiskLevels.Unknown);
        result.Tool.ShouldBe(toolName);
        harness.Factory.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Blank_tool_name_is_rejected()
    {
        await using var harness = await Harness.CreateAsync();

        var result = await harness.Executor.ExecuteAsync("   ", Args("{}"));

        result.Status.ShouldBe(ToolExecutionStatuses.UnknownTool);
        result.ErrorCode.ShouldBe(ToolErrorCodes.UnknownTool);
    }

    [Theory]
    [InlineData("crm.find_customer", """{"email":"not-an-email"}""")]
    [InlineData("billing.get_orders", """{"customer_id":"cust-1","limit":11}""")]
    [InlineData("billing.get_subscription", """{"customer_id":""}""")]
    [InlineData("helpdesk.get_ticket", """{"ticket_id":"ticket-1","extra":true}""")]
    [InlineData("kb.search", """{"query":"refund","top_k":6}""")]
    [InlineData("kb.search", """{"query":"   "}""")]
    [InlineData("helpdesk.add_internal_note", """{"ticket_id":"ticket-1"}""")]
    [InlineData("helpdesk.update_ticket", """{"ticket_id":"ticket-1","add_tags":[""]}""")]
    public async Task Invalid_arguments_are_rejected_before_tenant_or_connector_lookup(string toolName, string json)
    {
        await using var harness = await Harness.CreateAsync(hasTenant: false, seedTenant: false);

        var result = await harness.Executor.ExecuteAsync(toolName, Args(json));

        result.Status.ShouldBe(ToolExecutionStatuses.InvalidArguments);
        result.ErrorCode.ShouldBe(ToolErrorCodes.InvalidArguments);
        result.Error.ShouldNotBeNullOrWhiteSpace();
        result.Output.ShouldBeNull();
        harness.Factory.Calls.ShouldBeEmpty();
        harness.KnowledgeBase.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Undefined_tool_arguments_are_rejected_as_invalid()
    {
        await using var harness = await Harness.CreateAsync(hasTenant: false, seedTenant: false);

        var result = await harness.Executor.ExecuteAsync("crm.find_customer", default);

        result.Status.ShouldBe(ToolExecutionStatuses.InvalidArguments);
        result.ErrorCode.ShouldBe(ToolErrorCodes.InvalidArguments);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("must be provided");
    }

    [Fact]
    public async Task Missing_tenant_context_returns_tenant_required_without_calling_connectors_or_kb()
    {
        await using var harness = await Harness.CreateAsync(hasTenant: false, seedTenant: false, connectors: [Connector("crm")]);

        var connectorResult = await harness.Executor.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""));
        var noteResult = await harness.Executor.ExecuteAsync("helpdesk.add_internal_note", Args("""{"ticket_id":"ticket-1","note":"Checked."}"""));
        var kbResult = await harness.Executor.ExecuteAsync("kb.search", Args("""{"query":"refund"}"""));

        connectorResult.Status.ShouldBe(ToolExecutionStatuses.Error);
        connectorResult.ErrorCode.ShouldBe(ToolErrorCodes.TenantRequired);
        noteResult.ErrorCode.ShouldBe(ToolErrorCodes.TenantRequired);
        kbResult.ErrorCode.ShouldBe(ToolErrorCodes.TenantRequired);
        harness.Factory.Calls.ShouldBeEmpty();
        harness.KnowledgeBase.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Unknown_tenant_row_returns_tenant_required_without_connector_lookup()
    {
        await using var harness = await Harness.CreateAsync(hasTenant: true, tenantId: TenantId, seedTenant: false, connectors: [Connector("crm")]);

        var result = await harness.Executor.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""));

        result.Status.ShouldBe(ToolExecutionStatuses.Error);
        result.ErrorCode.ShouldBe(ToolErrorCodes.TenantRequired);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("not valid");
        harness.Factory.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Missing_disabled_invalid_or_foreign_connectors_return_not_configured()
    {
        var args = Args("""{"email":"alice@example.test"}""");

        await using (var missing = await Harness.CreateAsync())
        {
            var result = await missing.Executor.ExecuteAsync("crm.find_customer", args);
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            result.ErrorCode.ShouldBe(ToolErrorCodes.NotConfigured);
            missing.Factory.Calls.ShouldBeEmpty();
        }

        await using (var disabled = await Harness.CreateAsync(connectors: [Connector("crm", enabled: false)]))
        {
            var result = await disabled.Executor.ExecuteAsync("crm.find_customer", args);
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            disabled.Factory.Calls.ShouldBeEmpty();
        }

        await using (var invalidUrl = await Harness.CreateAsync(connectors: [Connector("crm", baseUrl: "not-a-url")]))
        {
            var result = await invalidUrl.Executor.ExecuteAsync("crm.find_customer", args);
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            invalidUrl.Factory.Calls.ShouldBeEmpty();
        }

        await using (var nonHttpUrl = await Harness.CreateAsync(connectors: [Connector("crm", baseUrl: "ftp://crm.example.test")]))
        {
            var result = await nonHttpUrl.Executor.ExecuteAsync("crm.find_customer", args);
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            nonHttpUrl.Factory.Calls.ShouldBeEmpty();
        }

        await using (var userInfoUrl = await Harness.CreateAsync(connectors: [Connector("crm", baseUrl: "https://synthetic-user:synthetic-pass@crm.example.test")]))
        {
            var result = await userInfoUrl.Executor.ExecuteAsync("crm.find_customer", args);
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            userInfoUrl.Factory.Calls.ShouldBeEmpty();
        }

        await using (var foreign = await Harness.CreateAsync(hasTenant: true, tenantId: OtherTenantId, seedTenant: true, connectors: [Connector("crm", tenantId: TenantId)]))
        {
            var result = await foreign.Executor.ExecuteAsync("crm.find_customer", args);
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            foreign.Factory.Calls.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Connector_failures_are_mapped_to_safe_errors_and_connectors_are_disposed()
    {
        var args = Args("""{"email":"alice@example.test"}""");

        await using (var httpError = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            httpError.Factory.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var result = await httpError.Executor.ExecuteAsync("crm.find_customer", args);
            result.Status.ShouldBe(ToolExecutionStatuses.Error);
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorError);
            result.Error.ShouldBe("Connector returned HTTP 503.");
            httpError.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var networkError = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            networkError.Factory.Responder = (_, _) => throw new HttpRequestException("unreachable");
            var result = await networkError.Executor.ExecuteAsync("crm.find_customer", args);
            result.Status.ShouldBe(ToolExecutionStatuses.Error);
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            result.Error.ShouldBe("Connector call failed.");
            networkError.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var timeout = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            timeout.Factory.Responder = (_, _) => throw new TimeoutException("slow");
            var result = await timeout.Executor.ExecuteAsync("crm.find_customer", args);
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            timeout.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var internalTimeout = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            internalTimeout.Factory.Responder = (_, _) => throw new OperationCanceledException();
            var result = await internalTimeout.Executor.ExecuteAsync("crm.find_customer", args);
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            internalTimeout.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var invalidJson = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            invalidJson.Factory.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("not-json", Encoding.UTF8, "application/json")
            });
            var result = await invalidJson.Executor.ExecuteAsync("crm.find_customer", args);
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            invalidJson.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var factoryFailure = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            factoryFailure.Factory.CreateException = new TimeoutException("factory timeout");
            var result = await factoryFailure.Executor.ExecuteAsync("crm.find_customer", args);
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            factoryFailure.Factory.LastConnector.ShouldBeNull();
        }
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated_after_disposing_the_connector()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);
        using var cancellation = new CancellationTokenSource();
        harness.Factory.Responder = (_, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        };

        await Should.ThrowAsync<OperationCanceledException>(() => harness.Executor.ExecuteAsync(
            "crm.find_customer", Args("""{"email":"alice@example.test"}"""), cancellation.Token));

        harness.Factory.LastConnector!.Disposed.ShouldBeTrue();
    }

    [Fact]
    public async Task Knowledge_base_search_uses_the_tenant_scoped_service_and_enforces_top_k()
    {
        await using var harness = await Harness.CreateAsync();
        var hitId = Guid.NewGuid();
        harness.KnowledgeBase.Result =
        [
            new KnowledgeBaseHit(hitId, "Refund policy", "How to handle a refund.", ["billing", "refunds"], DateTimeOffset.Parse("2026-12-22T10:00:00Z"))
        ];

        var defaultResult = await harness.Executor.ExecuteAsync("kb.search", Args("""{"query":"refund policy"}"""));
        var limitedResult = await harness.Executor.ExecuteAsync("kb.search", Args("""{"query":"refund policy","top_k":2}"""));

        defaultResult.Succeeded.ShouldBeTrue();
        defaultResult.Risk.ShouldBe(ToolRiskLevels.Read);
        defaultResult.Output!.Value.GetArrayLength().ShouldBe(1);
        defaultResult.Output!.Value[0].GetProperty("id").GetGuid().ShouldBe(hitId);
        defaultResult.Output!.Value[0].GetProperty("title").GetString().ShouldBe("Refund policy");
        limitedResult.Succeeded.ShouldBeTrue();
        harness.KnowledgeBase.Calls.Count.ShouldBe(2);
        harness.KnowledgeBase.Calls[0].ShouldBe(("refund policy", 5));
        harness.KnowledgeBase.Calls[1].ShouldBe(("refund policy", 2));

        harness.KnowledgeBase.Exception = new ArgumentOutOfRangeException("topK", "Top-k is out of range.");
        var invalid = await harness.Executor.ExecuteAsync("kb.search", Args("""{"query":"refund"}"""));
        invalid.Status.ShouldBe(ToolExecutionStatuses.InvalidArguments);
        invalid.ErrorCode.ShouldBe(ToolErrorCodes.InvalidArguments);
    }

    [Fact]
    public async Task Connector_configuration_is_forwarded_to_the_factory()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")], allowPrivateNetworks: true);
        harness.Factory.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        _ = await harness.Executor.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""));

        harness.Factory.Calls.ShouldHaveSingleItem().AllowPrivateNetworks.ShouldBeTrue();
    }

    [Fact]
    public void AddTriagentTools_registers_scoped_tool_services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ITenantContext>(new MutableTenantContext(TenantId));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<IConnectorFactory>(new FakeConnectorFactory());
        services.AddDbContext<TriagentDbContext>(options => options.UseInMemoryDatabase("tools-di"));
        services.RemoveAll<TriagentDbContext>();
        services.AddScoped<TriagentDbContext>(provider => new ToolTestDbContext(
            provider.GetRequiredService<DbContextOptions<TriagentDbContext>>(),
            provider.GetRequiredService<ITenantContext>()));
        services.AddTriagentTools();
        using (var provider = services.BuildServiceProvider())
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IToolExecutor>().ShouldBeOfType<ToolExecutor>();
            scope.ServiceProvider.GetRequiredService<IKnowledgeBaseSearch>().ShouldBeOfType<PostgresKnowledgeBaseSearch>();
        }

        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IToolExecutor) && descriptor.Lifetime == ServiceLifetime.Scoped);
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IKnowledgeBaseSearch) && descriptor.Lifetime == ServiceLifetime.Scoped);
    }

    private static JsonElement Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static Connector Connector(string kind, bool enabled = true, string? baseUrl = null, Guid? tenantId = null) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId ?? TenantId,
        Kind = kind,
        Name = $"Demo {kind}",
        BaseUrl = baseUrl ?? $"https://{kind}.example.test",
        AuthType = "none",
        IsEnabled = enabled
    };

    private sealed class Harness : IAsyncDisposable
    {
        private Harness(TriagentDbContext db, MutableTenantContext tenantContext, FakeConnectorFactory factory,
            FakeKnowledgeBaseSearch knowledgeBase, ToolExecutor executor)
        {
            Db = db;
            TenantContext = tenantContext;
            Factory = factory;
            KnowledgeBase = knowledgeBase;
            Executor = executor;
        }

        public TriagentDbContext Db { get; }
        public MutableTenantContext TenantContext { get; }
        public FakeConnectorFactory Factory { get; }
        public FakeKnowledgeBaseSearch KnowledgeBase { get; }
        public ToolExecutor Executor { get; }

        public static async Task<Harness> CreateAsync(
            bool hasTenant = true,
            Guid? tenantId = null,
            bool seedTenant = true,
            Connector[]? connectors = null,
            bool allowPrivateNetworks = false)
        {
            var resolvedTenantId = hasTenant ? tenantId ?? TenantId : (Guid?)null;
            var tenantContext = new MutableTenantContext(resolvedTenantId);
            var options = new DbContextOptionsBuilder<TriagentDbContext>()
                .UseInMemoryDatabase($"tools-{Guid.NewGuid():N}")
                .Options;
            var db = new ToolTestDbContext(options, tenantContext);
            if (seedTenant)
            {
                db.Tenants.Add(new Tenant
                {
                    Id = resolvedTenantId ?? tenantId ?? TenantId,
                    Name = "Acme Retail",
                    Slug = "acme-retail",
                    Settings = JsonDocument.Parse("{}")
                });
            }
            foreach (var connector in connectors ?? []) db.Connectors.Add(connector);
            await db.SaveChangesAsync();

            var factory = new FakeConnectorFactory();
            var knowledgeBase = new FakeKnowledgeBaseSearch();
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Connectors:AllowPrivateNetworks"] = allowPrivateNetworks ? "true" : "false"
                })
                .Build();
            var executor = new ToolExecutor(db, factory, knowledgeBase, configuration, tenantContext, NullLogger<ToolExecutor>.Instance);
            return new Harness(db, tenantContext, factory, knowledgeBase, executor);
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class MutableTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; set; } = tenantId;
    }

    private sealed class FakeKnowledgeBaseSearch : IKnowledgeBaseSearch
    {
        public List<(string Query, int TopK)> Calls { get; } = [];
        public IReadOnlyList<KnowledgeBaseHit> Result { get; set; } = [];
        public Exception? Exception { get; set; }

        public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default)
        {
            Calls.Add((query, topK));
            if (Exception is not null) throw Exception;
            return Task.FromResult(Result);
        }
    }

    private sealed record FactoryCall(string Name, Uri BaseAddress, TimeSpan Timeout, bool AllowPrivateNetworks, int MaxRetries);

    private sealed record RecordedConnectorRequest(
        HttpMethod Method,
        string Path,
        string? Body,
        string? ContentType,
        IReadOnlyDictionary<string, string>? Headers);

    private sealed class FakeConnectorFactory : IConnectorFactory
    {
        public List<FactoryCall> Calls { get; } = [];
        public StubConnector? LastConnector { get; private set; }
        public Exception? CreateException { get; set; }
        public Func<ConnectorRequest, CancellationToken, Task<HttpResponseMessage>> Responder { get; set; } =
            (_, _) => throw new InvalidOperationException("No responder configured.");

        public IConnector Create(string name) => throw new NotSupportedException();

        public IConnector Create(string name, Uri baseAddress, TimeSpan timeout, bool allowPrivateNetworks = false, int maxRetries = 0)
        {
            Calls.Add(new FactoryCall(name, baseAddress, timeout, allowPrivateNetworks, maxRetries));
            if (CreateException is not null) throw CreateException;
            LastConnector = new StubConnector(name, this);
            return LastConnector;
        }
    }

    private sealed class StubConnector(string name, FakeConnectorFactory factory) : IConnector
    {
        public string Name => name;
        public bool Disposed { get; private set; }
        public List<RecordedConnectorRequest> Requests { get; } = [];

        public Task<HttpResponseMessage> SendAsync(ConnectorRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(new RecordedConnectorRequest(
                request.Method,
                request.RelativePath,
                request.Content.IsEmpty ? null : Encoding.UTF8.GetString(request.Content.Span),
                request.ContentType,
                request.Headers));
            return factory.Responder(request, cancellationToken);
        }

        public void Dispose() => Disposed = true;
    }
}
