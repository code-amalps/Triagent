using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Triagent.Api.Tenancy;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Api.Resources;

public static class WebhookEndpoints
{
    private const int MaximumBodyBytes = 1024 * 1024;
    private static readonly TimeSpan TimestampTolerance = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapWebhookEndpoints(this WebApplication app)
    {
        app.MapPost("/webhooks/tickets", async (HttpRequest request, HttpContext context, IConfiguration configuration, TriagentDbContext db,
            TimeProvider timeProvider, [FromServices] IIntakeRunScheduler scheduler, CancellationToken cancellationToken) =>
        {
            if (!Guid.TryParse(request.Headers["X-Tenant-Id"], out var tenantId) ||
                !long.TryParse(request.Headers["X-Timestamp"], NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp) ||
                !TryGetSecret(configuration, tenantId, out var secret))
                return Results.Unauthorized();

            var timestampText = request.Headers["X-Timestamp"].ToString();
            var nowSeconds = timeProvider.GetUtcNow().ToUnixTimeSeconds();
            if (Math.Abs((double)nowSeconds - timestamp) > TimestampTolerance.TotalSeconds)
                return Results.Unauthorized();

            var signature = request.Headers["X-Signature"].ToString();
            if (signature.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)) signature = signature[7..];
            if (!TryDecodeSignature(signature, out var suppliedSignature)) return Results.Unauthorized();

            var body = await ReadBodyAsync(request.Body, cancellationToken);
            if (body is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var signedContent = Encoding.UTF8.GetBytes(timestampText + ".").Concat(body).ToArray();
            var expectedSignature = HMACSHA256.HashData(secret, signedContent);
            if (!CryptographicOperations.FixedTimeEquals(expectedSignature, suppliedSignature)) return Results.Unauthorized();
            if (!await db.Tenants.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken)) return Results.Unauthorized();

            // The HMAC signature above proves the caller is allowed to write for this tenant; open the
            // request tenant scope so the DbContext query filters and save interceptor stay tenant-bound.
            using var tenantScope = RequestTenantScope.Begin(context, tenantId);

            WebhookTicketRequest? payload;
            try { payload = JsonSerializer.Deserialize<WebhookTicketRequest>(body, JsonOptions); }
            catch (JsonException) { return Results.BadRequest(); }
            if (payload is null || string.IsNullOrWhiteSpace(payload.ExternalId) || string.IsNullOrWhiteSpace(payload.Subject) ||
                string.IsNullOrWhiteSpace(payload.Body) || string.IsNullOrWhiteSpace(payload.CustomerEmail) ||
                payload.ExternalId.Length > 200 || payload.Subject.Length > 500 || payload.Body.Length > 50_000 || payload.CustomerEmail.Length > 320)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["ticket"] = ["A valid externalId, subject, body, and customerEmail are required within the supported length limits."] });

            if (await db.Tickets.AnyAsync(ticket => ticket.TenantId == tenantId && ticket.ExternalId == payload.ExternalId, cancellationToken))
                return Results.Accepted(value: new WebhookTicketResponse("duplicate", payload.ExternalId));

            var ticket = new Ticket
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                ExternalId = payload.ExternalId,
                Source = "webhook",
                Subject = payload.Subject.Trim(),
                Body = payload.Body,
                CustomerEmail = payload.CustomerEmail.Trim(),
                Status = "New",
                CreatedAt = timeProvider.GetUtcNow(),
                UpdatedAt = timeProvider.GetUtcNow()
            };
            db.Tickets.Add(ticket);
            try { await db.SaveChangesAsync(cancellationToken); }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                return Results.Accepted(value: new WebhookTicketResponse("duplicate", payload.ExternalId));
            }

            if (await ShouldAutoRunAsync(db, tenantId, cancellationToken))
            {
                var correlationId = context.Response.Headers["X-Correlation-Id"].FirstOrDefault();
                if (string.IsNullOrWhiteSpace(correlationId)) correlationId = context.TraceIdentifier;
                if (string.IsNullOrWhiteSpace(correlationId)) correlationId = Guid.CreateVersion7().ToString("N");
                if (correlationId.Length > 120) correlationId = correlationId[..120];
                await scheduler.EnqueueTicketRunAsync(tenantId, ticket.Id, correlationId, cancellationToken);
            }

            return Results.Accepted(value: new WebhookTicketResponse("created", payload.ExternalId));
        }).AllowAnonymous()
          .Accepts<WebhookTicketRequest>("application/json")
          .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaximumBodyBytes))
          .Produces<WebhookTicketResponse>(StatusCodes.Status202Accepted)
          .ProducesProblem(StatusCodes.Status400BadRequest)
          .Produces(StatusCodes.Status401Unauthorized)
          .Produces(StatusCodes.Status413PayloadTooLarge);
    }

    private static bool TryGetSecret(IConfiguration configuration, Guid tenantId, out byte[] secret)
    {
        var configured = configuration[$"Webhooks:TenantSecrets:{tenantId:D}"];
        if (configured is { Length: >= 32 })
        {
            secret = Encoding.UTF8.GetBytes(configured);
            return true;
        }
        secret = [];
        return false;
    }

    private static bool TryDecodeSignature(string value, out byte[] signature)
    {
        try
        {
            signature = Convert.FromHexString(value);
            return signature.Length == 32;
        }
        catch (FormatException)
        {
            signature = [];
            return false;
        }
    }

    private static async Task<byte[]?> ReadBodyAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0) return buffer.ToArray();
            if (buffer.Length + read > MaximumBodyBytes) return null;
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
    }

    private static async Task<bool> ShouldAutoRunAsync(TriagentDbContext db, Guid tenantId, CancellationToken cancellationToken)
    {
        var settings = await db.Tenants.AsNoTracking().Where(tenant => tenant.Id == tenantId)
            .Select(tenant => tenant.Settings).SingleOrDefaultAsync(cancellationToken);
        if (settings is null) return false;
        // FR-004: webhook intake defaults to auto-run when the tenant setting is absent and is disabled
        // only by an explicit false. Manual tickets never auto-run on creation; they use POST /tickets/{id}/run.
        if (settings.RootElement.TryGetProperty("auto_run_on_intake", out var autoRun))
            return autoRun.ValueKind == JsonValueKind.True;
        return true;
    }

    private static bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    public sealed record WebhookTicketRequest(string ExternalId, string Subject, string Body, string CustomerEmail);
    public sealed record WebhookTicketResponse(string Status, string ExternalId);
}

public interface IIntakeRunScheduler
{
    ValueTask EnqueueTicketRunAsync(Guid tenantId, Guid ticketId, string correlationId, CancellationToken cancellationToken);
}
