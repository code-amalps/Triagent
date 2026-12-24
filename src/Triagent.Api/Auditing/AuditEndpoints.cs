using Triagent.Api.Authorization;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;

namespace Triagent.Api.Auditing;

public static class AuditEndpoints
{
    public static void MapAuditEndpoints(this WebApplication app)
    {
        app.MapGet("/audit-events", async ([AsParameters] AuditEventsQuery query, IAuditLog auditLog, CancellationToken cancellationToken) =>
        {
            var page = await auditLog.ReadAsync(query.ToFilter(), cancellationToken);
            return Results.Ok(page);
        })
        .RequireAuthorization(AuthorizationPolicies.Viewer)
        .Produces<AuditEventPage>()
        .AddEndpointFilter<ValidationEndpointFilter<AuditEventsQuery>>();
    }
}
