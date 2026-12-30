using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Api.Tenancy;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class TenancyTests
{
    [Fact]
    public void Http_tenant_context_uses_only_the_tid_claim()
    {
        var tenantId = Guid.NewGuid();
        var jobScope = new JobTenantScope();
        using var job = jobScope.Begin(Guid.NewGuid());
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", tenantId.ToString())], "test"))
        };

        var tenantContext = new HttpTenantContext(new HttpContextAccessor { HttpContext = httpContext }, jobScope);

        tenantContext.TenantId.ShouldBe(tenantId);
    }

    [Fact]
    public void Http_context_does_not_fall_back_to_job_scope_when_tid_is_missing()
    {
        var jobScope = new JobTenantScope();
        using var job = jobScope.Begin(Guid.NewGuid());
        var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) };
        var tenantContext = new HttpTenantContext(new HttpContextAccessor { HttpContext = httpContext }, jobScope);

        tenantContext.TenantId.ShouldBeNull();
    }

    [Fact]
    public void Verified_request_tenant_scope_overrides_the_anonymous_user_and_restores_on_dispose()
    {
        var jobScope = new JobTenantScope();
        var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) };
        var tenantContext = new HttpTenantContext(new HttpContextAccessor { HttpContext = httpContext }, jobScope);
        var tenantId = Guid.NewGuid();

        tenantContext.TenantId.ShouldBeNull();
        using (RequestTenantScope.Begin(httpContext, tenantId))
        {
            tenantContext.TenantId.ShouldBe(tenantId);
            using (RequestTenantScope.Begin(httpContext, Guid.NewGuid()))
                tenantContext.TenantId.ShouldNotBe(tenantId);
            tenantContext.TenantId.ShouldBe(tenantId);
        }
        tenantContext.TenantId.ShouldBeNull();
        Should.Throw<ArgumentException>(() => RequestTenantScope.Begin(httpContext, Guid.Empty));
    }

    [Fact]
    public void Job_tenant_scope_restores_nested_values()
    {
        var scope = new JobTenantScope();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        using (scope.Begin(first))
        {
            scope.TenantId.ShouldBe(first);
            using (scope.Begin(second)) scope.TenantId.ShouldBe(second);
            scope.TenantId.ShouldBe(first);
        }

        scope.TenantId.ShouldBeNull();
        Should.Throw<ArgumentException>(() => scope.Begin(Guid.Empty));
    }

    [Fact]
    public void Tenant_owned_entities_have_global_query_filters()
    {
        using var db = CreateDbContext(new StubTenantContext(Guid.NewGuid()));
        var tenantOwnedTypes = db.Model.GetEntityTypes()
            .Where(entity => typeof(ITenantOwned).IsAssignableFrom(entity.ClrType));

        tenantOwnedTypes.Count().ShouldBe(13);
        tenantOwnedTypes.ShouldAllBe(entity => entity.GetDeclaredQueryFilters().Any());
    }

    [Fact]
    public void Save_interceptor_assigns_and_validates_tenant_id()
    {
        var tenantId = Guid.NewGuid();
        var context = new StubTenantContext(tenantId);
        var interceptor = new TenantSaveChangesInterceptor(context);
        using var db = CreateDbContext(context);
        var user = new User { Id = Guid.NewGuid(), Email = "operator@example.test", DisplayName = "Operator", PasswordHash = "synthetic-test-hash" };
        db.Users.Add(user);

        interceptor.PrepareTenantChanges(db);

        user.TenantId.ShouldBe(tenantId);
    }

    [Fact]
    public void Save_interceptor_rejects_a_foreign_tenant_id()
    {
        var interceptor = new TenantSaveChangesInterceptor(new StubTenantContext(Guid.NewGuid()));
        using var db = CreateDbContext(new StubTenantContext(Guid.NewGuid()));
        db.Users.Add(new User { Id = Guid.NewGuid(), TenantId = Guid.NewGuid(), Email = "operator@example.test", DisplayName = "Operator", PasswordHash = "synthetic-test-hash" });

        Should.Throw<InvalidOperationException>(() => interceptor.PrepareTenantChanges(db));
    }

    private static TriagentDbContext CreateDbContext(ITenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql("Host=localhost;Database=triagent;Username=triagent;Password=not-used")
            .Options;
        return new TriagentDbContext(options, tenantContext);
    }

    private sealed class StubTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId => tenantId;
    }
}
