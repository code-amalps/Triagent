using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Application.Connectors;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Resilience;
using Triagent.MockSystems;
using Xunit;
using PersistenceTicket = Triagent.Infrastructure.Persistence.Ticket;

namespace Triagent.IntegrationTests.Reliability;

/// <summary>
/// M5-S03 resilience proof using simulated faults posted to MockSystems /admin/faults and the real connector
/// stack: retries/backoff then circuit breaker open across factory-created connectors, cooldown recovery, and
/// a real orchestrator/gateway run that escalates with partial state while MockSystems is unavailable.
/// </summary>
public sealed class ResilienceFaultTests(ReliabilityFixture fixture) : IClassFixture<ReliabilityFixture>
{
    private const string TenantSlug = "acme-retail";

    [Fact]
    public async Task Admin_faults_outage_drives_connector_retries_circuit_breaker_and_cooldown_recovery()
    {
        fixture.Mock.State.Reset();
        using var admin = new HttpClient { BaseAddress = fixture.Mock.BaseAddress };
        try
        {
            (await admin.PostAsJsonAsync("/admin/faults", new { latencyMs = 0, errorRate = 0.0, outage = true }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            fixture.Mock.State.Faults.Outage.ShouldBeTrue();

            var time = new ReliabilityTimeProvider(ReliabilityFixture.BaseTime);
            var logger = new ListLogger<ConnectorClientFactory>();
            var factory = new ConnectorClientFactory(
                [],
                new ConnectorAddressGuard(new SystemConnectorDnsResolver()),
                time,
                new ResilienceOptions
                {
                    ConnectorCircuitBreakerFailureThreshold = 2,
                    ConnectorCircuitBreakerBreakSeconds = 30,
                    ConnectorRetryBaseDelayMs = 1
                },
                logger);

            (await ReadCustomersAsync(factory, fixture.Mock.BaseAddress)).ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await ReadCustomersAsync(factory, fixture.Mock.BaseAddress)).ShouldBe(HttpStatusCode.ServiceUnavailable);
            logger.Entries.ShouldContain(entry => entry.Message.Contains("opened after 2 consecutive transient failures"));

            var open = await Should.ThrowAsync<HttpRequestException>(
                async () => await ReadCustomersAsync(factory, fixture.Mock.BaseAddress));
            open.Message.ShouldContain("circuit breaker is open");

            (await admin.PostAsJsonAsync("/admin/faults", new { latencyMs = 0, errorRate = 0.0, outage = false }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            fixture.Mock.State.Faults.Outage.ShouldBeFalse();

            time.Advance(TimeSpan.FromSeconds(30));
            (await ReadCustomersAsync(factory, fixture.Mock.BaseAddress)).ShouldBe(HttpStatusCode.OK);
            logger.Entries.ShouldContain(entry => entry.Message.Contains("closed after a successful call"));
        }
        finally
        {
            fixture.Mock.State.Reset();
        }
    }

    [Fact]
    public async Task Connector_outage_escalates_real_execution_and_records_partial_state()
    {
        fixture.Mock.State.Reset();
        using var admin = new HttpClient { BaseAddress = fixture.Mock.BaseAddress };
        try
        {
            (await admin.PostAsJsonAsync("/admin/faults", new { latencyMs = 0, errorRate = 0.0, outage = true }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);

            await using var harness = new ReliabilityGatewayHarness(fixture);
            await harness.ResetAsync();
            await SeedOrchestratorPrerequisitesAsync(harness.Db);
            var mockTicket = fixture.Mock.State.ImportTicket(TenantSlug, "res-" + Guid.NewGuid().ToString("N")[..10],
                "ana.patel0@example.test", "Where is my order?")!;
            var ticket = new PersistenceTicket
            {
                Id = Guid.CreateVersion7(), TenantId = ReliabilityFixture.MockTenantId, ExternalId = mockTicket.Id,
                Source = "manual", Subject = "Where is my order?", Body = "Please tell me where my order is.",
                CustomerEmail = "ana.patel0@example.test", Status = "New",
                CreatedAt = harness.Time.GetUtcNow(), UpdatedAt = harness.Time.GetUtcNow()
            };
            harness.Db.Tickets.Add(ticket);
            await harness.Db.SaveChangesAsync();

            var scripted = new ScriptedMockLlmClient();
            scripted.Enqueue(ClassificationJson(), 100, 40, "scripted-mock");
            var llmOptions = new LlmOptions { Provider = scripted.Provider };
            var structured = new StructuredLlmService(scripted, new LlmCallRecorder(harness.Db), new LlmPriceTable(llmOptions),
                llmOptions, harness.Time, NullLogger<StructuredLlmService>.Instance);
            var orchestrator = new ExecutionOrchestrator(harness.Db, harness.TenantContext, structured, new EmptyKnowledgeBaseSearch(),
                harness.Gateway, harness.Audit, new OrchestrationOptions(), harness.Time, NullLogger<ExecutionOrchestrator>.Instance,
                NoOpExecutionEventPublisher.Instance);

            var result = await orchestrator.StartAsync(ticket.Id, "corr-resilience-connector-outage");

            result.Status.ShouldBe(ExecutionStatuses.Failed);
            result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
            result.Error.ShouldBe("tool_connector_error");
            var steps = await harness.Db.ExecutionSteps.Where(row => row.ExecutionId == result.ExecutionId).OrderBy(row => row.Seq).ToListAsync();
            steps.ShouldAllBe(step => step.Status != ExecutionStepStatuses.Pending);
            steps[0].Kind.ShouldBe(ExecutionStepKinds.Classify);
            steps[0].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
            steps[2].Kind.ShouldBe(ExecutionStepKinds.Lookup);
            steps[2].Status.ShouldBe(ExecutionStepStatuses.Failed);
            steps[2].Error.ShouldBe("tool_connector_error");
            steps[9].Kind.ShouldBe(ExecutionStepKinds.Finalize);
            steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
            using (var finalizeOutput = JsonDocument.Parse(steps[9].Output!.RootElement.GetRawText()))
            {
                var housekeeping = finalizeOutput.RootElement.GetProperty("housekeeping").EnumerateArray().ToArray();
                housekeeping.Length.ShouldBe(2);
                housekeeping.Select(item => item.GetProperty("tool").GetString()).ShouldBe(
                    new[] { "helpdesk.add_internal_note", "helpdesk.update_ticket" });
                housekeeping.ShouldAllBe(item => item.GetProperty("status").GetString() == ToolExecutionStatuses.Error);
            }
            var execution = await harness.Db.Executions.SingleAsync(row => row.Id == result.ExecutionId);
            execution.Error.ShouldBe("tool_connector_error");
            (await harness.Db.Tickets.SingleAsync(row => row.Id == ticket.Id)).Status.ShouldBe("Escalated");
            var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
            events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == "tool_connector_error");
            scripted.Requests.Select(request => request.Purpose).ShouldBe(new[] { LlmPurposes.Classify });
            fixture.Mock.State.Tickets(TenantSlug).Single(row => row.Id == mockTicket.Id).Replies.ShouldBeEmpty();
            fixture.Mock.State.Tickets(TenantSlug).Single(row => row.Id == mockTicket.Id).Tags.ShouldBeEmpty();
            fixture.Mock.State.DuplicateSuppressed.ShouldBe(0L);

            (await admin.PostAsJsonAsync("/admin/faults", new { latencyMs = 0, errorRate = 0.0, outage = false }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            fixture.Mock.State.Faults.Outage.ShouldBeFalse();
        }
        finally
        {
            fixture.Mock.State.Reset();
        }
    }

    private static async Task<HttpStatusCode> ReadCustomersAsync(ConnectorClientFactory factory, Uri baseAddress)
    {
        using var connector = factory.Create("tool-crm", baseAddress, TimeSpan.FromSeconds(5), allowPrivateNetworks: true, maxRetries: 2);
        using var response = await connector.SendAsync(new ConnectorRequest(HttpMethod.Get, $"api/{TenantSlug}/crm/customers"));
        return response.StatusCode;
    }

    private static async Task SeedOrchestratorPrerequisitesAsync(TriagentDbContext db)
    {
        var tenantId = ReliabilityFixture.MockTenantId;
        if (!await db.Agents.AnyAsync(row => row.TenantId == tenantId && row.IsDefault && row.IsEnabled))
        {
            db.Agents.Add(new Agent
            {
                Id = Guid.CreateVersion7(), TenantId = tenantId, Name = "Reliability Triage Agent",
                Description = "Synthetic reliability agent", SystemPrompt = "You are the synthetic support triage agent.",
                Model = "scripted-mock", Temperature = 0.2m, AllowedTools = [.. ToolRegistry.PlanEligibleNames],
                IsDefault = true, IsEnabled = true, Version = 1, UpdatedAt = ReliabilityFixture.BaseTime
            });
        }
        var existingPolicies = await db.ToolPolicies.Where(row => row.TenantId == tenantId).Select(row => row.ToolName).ToListAsync();
        foreach (var tool in ToolRegistry.All.Where(tool => !existingPolicies.Contains(tool.Name)))
        {
            db.ToolPolicies.Add(new ToolPolicy
            {
                Id = Guid.CreateVersion7(), TenantId = tenantId, ToolName = tool.Name, Enabled = true, UpdatedAt = ReliabilityFixture.BaseTime
            });
        }
        await db.SaveChangesAsync();
    }

    private static string ClassificationJson() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["category"] = "order_status", ["priority"] = "normal", ["sentiment"] = "neutral", ["language"] = "en",
        ["confidence"] = 0.9, ["summary"] = "Where is my order?", ["needs_human_reason"] = null
    });

    private sealed class EmptyKnowledgeBaseSearch : IKnowledgeBaseSearch
    {
        public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<KnowledgeBaseHit>>([]);
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
