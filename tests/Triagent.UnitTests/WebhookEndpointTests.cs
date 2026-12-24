using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Triagent.Api.Resources;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class WebhookEndpointTests
{
    private static readonly Guid TenantId = Guid.Parse("9c58943d-73c2-47e5-b9b8-b5c6e66ddc17");
    private const string Secret = "synthetic-test-secret-with-more-than-32-bytes";

    [Fact]
    public async Task Signed_ticket_webhook_rejects_spoof_and_stale_requests_and_is_idempotent()
    {
        var scheduler = new RecordingIntakeRunScheduler();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var databaseName = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Webhooks:TenantSecrets:{TenantId:D}"] = Secret
        });
        builder.Services.AddDbContext<TriagentDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.RemoveAll<TriagentDbContext>();
        builder.Services.AddScoped<TriagentDbContext>(services => new WebhookTestDbContext(
            services.GetRequiredService<DbContextOptions<TriagentDbContext>>()));
        builder.Services.AddSingleton<TimeProvider>(new FrozenTimeProvider(now));
        builder.Services.AddSingleton<IIntakeRunScheduler>(scheduler);
        await using var app = builder.Build();
        app.MapWebhookEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            db.Tenants.Add(new Tenant { Id = TenantId, Name = "Synthetic Tenant", Slug = "synthetic", Settings = JsonDocument.Parse("{\"auto_run_on_intake\":true}"), CreatedAt = now });
            await db.SaveChangesAsync();
        }

        const string json = "{\"externalId\":\"helpdesk-ticket-123\",\"subject\":\"Billing question\",\"body\":\"Please check my synthetic invoice.\",\"customerEmail\":\"customer@example.test\"}";
        var spoofed = await SendAsync(client, json, now, "00".PadLeft(64, '0'));
        spoofed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var stale = await SendAsync(client, json, now.AddMinutes(-6), Sign(json, now.AddMinutes(-6)));
        stale.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var accepted = await SendAsync(client, json, now, Sign(json, now));
        accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await accepted.Content.ReadFromJsonAsync<WebhookEndpoints.WebhookTicketResponse>())!.Status.ShouldBe("created");
        var duplicate = await SendAsync(client, json, now, Sign(json, now));
        duplicate.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await duplicate.Content.ReadFromJsonAsync<WebhookEndpoints.WebhookTicketResponse>())!.Status.ShouldBe("duplicate");

        await using var verifyScope = app.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<TriagentDbContext>();
        var tickets = await verifyDb.Tickets.ToArrayAsync();
        tickets.Length.ShouldBe(1);
        tickets[0].TenantId.ShouldBe(TenantId);
        tickets[0].Source.ShouldBe("webhook");
        tickets[0].ExternalId.ShouldBe("helpdesk-ticket-123");
        var scheduled = scheduler.Scheduled.ShouldHaveSingleItem();
        scheduled.TenantId.ShouldBe(TenantId);
        scheduled.TicketId.ShouldBe(tickets[0].Id);
        scheduled.CorrelationId.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Webhook_auto_run_defaults_on_for_missing_setting_and_is_disabled_only_by_explicit_false()
    {
        var scheduler = new RecordingIntakeRunScheduler();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var databaseName = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Webhooks:TenantSecrets:{TenantId:D}"] = Secret
        });
        builder.Services.AddDbContext<TriagentDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.RemoveAll<TriagentDbContext>();
        builder.Services.AddScoped<TriagentDbContext>(services => new WebhookTestDbContext(
            services.GetRequiredService<DbContextOptions<TriagentDbContext>>()));
        builder.Services.AddSingleton<TimeProvider>(new FrozenTimeProvider(now));
        builder.Services.AddSingleton<IIntakeRunScheduler>(scheduler);
        await using var app = builder.Build();
        app.MapWebhookEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();

        async Task SetTenantSettingsAsync(string json)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            var tenant = await db.Tenants.SingleOrDefaultAsync(row => row.Id == TenantId);
            if (tenant is null)
            {
                db.Tenants.Add(new Tenant { Id = TenantId, Name = "Synthetic Tenant", Slug = "synthetic", Settings = JsonDocument.Parse(json), CreatedAt = now });
            }
            else
            {
                tenant.Settings = JsonDocument.Parse(json);
            }
            await db.SaveChangesAsync();
        }

        async Task<HttpStatusCode> SendTicketAsync(string externalId)
        {
            var json = $$"""{"externalId":"{{externalId}}","subject":"Billing question","body":"Please check my synthetic invoice.","customerEmail":"customer@example.test"}""";
            return (await SendAsync(client, json, now, Sign(json, now))).StatusCode;
        }

        // FR-004: webhook intake defaults to auto-run when the tenant setting is absent.
        await SetTenantSettingsAsync("{}");
        (await SendTicketAsync("ticket-default")).ShouldBe(HttpStatusCode.Accepted);
        scheduler.Scheduled.Count.ShouldBe(1);

        // Explicit false disables auto-run for webhook intake.
        await SetTenantSettingsAsync("""{"auto_run_on_intake":false}""");
        (await SendTicketAsync("ticket-disabled")).ShouldBe(HttpStatusCode.Accepted);
        scheduler.Scheduled.Count.ShouldBe(1);

        // Explicit true keeps auto-run enabled.
        await SetTenantSettingsAsync("""{"auto_run_on_intake":true}""");
        (await SendTicketAsync("ticket-enabled")).ShouldBe(HttpStatusCode.Accepted);
        scheduler.Scheduled.Count.ShouldBe(2);

        await using var verifyScope = app.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<TriagentDbContext>();
        var scheduledTickets = await verifyDb.Tickets.Where(ticket => ticket.ExternalId == "ticket-default" || ticket.ExternalId == "ticket-enabled")
            .OrderBy(ticket => ticket.ExternalId).Select(ticket => ticket.Id).ToListAsync();
        scheduler.Scheduled.Select(item => item.TicketId).ShouldBe(scheduledTickets, ignoreOrder: true);
        scheduler.Scheduled.ShouldAllBe(item => !string.IsNullOrWhiteSpace(item.CorrelationId));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string json, DateTimeOffset timestamp, string signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/tickets") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Tenant-Id", TenantId.ToString("D"));
        request.Headers.Add("X-Timestamp", timestamp.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("X-Signature", signature);
        return await client.SendAsync(request);
    }

    private static string Sign(string json, DateTimeOffset timestamp)
    {
        var signedContent = Encoding.UTF8.GetBytes(timestamp.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + json);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), signedContent));
    }

    private sealed class WebhookTestDbContext(DbContextOptions<TriagentDbContext> options) : TriagentDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Ignore<User>();
            modelBuilder.Ignore<Connector>();
            modelBuilder.Ignore<ToolPolicy>();
            modelBuilder.Ignore<Agent>();
            modelBuilder.Ignore<KbArticle>();
            modelBuilder.Ignore<Execution>();
            modelBuilder.Ignore<ExecutionStep>();
            modelBuilder.Ignore<Approval>();
            modelBuilder.Ignore<AuditEvent>();
            modelBuilder.Ignore<IdempotencyRecord>();
            modelBuilder.Ignore<JobQueueItem>();
            modelBuilder.Ignore<LlmCall>();
            modelBuilder.Entity<Tenant>().HasKey(tenant => tenant.Id);
            modelBuilder.Entity<Tenant>().Property(tenant => tenant.Settings)
                .HasConversion(value => value.RootElement.GetRawText(), value => JsonDocument.Parse(value));
            modelBuilder.Entity<Ticket>().HasKey(ticket => ticket.Id);
            modelBuilder.Entity<Ticket>().HasIndex(ticket => new { ticket.TenantId, ticket.ExternalId }).IsUnique();
        }
    }

    private sealed class FrozenTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class RecordingIntakeRunScheduler : IIntakeRunScheduler
    {
        public List<(Guid TenantId, Guid TicketId, string CorrelationId)> Scheduled { get; } = [];
        public ValueTask EnqueueTicketRunAsync(Guid tenantId, Guid ticketId, string correlationId, CancellationToken cancellationToken)
        {
            Scheduled.Add((tenantId, ticketId, correlationId));
            return ValueTask.CompletedTask;
        }
    }
}
