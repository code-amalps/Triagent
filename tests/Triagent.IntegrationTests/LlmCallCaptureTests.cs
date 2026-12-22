using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Application.Llm;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class LlmCallCaptureTests
{
    [Fact]
    public async Task Llm_calls_record_every_attempt_with_prompt_version_cost_redaction_and_tenant_scope()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_llm_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var tenantContext = new MutableTenantContext();
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(connectionString)
            .AddInterceptors(new TenantSaveChangesInterceptor(tenantContext))
            .Options;
        await using var db = new TriagentDbContext(options, tenantContext);
        await db.Database.MigrateAsync();

        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, name, slug, settings) VALUES ({tenantA}, 'Tenant A', 'llm-a', '{{}}'::jsonb), ({tenantB}, 'Tenant B', 'llm-b', '{{}}'::jsonb)");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tickets (id, tenant_id, source, subject, body, customer_email, status) VALUES ({ticketId}, {tenantA}, 'manual', 'Where is my order?', 'Where is my order?', 'alice@example.test', 'New')");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO executions (id, tenant_id, ticket_id, agent_version, agent_config_snapshot, status, outcome, correlation_id, prompt_tokens, completion_tokens, cost_usd) VALUES ({executionId}, {tenantA}, {ticketId}, 1, '{{}}'::jsonb, 'Running', 'None', 'corr-a', 0, 0, 0)");

        var client = new ScriptedMockLlmClient();
        var storeFalseOptions = new LlmOptions
        {
            Provider = LlmProviders.ScriptedMock,
            StorePrompts = false,
            Pricing = new Dictionary<string, LlmModelPrice>(StringComparer.OrdinalIgnoreCase)
            {
                ["gpt-test"] = new() { InputPerMillionUsd = 1m, OutputPerMillionUsd = 2m }
            }
        };
        var service = new StructuredLlmService(
            client,
            new LlmCallRecorder(db),
            new LlmPriceTable(storeFalseOptions),
            storeFalseOptions,
            TimeProvider.System,
            NullLogger<StructuredLlmService>.Instance);
        client.Enqueue(InvalidClassificationJson, 1000, 500, "gpt-test");
        client.Enqueue(ValidClassificationJson, 1200, 600, "gpt-test");

        tenantContext.TenantId = tenantA;
        var repairResult = await service.CompleteAsync<LlmClassification>(
            ClassificationRequest(tenantA, executionId, "Where is my order?"));

        repairResult.Success.ShouldBeTrue();
        repairResult.Calls.Count.ShouldBe(2);
        repairResult.Calls[0].Status.ShouldBe(LlmCallStatuses.InvalidOutput);
        repairResult.Calls[1].Status.ShouldBe(LlmCallStatuses.Ok);

        tenantContext.TenantId = tenantA;
        var rows = await db.LlmCalls.AsNoTracking()
            .Where(call => call.ExecutionId == executionId)
            .OrderBy(call => call.Id)
            .ToListAsync();
        rows.Count.ShouldBe(2);
        rows[0].TenantId.ShouldBe(tenantA);
        rows[0].ExecutionId.ShouldBe(executionId);
        rows[0].StepId.ShouldBeNull();
        rows[0].Purpose.ShouldBe(LlmPurposes.Classify);
        rows[0].Provider.ShouldBe(LlmProviders.ScriptedMock);
        rows[0].Model.ShouldBe("gpt-test");
        rows[0].PromptVersion.ShouldBe(LlmPromptVersions.ClassifyV1);
        rows[0].PromptTokens.ShouldBe(1000);
        rows[0].CompletionTokens.ShouldBe(500);
        rows[0].CostUsd.ShouldBe(0.002m);
        rows[0].Status.ShouldBe(LlmCallStatuses.InvalidOutput);
        rows[0].PromptRedactedHash.Length.ShouldBe(64);
        rows[0].PromptText.ShouldBeNull();
        rows[0].ResponseText.ShouldBeNull();
        rows[1].Status.ShouldBe(LlmCallStatuses.Ok);
        rows[1].PromptTokens.ShouldBe(1200);
        rows[1].CompletionTokens.ShouldBe(600);
        rows[1].CostUsd.ShouldBe(0.0024m);
        rows[1].PromptVersion.ShouldBe(LlmPromptVersions.ClassifyV1);
        rows[1].PromptRedactedHash.Length.ShouldBe(64);
        rows[1].PromptRedactedHash.ShouldNotBe(rows[0].PromptRedactedHash);
        rows[1].PromptText.ShouldBeNull();
        rows[1].ResponseText.ShouldBeNull();
        rows[1].CreatedAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));

        var storeTrueOptions = new LlmOptions
        {
            Provider = LlmProviders.ScriptedMock,
            StorePrompts = true,
            Pricing = new Dictionary<string, LlmModelPrice>(StringComparer.OrdinalIgnoreCase)
            {
                ["gpt-test"] = new() { InputPerMillionUsd = 1m, OutputPerMillionUsd = 2m }
            }
        };
        var redactingService = new StructuredLlmService(
            client,
            new LlmCallRecorder(db),
            new LlmPriceTable(storeTrueOptions),
            storeTrueOptions,
            TimeProvider.System,
            NullLogger<StructuredLlmService>.Instance);
        const string redactedResponse = """{"category":"order_status","priority":"normal","sentiment":"neutral","language":"en","confidence":0.9,"summary":"Contact bob@example.test about the order","needs_human_reason":null}""";
        client.Enqueue(redactedResponse, 100, 50, "gpt-test");

        tenantContext.TenantId = tenantA;
        var storedResult = await redactingService.CompleteAsync<LlmClassification>(ClassificationRequest(
            tenantA,
            executionId,
            "Contact alice@example.test or call 555-123-4567. Where is my order?"));

        storedResult.Success.ShouldBeTrue();
        var storedRows = await db.LlmCalls.AsNoTracking()
            .Where(call => call.ExecutionId == executionId)
            .OrderBy(call => call.Id)
            .ToListAsync();
        storedRows.Count.ShouldBe(3);
        var stored = storedRows[2];
        var promptText = stored.PromptText;
        promptText.ShouldNotBeNull();
        promptText.ShouldContain("<email>");
        promptText.ShouldContain("<phone>");
        promptText.ShouldNotContain("alice@example.test");
        promptText.ShouldNotContain("555-123-4567");
        var responseText = stored.ResponseText;
        responseText.ShouldNotBeNull();
        responseText.ShouldContain("<email>");
        responseText.ShouldNotContain("bob@example.test");
        stored.PromptRedactedHash.ShouldBe(LlmPromptRedactor.Hash(promptText));
        stored.CostUsd.ShouldBe(0.0002m);
        stored.Status.ShouldBe(LlmCallStatuses.Ok);

        tenantContext.TenantId = tenantB;
        (await db.LlmCalls.AsNoTracking().CountAsync()).ShouldBe(0);

        var mismatchOptions = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(connectionString)
            .AddInterceptors(new TenantSaveChangesInterceptor(new MutableTenantContext(tenantB)))
            .Options;
        await using var mismatchDb = new TriagentDbContext(mismatchOptions);
        var mismatchRecorder = new LlmCallRecorder(mismatchDb);
        var mismatchRecord = new LlmCallRecord(
            Guid.CreateVersion7(),
            tenantA,
            executionId,
            null,
            LlmPurposes.Classify,
            LlmProviders.ScriptedMock,
            "gpt-test",
            LlmPromptVersions.ClassifyV1,
            1,
            1,
            0m,
            0,
            LlmCallStatuses.Ok,
            new string('a', 64),
            null,
            null,
            true,
            DateTimeOffset.UtcNow);
        var mismatch = await Should.ThrowAsync<InvalidOperationException>(
            () => mismatchRecorder.RecordAsync(mismatchRecord));
        mismatch.Message.ShouldContain("does not match the current tenant scope");

        tenantContext.TenantId = tenantA;
        (await db.LlmCalls.AsNoTracking().CountAsync(call => call.ExecutionId == executionId)).ShouldBe(3);
    }

    private const string ValidClassificationJson = """{"category":"order_status","priority":"normal","sentiment":"neutral","language":"en","confidence":0.9,"summary":"Where is my order?","needs_human_reason":null}""";
    private const string InvalidClassificationJson = """{"category":"not_a_category","priority":"normal","sentiment":"neutral","language":"en","confidence":0.9,"summary":"Bad category","needs_human_reason":null}""";

    private static LlmStructuredRequest ClassificationRequest(Guid tenantId, Guid executionId, string userContent) =>
        new(
            tenantId,
            executionId,
            null,
            "corr-a",
            1,
            LlmPurposes.Classify,
            LlmPromptVersions.ClassifyV1,
            "ticket-1",
            "gpt-test",
            "You are a support agent.",
            [new LlmMessage("user", userContent)],
            0.1,
            400,
            LlmOutputSchemas.Classification);

    private sealed class MutableTenantContext(Guid? tenantId = null) : ITenantContext
    {
        public Guid? TenantId { get; set; } = tenantId;
    }
}
