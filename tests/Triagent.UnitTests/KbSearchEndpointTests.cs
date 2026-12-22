using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Triagent.Api.Authorization;
using Triagent.Api.Resources;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class KbSearchEndpointTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Kb_search_endpoint_validates_parameters_and_forwards_to_the_retrieval_service()
    {
        var search = new RecordingKnowledgeBaseSearch();
        var hitId = Guid.NewGuid();
        var updatedAt = DateTimeOffset.Parse("2026-12-22T10:00:00Z");
        search.Result = [new KnowledgeBaseHit(hitId, "Refund policy", "How to handle a refund.", ["billing", "refund"], updatedAt)];

        await using var app = await CreateAppAsync(search);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Operator");

        var defaultResponse = await client.GetAsync("/kb/search?q=refund+policy");
        defaultResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var defaultHits = await defaultResponse.Content.ReadFromJsonAsync<KnowledgeArticleResponse[]>(WebJson);
        defaultHits.ShouldNotBeNull();
        var hit = defaultHits.ShouldHaveSingleItem();
        hit.Id.ShouldBe(hitId);
        hit.Title.ShouldBe("Refund policy");
        hit.Body.ShouldBe("How to handle a refund.");
        hit.Tags.ShouldBe(["billing", "refund"]);
        hit.UpdatedAt.ShouldBe(updatedAt);

        var limitedResponse = await client.GetAsync("/kb/search?q=refund+policy&topK=3");
        limitedResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        search.Calls.ShouldBe(
        [
            ("refund policy", KnowledgeBaseSearchLimits.DefaultTopK),
            ("refund policy", 3)
        ]);

        var tooLongQuery = new string('a', KnowledgeBaseSearchLimits.MaxQueryLength + 1);
        foreach (var invalidPath in new[]
                 {
                     "/kb/search?q=%20%20%20",
                     "/kb/search?q=refund&topK=0",
                     $"/kb/search?q=refund&topK={KnowledgeBaseSearchLimits.MaxTopK + 1}",
                     $"/kb/search?q={tooLongQuery}"
                 })
        {
            var invalidResponse = await client.GetAsync(invalidPath);
            invalidResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"Expected 400 for {invalidPath}");
        }

        search.Calls.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Kb_search_endpoint_requires_operator_role()
    {
        var search = new RecordingKnowledgeBaseSearch();
        await using var app = await CreateAppAsync(search);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Viewer");

        var response = await client.GetAsync("/kb/search?q=refund");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        search.Calls.ShouldBeEmpty();
    }

    private static async Task<WebApplication> CreateAppAsync(IKnowledgeBaseSearch search)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, RoleAuthenticationHandler>("test", _ => { });
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddSingleton(search);
        builder.Services.AddScoped<IAuditLog, NoOpAuditLog>();
        builder.Services.AddSingleton<ITenantContext>(new FixedTenantContext(Guid.NewGuid()));
        builder.Services.AddDbContext<TriagentDbContext>(options =>
            options.UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused"));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapResourceEndpoints();
        await app.StartAsync();
        return app;
    }

    private sealed class FixedTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId => tenantId;
    }

    private sealed class NoOpAuditLog : IAuditLog
    {
        public void Write(AuditWriteRequest entry) => throw new NotSupportedException("GET /kb/search does not write audit events.");
        public Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuditEventPage([], 0, filter.Page, filter.PageSize));
    }

    private sealed class RecordingKnowledgeBaseSearch : IKnowledgeBaseSearch
    {
        public List<(string Query, int TopK)> Calls { get; } = [];
        public IReadOnlyList<KnowledgeBaseHit> Result { get; set; } = [];

        public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default)
        {
            Calls.Add((query, topK));
            return Task.FromResult(Result);
        }
    }

    private sealed class RoleAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault() ?? "Operator";
            var identity = new ClaimsIdentity(
                [new Claim("sub", "operator-1"), new Claim(ClaimTypes.Role, role)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
