using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Triagent.Api.Authorization;
using Triagent.Application.Auditing;
using Triagent.Application.Connectors;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Api.Resources;

public static class ConnectorEndpoints
{
    public static void MapConnectorEndpoints(this WebApplication app)
    {
        app.MapPost("/connectors", async (CreateConnectorRequest request, HttpContext context, ITenantContext tenantContext,
            TriagentDbContext db, IAuditLog audit, [FromServices] IConnectorCredentialProtector credentialProtector,
            [FromServices] ConnectorAddressGuard addressGuard, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            if (tenantContext.TenantId is not { } tenantId) return Results.Unauthorized();
            if (request.Kind is not ("helpdesk" or "crm" or "billing" or "email") || string.IsNullOrWhiteSpace(request.Name))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["connector"] = ["A supported kind and non-empty name are required."] });
            if (request.AuthType is not ("none" or "api_key" or "oauth_client_credentials"))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["authType"] = ["Supported auth types are none, api_key, and oauth_client_credentials."] });
            if (!Uri.TryCreate(request.BaseUrl, UriKind.Absolute, out var baseUrl) || !string.IsNullOrEmpty(baseUrl.Query) || !string.IsNullOrEmpty(baseUrl.Fragment))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["baseUrl"] = ["Base URL must be an absolute HTTP(S) URL without query or fragment values."] });

            var credentials = request.Credentials is { ValueKind: not JsonValueKind.Null } supplied ? supplied.GetRawText() : null;
            if ((request.AuthType == "none" && credentials is not null) || (request.AuthType != "none" && string.IsNullOrWhiteSpace(credentials)))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["credentials"] = ["Credentials must be omitted for authType none and supplied for authenticated connectors."] });

            try { await addressGuard.ValidateAsync(baseUrl, configuration.GetValue<bool>("Connectors:AllowPrivateNetworks"), cancellationToken); }
            catch (InvalidOperationException)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["baseUrl"] = ["Connector host failed the outbound address policy."] });
            }

            var id = Guid.CreateVersion7();
            var encryptedCredentials = credentials is null ? null : credentialProtector.Protect(credentials, ConnectorCredentialContext.For(tenantId, id));
            var connector = new Connector
            {
                Id = id,
                TenantId = tenantId,
                Kind = request.Kind,
                Name = request.Name.Trim(),
                BaseUrl = baseUrl.ToString().TrimEnd('/'),
                AuthType = request.AuthType,
                EncryptedCredentials = encryptedCredentials,
                IsEnabled = true
            };
            db.Connectors.Add(connector);
            using var summary = JsonDocument.Parse(JsonSerializer.Serialize(new { authType = connector.AuthType, credentialSupplied = credentials is not null }));
            var actorId = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actorId)) throw new InvalidOperationException("An authenticated user identifier is required for connector audit writes.");
            var correlationId = context.Response.Headers["X-Correlation-Id"].FirstOrDefault() ?? context.TraceIdentifier;
            audit.Write(new AuditWriteRequest(AuditActorType.User, actorId, "connector.created", "connector", id.ToString(), correlationId, Summary: summary.RootElement.Clone()));
            await db.SaveChangesAsync(cancellationToken);
            return Results.Created($"/connectors/{id}", ToResponse(connector));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .Produces<ConnectorResponse>(StatusCodes.Status201Created)
          .ProducesProblem(StatusCodes.Status400BadRequest);
    }

    private static ConnectorResponse ToResponse(Connector connector) => new(connector.Id, connector.Kind, connector.Name,
        connector.BaseUrl, connector.AuthType, connector.IsEnabled, connector.LastHealthStatus, connector.LastHealthAt, connector.CreatedAt);

    public sealed record CreateConnectorRequest(string Kind, string Name, string BaseUrl, string AuthType, JsonElement? Credentials = null);
    public sealed record ConnectorResponse(Guid Id, string Kind, string Name, string BaseUrl, string AuthType, bool IsEnabled,
        string? LastHealthStatus, DateTimeOffset? LastHealthAt, DateTimeOffset CreatedAt);
}
