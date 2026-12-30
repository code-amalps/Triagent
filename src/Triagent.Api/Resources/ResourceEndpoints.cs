using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Triagent.Api.Authorization;
using Triagent.Api.Auditing;
using Triagent.Api.Errors;
using Triagent.Api.Pagination;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Api.Resources;

public static class ResourceEndpoints
{
    private const long MaxImportBytes = 5 * 1024 * 1024;
    private const int MaxImportRows = 1000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    public static void MapResourceEndpoints(this WebApplication app)
    {
        MapTenantEndpoints(app);
        MapUserEndpoints(app);
        MapAgentEndpoints(app);
        MapKnowledgeBaseEndpoints(app);
        MapTicketEndpoints(app);
        MapToolPolicyEndpoints(app);
    }

    private static void MapTenantEndpoints(WebApplication app)
    {
        app.MapGet("/tenants/current", async (ITenantContext tenantContext, TriagentDbContext db, CancellationToken ct) =>
        {
            var tenantId = RequireTenant(tenantContext);
            var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(row => row.Id == tenantId, ct);
            return tenant is null ? ApiProblemDetails.NotFound() : Results.Ok(ToTenant(tenant));
        }).RequireAuthorization(AuthorizationPolicies.Viewer)
          .Produces<TenantResponse>();

        app.MapPut("/tenants/current", async (UpdateTenantRequest request, HttpContext context, ITenantContext tenantContext,
            TriagentDbContext db, IAuditLog audit, CancellationToken ct) =>
        {
            var tenantId = RequireTenant(tenantContext);
            var tenant = await db.Tenants.SingleOrDefaultAsync(row => row.Id == tenantId, ct);
            if (tenant is null) return ApiProblemDetails.NotFound();
            tenant.Name = request.Name!.Trim();
            tenant.Settings = SerializeTenantSettings(request.Settings!);
            WriteAudit(context, audit, "tenant.updated", "tenant", tenant.Id.ToString(), new { changed = true });
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToTenant(tenant));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .Produces<TenantResponse>()
          .AddEndpointFilter<ValidationEndpointFilter<UpdateTenantRequest>>();
    }

    private static void MapUserEndpoints(WebApplication app)
    {
        app.MapGet("/users", async ([AsParameters] PageRequest page, TriagentDbContext db, CancellationToken ct) =>
        {
            var users = await db.Users.AsNoTracking().OrderBy(user => user.Email)
                .Select(user => new UserResponse(user.Id, user.Email, user.DisplayName, user.Role, user.IsActive, user.CreatedAt))
                .PaginateAsync(page, ct);
            return Results.Ok(users);
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .Produces<PageResult<UserResponse>>()
          .AddEndpointFilter<ValidationEndpointFilter<PageRequest>>();

        app.MapGet("/users/{id:guid}", async (Guid id, TriagentDbContext db, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            return user is null ? ApiProblemDetails.NotFound() : Results.Ok(ToUser(user));
        }).RequireAuthorization(AuthorizationPolicies.Admin);

        app.MapPost("/users", async (CreateUserRequest request, HttpContext context, TriagentDbContext db,
            IAuditLog audit, CancellationToken ct) =>
        {
            var email = request.Email!.Trim();
            if (await db.Users.AnyAsync(user => user.Email.ToUpper() == email.ToUpper(), ct))
                return Conflict("A user with that email already exists.");
            var user = new User
            {
                Id = Guid.CreateVersion7(), Email = email, DisplayName = request.DisplayName!.Trim(),
                Role = request.Role!, IsActive = true, CreatedAt = DateTimeOffset.UtcNow
            };
            user.PasswordHash = new PasswordHasher<User>().HashPassword(user, request.Password!);
            db.Users.Add(user);
            WriteAudit(context, audit, "user.created", "user", user.Id.ToString(), new { user.Role });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception)) { return Conflict("A user with that email already exists."); }
            return Results.Created($"/users/{user.Id}", ToUser(user));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .AddEndpointFilter<ValidationEndpointFilter<CreateUserRequest>>();

        app.MapPatch("/users/{id:guid}", async (Guid id, UpdateUserRequest request, HttpContext context,
            TriagentDbContext db, IAuditLog audit, CancellationToken ct) =>
        {
            var user = await db.Users.SingleOrDefaultAsync(row => row.Id == id, ct);
            if (user is null) return ApiProblemDetails.NotFound();
            if (request.DisplayName is not null) user.DisplayName = request.DisplayName.Trim();
            if (request.Role is not null) user.Role = request.Role;
            if (request.IsActive.HasValue) user.IsActive = request.IsActive.Value;
            WriteAudit(context, audit, "user.updated", "user", user.Id.ToString(), new { changed = true });
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToUser(user));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .AddEndpointFilter<ValidationEndpointFilter<UpdateUserRequest>>();
    }

    private static void MapAgentEndpoints(WebApplication app)
    {
        app.MapGet("/agents", async ([AsParameters] PageRequest page, TriagentDbContext db, CancellationToken ct) =>
        {
            var result = await db.Agents.AsNoTracking().OrderBy(agent => agent.Name).PaginateAsync(page, ct);
            return Results.Ok(new PageResult<AgentResponse>(result.Items.Select(ToAgent).ToArray(), result.Total, result.Page, result.PageSize));
        }).RequireAuthorization(AuthorizationPolicies.Operator)
          .Produces<PageResult<AgentResponse>>()
          .AddEndpointFilter<ValidationEndpointFilter<PageRequest>>();

        app.MapGet("/agents/{id:guid}", async (Guid id, TriagentDbContext db, CancellationToken ct) =>
        {
            var agent = await db.Agents.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            return agent is null ? ApiProblemDetails.NotFound() : Results.Ok(ToAgent(agent));
        }).RequireAuthorization(AuthorizationPolicies.Operator);

        app.MapPost("/agents", async (AgentRequest request, HttpContext context, TriagentDbContext db,
            IAuditLog audit, CancellationToken ct) =>
        {
            if (request.IsDefault && await db.Agents.AnyAsync(agent => agent.IsDefault, ct))
                return Conflict("A default agent already exists; update it before creating another.");
            var agent = new Agent { Id = Guid.CreateVersion7(), Name = request.Name!.Trim(), Description = request.Description ?? "",
                SystemPrompt = request.SystemPrompt!, Model = request.Model!, Temperature = request.Temperature,
                AllowedTools = request.AllowedTools!, IsDefault = request.IsDefault, IsEnabled = request.IsEnabled, Version = 1 };
            db.Agents.Add(agent);
            WriteAudit(context, audit, "agent.created", "agent", agent.Id.ToString(), new { agent.Version });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/agents/{agent.Id}", ToAgent(agent));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .AddEndpointFilter<ValidationEndpointFilter<AgentRequest>>();

        app.MapPut("/agents/{id:guid}", async (Guid id, AgentRequest request, HttpContext context,
            TriagentDbContext db, IAuditLog audit, CancellationToken ct) =>
        {
            var agent = await db.Agents.SingleOrDefaultAsync(row => row.Id == id, ct);
            if (agent is null) return ApiProblemDetails.NotFound();
            if (request.IsDefault && await db.Agents.AnyAsync(row => row.IsDefault && row.Id != agent.Id, ct))
                return Conflict("A default agent already exists; update it before selecting this one.");
            agent.Name = request.Name!.Trim(); agent.Description = request.Description ?? "";
            agent.SystemPrompt = request.SystemPrompt!; agent.Model = request.Model!; agent.Temperature = request.Temperature;
            agent.AllowedTools = request.AllowedTools!; agent.IsDefault = request.IsDefault; agent.IsEnabled = request.IsEnabled;
            agent.Version++;
            WriteAudit(context, audit, "agent.updated", "agent", agent.Id.ToString(), new { agent.Version });
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToAgent(agent));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .AddEndpointFilter<ValidationEndpointFilter<AgentRequest>>();
    }

    private static void MapKnowledgeBaseEndpoints(WebApplication app)
    {
        app.MapGet("/kb/articles", async ([AsParameters] PageRequest page, TriagentDbContext db, CancellationToken ct) =>
        {
            var result = await db.KbArticles.AsNoTracking().OrderBy(article => article.Title).PaginateAsync(page, ct);
            return Results.Ok(new PageResult<KnowledgeArticleResponse>(result.Items.Select(ToArticle).ToArray(), result.Total, result.Page, result.PageSize));
        }).RequireAuthorization(AuthorizationPolicies.Operator)
          .Produces<PageResult<KnowledgeArticleResponse>>()
          .AddEndpointFilter<ValidationEndpointFilter<PageRequest>>();

        app.MapGet("/kb/articles/{id:guid}", async (Guid id, TriagentDbContext db, CancellationToken ct) =>
        {
            var article = await db.KbArticles.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            return article is null ? ApiProblemDetails.NotFound() : Results.Ok(ToArticle(article));
        }).RequireAuthorization(AuthorizationPolicies.Operator);

        app.MapPost("/kb/articles", async (KbArticleRequest request, HttpContext context, TriagentDbContext db,
            IAuditLog audit, CancellationToken ct) =>
        {
            var article = new KbArticle { Id = Guid.CreateVersion7(), Title = request.Title!.Trim(), Body = request.Body!, Tags = request.Tags! };
            db.KbArticles.Add(article);
            WriteAudit(context, audit, "kb_article.created", "kb_article", article.Id.ToString(), new { changed = true });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/kb/articles/{article.Id}", ToArticle(article));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .AddEndpointFilter<ValidationEndpointFilter<KbArticleRequest>>();

        app.MapPut("/kb/articles/{id:guid}", async (Guid id, KbArticleRequest request, HttpContext context,
            TriagentDbContext db, IAuditLog audit, CancellationToken ct) =>
        {
            var article = await db.KbArticles.SingleOrDefaultAsync(row => row.Id == id, ct);
            if (article is null) return ApiProblemDetails.NotFound();
            article.Title = request.Title!.Trim(); article.Body = request.Body!; article.Tags = request.Tags!;
            WriteAudit(context, audit, "kb_article.updated", "kb_article", article.Id.ToString(), new { changed = true });
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToArticle(article));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .AddEndpointFilter<ValidationEndpointFilter<KbArticleRequest>>();

        app.MapDelete("/kb/articles/{id:guid}", async (Guid id, HttpContext context, TriagentDbContext db,
            IAuditLog audit, CancellationToken ct) =>
        {
            var article = await db.KbArticles.SingleOrDefaultAsync(row => row.Id == id, ct);
            if (article is null) return ApiProblemDetails.NotFound();
            db.KbArticles.Remove(article);
            WriteAudit(context, audit, "kb_article.deleted", "kb_article", article.Id.ToString(), new { changed = true });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization(AuthorizationPolicies.Admin);

        app.MapGet("/kb/search", async ([FromQuery] string q, int? topK, IKnowledgeBaseSearch knowledgeBaseSearch, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(q) || q.Length > KnowledgeBaseSearchLimits.MaxQueryLength ||
                topK is < 1 or > KnowledgeBaseSearchLimits.MaxTopK)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["q"] = [$"q is required (max {KnowledgeBaseSearchLimits.MaxQueryLength} characters) and topK must be between 1 and {KnowledgeBaseSearchLimits.MaxTopK}."]
                });
            }

            var hits = await knowledgeBaseSearch.SearchAsync(q, topK ?? KnowledgeBaseSearchLimits.DefaultTopK, ct);
            return Results.Ok(hits.Select(hit => ToArticle(hit)));
        }).RequireAuthorization(AuthorizationPolicies.Operator)
          .Produces<IReadOnlyList<KnowledgeArticleResponse>>();
    }

    private static void MapTicketEndpoints(WebApplication app)
    {
        app.MapGet("/tickets", async ([FromQuery] string? status, [FromQuery] string? category, [FromQuery] string? q, DateTimeOffset? from,
            DateTimeOffset? to, [AsParameters] PageRequest page, TriagentDbContext db, CancellationToken ct) =>
        {
            if (status is not null && status is not ("New" or "Triaging" or "AwaitingApproval" or "Resolved" or "Escalated" or "Failed") ||
                category?.Length > 80 || q?.Length > 300 || from > to)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["filters"] = ["Ticket filters are invalid or exceed their supported range."] });
            var query = db.Tickets.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(ticket => ticket.Status == status);
            if (!string.IsNullOrWhiteSpace(category)) query = query.Where(ticket => ticket.Category == category);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(ticket => ticket.Subject.Contains(q) || ticket.Body.Contains(q));
            if (from.HasValue) query = query.Where(ticket => ticket.CreatedAt >= from.Value);
            if (to.HasValue) query = query.Where(ticket => ticket.CreatedAt <= to.Value);
            var result = await query.OrderByDescending(ticket => ticket.CreatedAt).ThenByDescending(ticket => ticket.Id).PaginateAsync(page, ct);
            return Results.Ok(new PageResult<TicketResponse>(result.Items.Select(ToTicket).ToArray(), result.Total, result.Page, result.PageSize));
        }).RequireAuthorization(AuthorizationPolicies.Viewer)
          .Produces<PageResult<TicketResponse>>()
          .AddEndpointFilter<ValidationEndpointFilter<PageRequest>>();

        app.MapGet("/tickets/{id:guid}", async (Guid id, TriagentDbContext db, CancellationToken ct) =>
        {
            var ticket = await db.Tickets.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            if (ticket is null) return ApiProblemDetails.NotFound();
            var latestExecution = await db.Executions.AsNoTracking().Where(row => row.TicketId == id)
                .OrderByDescending(row => row.CreatedAt).Select(row => (TicketExecutionSummary?)new(row.Id, row.Status, row.Outcome, row.CreatedAt))
                .FirstOrDefaultAsync(ct);
            return Results.Ok(new TicketDetailResponse(ToTicket(ticket), latestExecution));
        }).RequireAuthorization(AuthorizationPolicies.Viewer)
          .Produces<TicketDetailResponse>()
          .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("/tickets", async (CreateTicketRequest request, HttpContext context, TriagentDbContext db,
            IAuditLog audit, CancellationToken ct) =>
        {
            var ticket = new Ticket { Id = Guid.CreateVersion7(), ExternalId = request.ExternalId?.Trim(), Source = "manual",
                Subject = request.Subject!.Trim(), Body = request.Body!, CustomerEmail = request.CustomerEmail!.Trim(),
                Category = request.Category, Priority = request.Priority, Status = "New", CreatedAt = TimeProvider.System.GetUtcNow(), UpdatedAt = TimeProvider.System.GetUtcNow() };
            db.Tickets.Add(ticket);
            WriteAudit(context, audit, "ticket.created", "ticket", ticket.Id.ToString(), new { changed = true });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception)) { return Conflict("A ticket with that externalId already exists."); }
            return Results.Created($"/tickets/{ticket.Id}", ToTicket(ticket));
        }).RequireAuthorization(AuthorizationPolicies.Operator)
          .AddEndpointFilter<ValidationEndpointFilter<CreateTicketRequest>>();

        app.MapPost("/tickets/import", async ([FromForm] IFormFile? file, HttpContext context,
            TriagentDbContext db, IAuditLog audit, CancellationToken ct) =>
        {
            if (file is null || file.Length is 0 or > MaxImportBytes)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Upload a non-empty JSONL file no larger than 5 MiB."] });
            using var reader = new StreamReader(file.OpenReadStream());
            var staged = new List<Ticket>();
            var inputIds = new HashSet<string>(StringComparer.Ordinal);
            var lineNumber = 0;
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                lineNumber++;
                if (lineNumber > MaxImportRows) return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [$"Import limit is {MaxImportRows} rows."] });
                if (string.IsNullOrWhiteSpace(line)) continue;
                ImportTicketLine? item;
                try { item = JsonSerializer.Deserialize<ImportTicketLine>(line, JsonOptions); }
                catch (JsonException) { return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [$"Line {lineNumber} is invalid JSON."] }); }
                if (item is null || string.IsNullOrWhiteSpace(item.ExternalId) || item.ExternalId.Length > 160 ||
                    string.IsNullOrWhiteSpace(item.Subject) || item.Subject.Length > 500 || string.IsNullOrWhiteSpace(item.Body) || item.Body.Length > 20000 ||
                    item.CustomerEmail is null || item.CustomerEmail.Length > 256 ||
                    !System.Net.Mail.MailAddress.TryCreate(item.CustomerEmail, out var parsedEmail) || !string.Equals(parsedEmail!.Address, item.CustomerEmail.Trim(), StringComparison.OrdinalIgnoreCase))
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [$"Line {lineNumber} has invalid ticket fields."] });
                var externalId = item.ExternalId.Trim();
                if (!inputIds.Add(externalId) || await db.Tickets.AnyAsync(ticket => ticket.ExternalId == externalId, ct)) continue;
                staged.Add(new Ticket { Id = Guid.CreateVersion7(), ExternalId = externalId, Source = "import", Subject = item.Subject.Trim(),
                    Body = item.Body, CustomerEmail = item.CustomerEmail.Trim(), Status = "New", CreatedAt = item.CreatedAt ?? TimeProvider.System.GetUtcNow(), UpdatedAt = TimeProvider.System.GetUtcNow() });
            }
            foreach (var ticket in staged)
            {
                db.Tickets.Add(ticket);
                WriteAudit(context, audit, "ticket.imported", "ticket", ticket.Id.ToString(), new { changed = true });
            }
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception)) { return Conflict("An imported externalId was added concurrently; retry the import."); }
            return Results.Ok(new { imported = staged.Count, skipped = inputIds.Count - staged.Count });
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .DisableAntiforgery()
          .WithMetadata(new RequestSizeLimitAttribute(MaxImportBytes), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxImportBytes });
    }

    private static void MapToolPolicyEndpoints(WebApplication app)
    {
        app.MapGet("/tools", async (TriagentDbContext db, CancellationToken ct) =>
        {
            var policies = (await db.ToolPolicies.AsNoTracking().ToListAsync(ct))
                .ToDictionary(policy => policy.ToolName, StringComparer.Ordinal);
            var tools = ToolRegistry.All.Select(tool => ToToolRegistryItem(tool, policies.GetValueOrDefault(tool.Name))).ToArray();
            return Results.Ok(tools);
        }).RequireAuthorization(AuthorizationPolicies.Operator)
          .Produces<ToolRegistryItemResponse[]>();

        app.MapPut("/tool-policies/{toolName}", async (string toolName, ToolPolicyRequest request, HttpContext context,
            TriagentDbContext db, IAuditLog audit, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(toolName) || toolName.Length > 128 || !System.Text.RegularExpressions.Regex.IsMatch(toolName, "^[a-z][a-z0-9_.-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["toolName"] = ["Tool name is invalid."] });
            var policy = await db.ToolPolicies.SingleOrDefaultAsync(row => row.ToolName == toolName, ct);
            var created = policy is null;
            if (policy is null)
            {
                policy = new ToolPolicy { Id = Guid.CreateVersion7(), ToolName = toolName };
                db.ToolPolicies.Add(policy);
            }
            policy.Enabled = request.Enabled;
            policy.RequiresApprovalOverride = request.RequiresApprovalOverride;
            policy.MaxPerHour = request.MaxPerHour;
            policy.UpdatedAt = TimeProvider.System.GetUtcNow();
            WriteAudit(context, audit, created ? "tool_policy.created" : "tool_policy.updated", "tool_policy", policy.Id.ToString(), new { toolName });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new ToolPolicyResponse(policy.Id, policy.ToolName, policy.Enabled, policy.RequiresApprovalOverride, policy.MaxPerHour, policy.UpdatedAt));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .AddEndpointFilter<ValidationEndpointFilter<ToolPolicyRequest>>();
    }

    private static void WriteAudit(HttpContext context, IAuditLog audit, string action, string entityType, string entityId, object summary)
    {
        var actorId = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actorId)) throw new InvalidOperationException("An authenticated user identifier is required for audit writes.");
        var correlationId = context.Response.Headers["X-Correlation-Id"].FirstOrDefault() ?? context.TraceIdentifier;
        audit.Write(new AuditWriteRequest(AuditActorType.User, actorId, action, entityType, entityId, correlationId,
            Summary: JsonSerializer.SerializeToElement(summary, JsonOptions)));
    }

    private static Guid RequireTenant(ITenantContext tenantContext) => tenantContext.TenantId
        ?? throw new InvalidOperationException("An authenticated tenant context is required.");

    private static JsonDocument SerializeTenantSettings(TenantSettings settings) => JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["auto_run_on_intake"] = settings.AutoRunOnIntake,
        ["auto_send_replies"] = settings.AutoSendReplies,
        ["auto_send_categories"] = settings.AutoSendCategories,
        ["classify_confidence_min"] = settings.ClassifyConfidenceMin,
        ["auto_send_confidence_min"] = settings.AutoSendConfidenceMin,
        ["four_eyes_required"] = settings.FourEyesRequired,
        ["approval_ttl_hours"] = settings.ApprovalTtlHours,
        ["refund_max_amount"] = settings.RefundMaxAmount,
        ["credit_max_amount"] = settings.CreditMaxAmount,
        ["refund_velocity_max_24h"] = settings.RefundVelocityMax24H
    }));

    private static bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
    private static IResult Conflict(string detail) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: detail);
    private static TenantResponse ToTenant(Tenant tenant) => new(tenant.Id, tenant.Name, tenant.Slug,
        TenantSettings.FromStoredJson(tenant.Settings.RootElement), tenant.CreatedAt);
    private static UserResponse ToUser(User user) => new(user.Id, user.Email, user.DisplayName, user.Role, user.IsActive, user.CreatedAt);
    private static AgentResponse ToAgent(Agent agent) => new(agent.Id, agent.Name, agent.Description, agent.SystemPrompt,
        agent.Model, agent.Temperature, agent.AllowedTools, agent.IsDefault, agent.IsEnabled, agent.Version, agent.UpdatedAt);
    private static KnowledgeArticleResponse ToArticle(KbArticle article) => new(article.Id, article.Title, article.Body, article.Tags, article.UpdatedAt);
    private static KnowledgeArticleResponse ToArticle(KnowledgeBaseHit article) => new(article.Id, article.Title, article.Body, article.Tags, article.UpdatedAt);
    private static TicketResponse ToTicket(Ticket ticket) => new(ticket.Id, ticket.ExternalId, ticket.Source, ticket.Subject, ticket.Body,
        ticket.CustomerEmail, ticket.Status, ticket.Category, ticket.Priority, ticket.CreatedAt, ticket.UpdatedAt);

    private static ToolRegistryItemResponse ToToolRegistryItem(ToolDefinition tool, ToolPolicy? policy)
    {
        using var schema = JsonDocument.Parse(tool.ArgsSchemaJson);
        return new ToolRegistryItemResponse(
            tool.Name,
            tool.Connector,
            tool.Risk,
            tool.PlanEligible,
            tool.Description,
            schema.RootElement.Clone(),
            policy?.Enabled ?? true,
            tool.RequiresApprovalByDefault || policy?.RequiresApprovalOverride == true,
            policy?.RequiresApprovalOverride,
            policy?.MaxPerHour,
            policy?.UpdatedAt);
    }

    private sealed record ToolPolicyResponse(Guid Id, string ToolName, bool Enabled, bool? RequiresApprovalOverride, int? MaxPerHour, DateTimeOffset UpdatedAt);
}

