using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Infrastructure.Authentication.Allowlisted;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class AuthenticationStoreTests
{
    [Fact]
    public async Task Login_resolves_user_only_inside_the_requested_tenant()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_auth_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new TriagentDbContext(options);
        await db.Database.MigrateAsync();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var passwordHasher = new PasswordHasher<User>();
        var user = new User { Id = userId, TenantId = tenantA, Email = "operator@example.test", DisplayName = "Operator", Role = "Operator", PasswordHash = "" };
        user.PasswordHash = passwordHasher.HashPassword(user, "Synthetic-Test-Password-42!");

        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings) VALUES ({tenantA}, 'Tenant A', 'tenant-a', '{{}}'::jsonb), ({tenantB}, 'Tenant B', 'tenant-b', '{{}}'::jsonb)");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO users (id, tenant_id, email, display_name, password_hash, role, is_active) VALUES ({user.Id}, {user.TenantId}, {user.Email}, {user.DisplayName}, {user.PasswordHash}, {user.Role}, true)");

        var dummyHash = passwordHasher.HashPassword(new User(), "Synthetic-Dummy-Password-42!");
        var store = new AuthenticationUserStore(db, passwordHasher, dummyHash);
        var authenticated = await store.AuthenticateAsync("tenant-a", "OPERATOR@example.test", "Synthetic-Test-Password-42!", CancellationToken.None);

        authenticated.ShouldNotBeNull();
        authenticated.TenantId.ShouldBe(tenantA);
        authenticated.UserId.ShouldBe(userId);
        (await store.AuthenticateAsync("tenant-b", "operator@example.test", "Synthetic-Test-Password-42!", CancellationToken.None)).ShouldBeNull();
        (await store.AuthenticateAsync("tenant-a", "operator@example.test", "wrong-password", CancellationToken.None)).ShouldBeNull();
    }
}
