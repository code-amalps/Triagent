using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class MigrationTests
{
    [Fact]
    public async Task Empty_database_migrates_and_audit_events_are_append_only()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .Options;
        await using var db = new TriagentDbContext(options);
        await db.Database.MigrateAsync();

        var tables = await db.Database.SqlQueryRaw<string>("SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'").ToListAsync();
        tables.ShouldContain("tenants");
        tables.ShouldContain("llm_calls");

        var tenantId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings, created_at) VALUES ({tenantId}, 'Test', 'test', '{{}}'::jsonb, now())");

        var articleId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO kb_articles (id, tenant_id, title, body, tags, updated_at) VALUES ({articleId}, {tenantId}, 'Quartz title', 'Velvet body', ARRAY['cobalt'], now())");
        var searchVectorMatches = await db.Database.SqlQueryRaw<bool>("SELECT search_vector @@ plainto_tsquery('english', 'quartz velvet cobalt') AS \"Value\" FROM kb_articles WHERE id = {0}", articleId).SingleAsync();
        searchVectorMatches.ShouldBeTrue("the generated search vector includes title, body, and tags after a fresh database migration");

        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO audit_events (id, tenant_id, occurred_at, actor_type, actor_id, action, entity_type, entity_id, correlation_id, summary) VALUES ({eventId}, {tenantId}, now(), 'System', 'test', 'created', 'test', 'one', 'correlation-test', '{{}}'::jsonb)");

        var update = await Should.ThrowAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE audit_events SET action = 'changed' WHERE id = {eventId}"));
        update.SqlState.ShouldBe("P0001");
        var delete = await Should.ThrowAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_events WHERE id = {eventId}"));
        delete.SqlState.ShouldBe("P0001");
    }
}
