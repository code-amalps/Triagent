using System.Text.Json;
using Microsoft.AspNetCore.Identity;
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
using Triagent.Infrastructure.Seeding;
using Triagent.Infrastructure.Tools;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class KnowledgeBaseRetrievalIntegrationTests
{
    [Fact]
    public async Task Seeded_kb_retrieval_is_ranked_top_k_limited_and_tenant_scoped()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_kb_retrieval_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantScope = new JobTenantScope();
        var tenantContext = new JobTenantContext(tenantScope);
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .AddInterceptors(new TenantSaveChangesInterceptor(tenantContext))
            .Options;
        await using var db = new TriagentDbContext(options, tenantContext);
        await db.Database.MigrateAsync();
        await new DemoDataSeeder(db, tenantScope, new PasswordHasher<User>(), TimeProvider.System).SeedAsync();

        var tenants = await db.Tenants.AsNoTracking().OrderBy(tenant => tenant.Slug).ToListAsync();
        var acme = tenants.Single(tenant => tenant.Slug == "acme-retail");
        var globex = tenants.Single(tenant => tenant.Slug == "globex");
        Dictionary<string, Guid> acmeIds;
        Dictionary<string, Guid> globexIds;
        using (tenantScope.Begin(acme.Id))
            acmeIds = await db.KbArticles.AsNoTracking().ToDictionaryAsync(article => article.Title, article => article.Id);
        using (tenantScope.Begin(globex.Id))
            globexIds = await db.KbArticles.AsNoTracking().ToDictionaryAsync(article => article.Title, article => article.Id);
        acmeIds.Count.ShouldBe(20);
        globexIds.Count.ShouldBe(20);

        var search = new PostgresKnowledgeBaseSearch(db);
        var gateway = new ToolGateway(
            db,
            new UnusedConnectorFactory(),
            search,
            new ConfigurationBuilder().Build(),
            tenantContext,
            new AuditLogService(db),
            NullLogger<ToolGateway>.Instance);

        var relevanceCases = new (string Query, string ExpectedTitle)[]
        {
            ("refund", "Refund policy"),
            ("damaged item arrived broken", "Damaged item process"),
            ("shipping tracking", "Shipping times and tracking"),
            ("order delayed tracking stopped updating", "Delayed orders"),
            ("cancel subscription period end", "Cancellation terms"),
            ("password reset", "Password reset"),
            ("account lockout", "Account lockout"),
            ("second factor", "Two-factor setup"),
            ("app crash", "App crash troubleshooting"),
            ("login errors", "Login errors"),
            ("slow performance", "Slow performance"),
            ("address change", "Address change"),
            ("invoice copy", "Invoice copies"),
            ("promo code rejected", "Promo code rules"),
            ("gift card balance", "Gift cards"),
            ("contact hours", "Contact hours"),
            ("personal information", "Privacy requests"),
            ("support limitations", "Support limitations")
        };

        Guid uniqueArticleId;
        using (tenantScope.Begin(acme.Id))
        {
            foreach (var (query, expectedTitle) in relevanceCases)
            {
                var hits = await search.SearchAsync(query, 3);
                var titles = hits.Select(hit => hit.Title).ToArray();
                titles.ShouldContain(expectedTitle,
                    $"Query '{query}' should retrieve '{expectedTitle}' in the top 3, got: {string.Join(", ", titles)}");
                hits.Count.ShouldBeLessThanOrEqualTo(3);
                hits.ShouldAllBe(hit => acmeIds.ContainsValue(hit.Id));
            }

            (await search.SearchAsync("refund policy", 3))[0].Title.ShouldBe("Refund policy");
            (await search.SearchAsync("quantum flux capacitor calibration", 5)).ShouldBeEmpty();
            (await search.SearchAsync("account", 1)).Count.ShouldBe(1);
            (await search.SearchAsync("account", 3)).Count.ShouldBe(3);
            (await search.SearchAsync("account", KnowledgeBaseSearchLimits.MaxTopK)).Count.ShouldBe(20);

            await Should.ThrowAsync<ArgumentException>(() => search.SearchAsync("   ", 3));
            await Should.ThrowAsync<ArgumentOutOfRangeException>(() => search.SearchAsync("refund", 0));
            await Should.ThrowAsync<ArgumentOutOfRangeException>(() => search.SearchAsync("refund", KnowledgeBaseSearchLimits.MaxTopK + 1));
            await Should.ThrowAsync<ArgumentOutOfRangeException>(() => search.SearchAsync(new string('a', KnowledgeBaseSearchLimits.MaxQueryLength + 1), 3));

            var viaTool = await gateway.ExecuteAsync("kb.search", Args("""{"query":"password reset","top_k":2}"""), new ToolInvocationContext
            {
                CorrelationId = "corr-kb-retrieval",
                Phase = "test",
                Policy = new PolicyContext { AllowedTools = ["kb.search"] }
            });
            viaTool.Succeeded.ShouldBeTrue();
            var toolHits = viaTool.Output!.Value.EnumerateArray().ToArray();
            toolHits.Length.ShouldBe(2);
            toolHits[0].GetProperty("title").GetString().ShouldBe("Password reset");
            toolHits.Select(hit => hit.GetProperty("id").GetGuid()).ShouldAllBe(id => acmeIds.ContainsValue(id));

            uniqueArticleId = Guid.CreateVersion7();
            db.KbArticles.Add(new KbArticle
            {
                Id = uniqueArticleId,
                Title = "Zebra warranty claims",
                Body = "Unique tin whistle calibration for the alpha tenant.",
                Tags = ["zebra"],
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();

            var uniqueHit = (await search.SearchAsync("zebra tin whistle", 5)).ShouldHaveSingleItem();
            uniqueHit.Id.ShouldBe(uniqueArticleId);
            uniqueHit.Title.ShouldBe("Zebra warranty claims");
        }

        using (tenantScope.Begin(globex.Id))
        {
            var otherRefunds = await search.SearchAsync("refund", KnowledgeBaseSearchLimits.MaxTopK);
            otherRefunds.ShouldNotBeEmpty();
            otherRefunds.All(hit => globexIds.ContainsValue(hit.Id)).ShouldBeTrue();
            otherRefunds.All(hit => acmeIds.ContainsValue(hit.Id)).ShouldBeFalse();
            otherRefunds.Select(hit => hit.Id).ShouldNotContain(uniqueArticleId);
            (await search.SearchAsync("zebra tin whistle", 5)).ShouldBeEmpty();
        }
    }

    private static JsonElement Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed class JobTenantContext(IJobTenantScope scope) : ITenantContext
    {
        public Guid? TenantId => scope.TenantId;
    }

    private sealed class UnusedConnectorFactory : IConnectorFactory
    {
        public IConnector Create(string name) => throw new NotSupportedException();
        public IConnector Create(string name, Uri baseAddress, TimeSpan timeout, bool allowPrivateNetworks = false, int maxRetries = 0) => throw new NotSupportedException();
    }
}
