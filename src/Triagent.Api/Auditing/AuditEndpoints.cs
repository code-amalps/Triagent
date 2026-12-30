using System.Text;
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

        app.MapGet("/audit-events/export", async ([AsParameters] AuditEventsExportQuery query, IAuditLog auditLog, CancellationToken cancellationToken) =>
        {
            var csv = await AuditCsvExport.BuildAsync(auditLog, query, cancellationToken);
            return Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", "audit-events.csv");
        })
        .RequireAuthorization(AuthorizationPolicies.Viewer)
        .Produces<string>(StatusCodes.Status200OK, contentType: "text/csv")
        .ProducesValidationProblem()
        .AddEndpointFilter<ValidationEndpointFilter<AuditEventsExportQuery>>();
    }
}
