using Microsoft.EntityFrameworkCore;
using TokenGate.Api.Auth;
using TokenGate.Core.Errors;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;

namespace TokenGate.Api.Endpoints;

/// <summary>User feedback attached to a previously served request.</summary>
public static class FeedbackEndpoints
{
    public static IEndpointRouteBuilder MapFeedbackEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/feedback", SubmitAsync);
        return app;
    }

    private static async Task<IResult> SubmitAsync(
        FeedbackRequest request,
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var rating = request.Rating?.Trim().ToLowerInvariant();
        if (rating is not ("up" or "down"))
        {
            return Results.BadRequest(new
            {
                error = new
                {
                    type = "invalid_request_error",
                    code = "invalid_rating",
                    message = "'rating' must be 'up' or 'down'."
                }
            });
        }

        if (string.IsNullOrWhiteSpace(request.RequestId))
        {
            throw GatewayException.InvalidRequest("The 'request_id' field is required.", "request_id", "request_id_required");
        }

        var exists = await db.Requests
            .AsNoTracking()
            .AnyAsync(
                x => x.Id == request.RequestId && x.TenantId == principal.TenantId,
                cancellationToken);

        if (!exists)
        {
            return Results.NotFound(new
            {
                error = new
                {
                    type = "invalid_request_error",
                    code = "request_not_found",
                    message = "No request with that id exists for this tenant."
                }
            });
        }

        var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        if (comment is { Length: > 1000 })
        {
            comment = comment[..1000];
        }

        var entity = new FeedbackEntity
        {
            RequestId = request.RequestId,
            Rating = rating,
            Comment = comment,
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.Feedback.Add(entity);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Created($"/admin/v1/requests/{request.RequestId}", new
        {
            id = entity.Id,
            requestId = entity.RequestId,
            rating = entity.Rating,
            comment = entity.Comment,
            createdAt = entity.CreatedAt
        });
    }

    public sealed record FeedbackRequest(string? RequestId, string? Rating, string? Comment);
}
