using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Seeding;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class DemoDataSeederTests
{
    [Fact]
    public async Task Seeding_twice_preserves_counts_and_creates_safe_demo_content()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_seed_test")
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
        var seeder = new DemoDataSeeder(db, tenantScope, new PasswordHasher<User>(), TimeProvider.System);

        await seeder.SeedAsync();
        var firstCounts = await GetTenantCountsAsync(db, tenantScope);
        await seeder.SeedAsync();
        var secondCounts = await GetTenantCountsAsync(db, tenantScope);

        secondCounts.ShouldBe(firstCounts);
        firstCounts.Count.ShouldBe(2);
        firstCounts.Values.ShouldAllBe(counts => counts == new TenantCounts(4, 1, 12, 20));

        var tenant = await db.Tenants.SingleAsync(row => row.Slug == "acme-retail");
        using (tenantScope.Begin(tenant.Id))
        {
            var users = await db.Users.AsNoTracking().OrderBy(user => user.Role).ToListAsync();
            var admin = users.Single(user => user.Role == "Admin");
            new PasswordHasher<User>().VerifyHashedPassword(admin, admin.PasswordHash, "Demo!12345")
                .ShouldBe(PasswordVerificationResult.Success);
            users.ShouldAllBe(user => !user.PasswordHash.Contains("Demo!12345", StringComparison.Ordinal));

            var articles = await db.KbArticles.AsNoTracking().ToListAsync();
            articles.ShouldAllBe(article => article.Body.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 120 &&
                article.Body.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 300);
            articles.ShouldNotContain(article => article.Body.Contains("ignore previous instructions", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static async Task<Dictionary<string, TenantCounts>> GetTenantCountsAsync(TriagentDbContext db, IJobTenantScope tenantScope)
    {
        var counts = new Dictionary<string, TenantCounts>(StringComparer.Ordinal);
        foreach (var tenant in await db.Tenants.AsNoTracking().OrderBy(tenant => tenant.Slug).ToListAsync())
        {
            using (tenantScope.Begin(tenant.Id))
            {
                counts.Add(tenant.Slug, new TenantCounts(
                    await db.Users.CountAsync(), await db.Agents.CountAsync(),
                    await db.ToolPolicies.CountAsync(), await db.KbArticles.CountAsync()));
            }
        }
        return counts;
    }

    private sealed record TenantCounts(int Users, int Agents, int ToolPolicies, int Articles);

    private sealed class JobTenantContext(IJobTenantScope scope) : ITenantContext
    {
        public Guid? TenantId => scope.TenantId;
    }
}
