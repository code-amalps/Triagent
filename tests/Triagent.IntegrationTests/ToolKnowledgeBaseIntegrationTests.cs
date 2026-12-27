using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Application.Connectors;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class ToolKnowledgeBaseIntegrationTests
{
    [Fact]
    public async Task Kb_search_tool_is_tenant_scoped_ranked_and_limited_to_top_k()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_tool_kb_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantContext = new MutableTenantContext();
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .AddInterceptors(new TenantSaveChangesInterceptor(tenantContext))
            .Options;
        await using var db = new TriagentDbContext(options, tenantContext);
        await db.Database.MigrateAsync();

        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, name, slug, settings) VALUES ({tenantA}, 'Tenant A', 'kb-a', '{{}}'::jsonb), ({tenantB}, 'Tenant B', 'kb-b', '{{}}'::jsonb)");
        var now = DateTimeOffset.UtcNow;
        var titleMatchId = Guid.NewGuid();
        var bodyMatchId = Guid.NewGuid();
        var unrelatedId = Guid.NewGuid();
        var tenantBArticleId = Guid.NewGuid();

        tenantContext.TenantId = tenantA;
        db.KbArticles.AddRange(
            new KbArticle
            {
                Id = titleMatchId, Title = "Refund policy",
                Body = "How to handle a refund request.", Tags = ["billing"], UpdatedAt = now
            },
            new KbArticle
            {
                Id = bodyMatchId, Title = "Billing FAQ",
                Body = "Refund timing and refund eligibility.", Tags = ["billing"], UpdatedAt = now
            },
            new KbArticle
            {
                Id = unrelatedId, Title = "Password reset",
                Body = "Reset a forgotten password.", Tags = ["account"], UpdatedAt = now
            });
        await db.SaveChangesAsync();

        tenantContext.TenantId = tenantB;
        db.KbArticles.Add(new KbArticle
        {
            Id = tenantBArticleId, Title = "Refund policy",
            Body = "Refund for tenant B only.", Tags = ["billing"], UpdatedAt = now
        });
        await db.SaveChangesAsync();

        var gateway = new ToolGateway(
            db,
            new UnusedConnectorFactory(),
            new PostgresKnowledgeBaseSearch(db),
            new ConfigurationBuilder().Build(),
            tenantContext,
            new AuditLogService(db),
            NullLogger<ToolGateway>.Instance);

        tenantContext.TenantId = tenantA;
        var limited = await gateway.ExecuteAsync("kb.search", Args("""{"query":"refund","top_k":2}"""), Context());
        limited.Succeeded.ShouldBeTrue();
        var limitedHits = limited.Output!.Value.EnumerateArray().ToArray();
        limitedHits.Length.ShouldBe(2);
        limitedHits.Select(hit => hit.GetProperty("id").GetGuid()).ShouldNotContain(tenantBArticleId);
        limitedHits.Select(hit => hit.GetProperty("id").GetGuid()).ShouldNotContain(unrelatedId);
        limitedHits[0].GetProperty("id").GetGuid().ShouldBe(titleMatchId);
        limitedHits.Select(hit => hit.GetProperty("id").GetGuid()).ShouldBe([titleMatchId, bodyMatchId]);
        limitedHits[0].GetProperty("title").GetString().ShouldBe("Refund policy");
        limitedHits[0].GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()).ShouldBe(["billing"]);

        var defaultTopK = await gateway.ExecuteAsync("kb.search", Args("""{"query":"refund"}"""), Context());
        defaultTopK.Succeeded.ShouldBeTrue();
        defaultTopK.Output!.Value.EnumerateArray().Select(hit => hit.GetProperty("id").GetGuid())
            .ShouldBe([titleMatchId, bodyMatchId]);

        tenantContext.TenantId = tenantB;
        var otherTenant = await gateway.ExecuteAsync("kb.search", Args("""{"query":"refund","top_k":5}"""), Context());
        otherTenant.Succeeded.ShouldBeTrue();
        var otherHits = otherTenant.Output!.Value.EnumerateArray().ToArray();
        otherHits.ShouldHaveSingleItem().GetProperty("id").GetGuid().ShouldBe(tenantBArticleId);
    }

    private static JsonElement Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static ToolInvocationContext Context() => new()
    {
        CorrelationId = "corr-kb-integration",
        Phase = "test",
        Policy = new PolicyContext { AllowedTools = ["kb.search"] }
    };

    private sealed class MutableTenantContext(Guid? tenantId = null) : ITenantContext
    {
        public Guid? TenantId { get; set; } = tenantId;
    }

    private sealed class UnusedConnectorFactory : IConnectorFactory
    {
        public IConnector Create(string name) => throw new NotSupportedException();
        public IConnector Create(string name, Uri baseAddress, TimeSpan timeout, bool allowPrivateNetworks = false, int maxRetries = 0) => throw new NotSupportedException();
    }
}