public sealed record TenantResponse(Guid Id, string Name, string Slug, TenantSettings Settings, DateTimeOffset CreatedAt);
public sealed record UserResponse(Guid Id, string Email, string DisplayName, string Role, bool IsActive, DateTimeOffset CreatedAt);
public sealed record AgentResponse(Guid Id, string Name, string? Description, string SystemPrompt, string Model,
    decimal Temperature, string[] AllowedTools, bool IsDefault, bool IsEnabled, int Version, DateTimeOffset UpdatedAt);
public sealed record KnowledgeArticleResponse(Guid Id, string Title, string Body, string[] Tags, DateTimeOffset UpdatedAt);
public sealed record TicketResponse(Guid Id, string? ExternalId, string Source, string Subject, string Body, string CustomerEmail,
    string Status, string? Category, string? Priority, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record TicketExecutionSummary(Guid Id, string Status, string Outcome, DateTimeOffset CreatedAt);
public sealed record TicketDetailResponse(TicketResponse Ticket, TicketExecutionSummary? LatestExecution);
public sealed record ToolRegistryItemResponse(string Name, string Connector, string Risk, bool PlanEligible, string Description,
    JsonElement ArgsSchema, bool Enabled, bool RequiresApproval, bool? RequiresApprovalOverride, int? MaxPerHour, DateTimeOffset? PolicyUpdatedAt);
