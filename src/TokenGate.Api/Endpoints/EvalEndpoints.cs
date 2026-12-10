using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TokenGate.Api.Auth;
using TokenGate.Api.Evaluation;
using TokenGate.Core;
using TokenGate.Core.Configuration;
using TokenGate.Evaluation.Evaluation;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;
using TokenGate.Workers.Evaluation;

namespace TokenGate.Api.Endpoints;

/// <summary>Evaluation runs, variant comparison and deterministic demo data.</summary>
public static class EvalEndpoints
{
    public static IEndpointRouteBuilder MapEvalEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin/v1");
        admin.MapGet("/evals/runs", ListRunsAsync);
        admin.MapPost("/evals/runs", StartRunAsync);
        admin.MapGet("/evals/compare", CompareAsync);
        admin.MapPost("/evals/demo-seed", SeedDemoAsync);
        return app;
    }

    private static async Task<IResult> ListRunsAsync(
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var limit = int.TryParse(context.Request.Query["limit"], out var requested) ? requested : 50;

        var query = db.EvalRuns.AsNoTracking();
        if (!principal.IsAdmin)
        {
            query = query.Where(run => run.TenantId == principal.TenantId);
        }

        var runs = await query
            .OrderByDescending(run => run.CreatedAt)
            .Take(Math.Clamp(limit, 1, 200))
            .Select(run => new
            {
                run.Id,
                run.TenantId,
                run.From,
                run.To,
                run.ExperimentId,
                run.Status,
                run.JudgeModel,
                run.RubricVersion,
                run.Sampled,
                run.Evaluated,
                run.Errors,
                run.CreatedBy,
                run.Error,
                run.CreatedAt,
                run.StartedAt,
                run.CompletedAt
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new { data = runs });
    }

    private static async Task<IResult> StartRunAsync(
        EvalRunStartRequest request,
        HttpContext context,
        TokenGateDbContext db,
        EvalWorker worker,
        IOptions<EvaluationOptions> options,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var tenantId = principal.IsAdmin && !string.IsNullOrWhiteSpace(request.TenantId)
            ? request.TenantId!
            : principal.TenantId;

        if (!principal.IsAdmin && tenantId != principal.TenantId)
        {
            return Results.Forbid();
        }

        var now = DateTimeOffset.UtcNow;
        var from = request.From ?? now.AddHours(-24);
        var to = request.To ?? now;
        if (from > to)
        {
            (from, to) = (to, from);
        }

        var run = new EvalRunEntity
        {
            Id = Ulid.NewUlid(now),
            TenantId = tenantId,
            From = from,
            To = to,
            ExperimentId = NullIfBlank(request.ExperimentId),
            Status = EvalRunStatuses.Queued,
            JudgeModel = options.Value.JudgeDeployment,
            RubricVersion = JudgeRubric.Version,
            CreatedBy = principal.KeyId,
            CreatedAt = now
        };

        db.EvalRuns.Add(run);
        AuditRecorder.Record(
            db,
            context,
            "eval.run.start",
            "eval_run",
            run.Id,
            new { run.TenantId, run.From, run.To, run.ExperimentId, run.JudgeModel },
            run.TenantId);
        await db.SaveChangesAsync(cancellationToken);

        if (!worker.Enqueue(new EvalRunRequest(
                run.Id,
                run.TenantId,
                run.From,
                run.To,
                run.ExperimentId,
                Math.Clamp(request.Limit ?? options.Value.BatchSize, 1, 500))))
        {
            run.Status = EvalRunStatuses.Failed;
            run.Error = "evaluation_worker_disabled";
            run.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return Results.Json(ToRunResponse(run), statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Accepted($"/admin/v1/evals/runs/{run.Id}", ToRunResponse(run));
    }

    private static async Task<IResult> CompareAsync(
        HttpContext context,
        EvalQueryService queries,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var now = DateTimeOffset.UtcNow;
        var from = ParseDate(context.Request.Query["from"]) ?? now.AddDays(-7);
        var to = ParseDate(context.Request.Query["to"]) ?? now;
        if (from > to)
        {
            (from, to) = (to, from);
        }

        var requestedTenant = NullIfBlank(context.Request.Query["tenant"]);
        var tenant = principal.IsAdmin ? requestedTenant : principal.TenantId;
        var experiment = NullIfBlank(context.Request.Query["experiment"]);

        var result = await queries.CompareAsync(tenant, experiment, from, to, cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> SeedDemoAsync(
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var created = await EvaluationDemoSeeder.SeedAsync(
            db,
            principal.TenantId,
            principal.TeamId,
            cancellationToken);

        AuditRecorder.Record(
            db,
            context,
            "eval.demo.seed",
            "evaluation",
            principal.TenantId,
            new { created },
            principal.TenantId);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(new
        {
            experimentId = EvaluationDemoSeeder.ExperimentId,
            requests = created,
            message = "Deterministic A/B evaluation data is ready."
        });
    }

    private static object ToRunResponse(EvalRunEntity run) => new
    {
        run.Id,
        run.TenantId,
        run.From,
        run.To,
        run.ExperimentId,
        run.Status,
        run.JudgeModel,
        run.RubricVersion,
        run.Sampled,
        run.Evaluated,
        run.Errors,
        run.CreatedBy,
        run.Error,
        run.CreatedAt,
        run.StartedAt,
        run.CompletedAt
    };

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    public sealed record EvalRunStartRequest(
        DateTimeOffset? From,
        DateTimeOffset? To,
        string? TenantId,
        string? ExperimentId,
        int? Limit);
}
