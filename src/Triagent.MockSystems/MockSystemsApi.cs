using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.OpenApi;

namespace Triagent.MockSystems;

public static class MockSystemsApi
{
    public static WebApplication Configure(string[] args, Action<WebApplicationBuilder>? configureBuilder = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
        builder.Services.AddSingleton<MockSystemsState>();
        builder.Services.AddOpenApi();
        configureBuilder?.Invoke(builder);
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/admin", StringComparison.OrdinalIgnoreCase) || context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)) { await next(); return; }
            var faults = context.RequestServices.GetRequiredService<MockSystemsState>().Faults;
            if (faults.LatencyMs > 0) await Task.Delay(faults.LatencyMs, context.RequestAborted);
            if (faults.Outage || Random.Shared.NextDouble() < faults.ErrorRate) { context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable; await context.Response.WriteAsJsonAsync(new { error = "simulated_connector_outage" }, context.RequestAborted); return; }
            await next();
        });
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" })).WithTags("Health");
        app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" })).WithTags("Health");
        app.MapPost("/admin/reset", (MockSystemsState state) => { state.Reset(); return Results.Ok(state.Snapshot()); }).WithTags("Admin");
        app.MapGet("/admin/state", (MockSystemsState state) => Results.Ok(state.Snapshot())).WithTags("Admin");
        app.MapPost("/admin/faults", (FaultSettingsRequest request, MockSystemsState state) =>
        {
            if (request.LatencyMs is < 0 or > 30_000 || request.ErrorRate is < 0 or > 1) return Results.ValidationProblem(new Dictionary<string, string[]> { ["faults"] = ["latencyMs must be 0–30000 and errorRate must be 0–1."] });
            var faults = new FaultSettings(request.LatencyMs, request.ErrorRate, request.Outage); state.SetFaults(faults); return Results.Ok(faults);
        }).WithTags("Admin");
        app.MapGet("/admin/emails", (MockSystemsState state) => Results.Ok(state.Emails)).WithTags("Admin");

        var api = app.MapGroup("/api/{tenant}").WithTags("MockSystems");
        api.MapGet("/crm/customers", (string tenant, MockSystemsState state) => TenantExists(tenant, state) ? Results.Ok(state.Customers(tenant)) : Results.NotFound()).Produces<IReadOnlyList<Customer>>();
        api.MapGet("/crm/customers/by-email/{email}", (string tenant, string email, MockSystemsState state) => TenantExists(tenant, state) ? state.FindCustomer(tenant, email) is { } customer ? Results.Ok(customer) : Results.NotFound() : Results.NotFound()).Produces<Customer>();
        api.MapGet("/crm/customers/{id}", (string tenant, string id, MockSystemsState state) => TenantExists(tenant, state) ? state.Customers(tenant).FirstOrDefault(x => x.Id == id) is { } customer ? Results.Ok(customer) : Results.NotFound() : Results.NotFound()).Produces<Customer>();
        api.MapGet("/billing/products", (string tenant, MockSystemsState state) => TenantExists(tenant, state) ? Results.Ok(state.Products(tenant)) : Results.NotFound()).Produces<IReadOnlyList<Product>>();
        api.MapGet("/billing/orders", (string tenant, string? customerId, int? limit, MockSystemsState state) => TenantExists(tenant, state) ? Results.Ok(state.Orders(tenant, customerId, limit is > 0 and <= 10 ? limit : null)) : Results.NotFound()).Produces<IReadOnlyList<Order>>();
        api.MapGet("/billing/orders/{id}", (string tenant, string id, MockSystemsState state) => TenantExists(tenant, state) ? state.Orders(tenant).FirstOrDefault(x => x.Id == id) is { } order ? Results.Ok(order) : Results.NotFound() : Results.NotFound()).Produces<Order>();
        api.MapPost("/billing/orders/{id}/refunds", (string tenant, string id, RefundRequest request, HttpRequest http, MockSystemsState state) =>
        {
            if (!TenantExists(tenant, state)) return Results.NotFound();
            try { var (result, duplicate) = state.ApplyBilling(tenant, http.Headers["Idempotency-Key"].ToString(), "refund", id, request.Amount, request.ReasonCode); return duplicate ? Results.Ok(result) : Results.Created($"/api/{tenant}/billing/orders/{id}", result); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
            catch (InvalidOperationException exception) { return Results.UnprocessableEntity(new { error = exception.Message }); }
        }).WithName("IssueMockRefund").Produces<BillingResult>(StatusCodes.Status200OK).Produces<BillingResult>(StatusCodes.Status201Created);
        api.MapGet("/billing/subscriptions", (string tenant, string? customerId, MockSystemsState state) => TenantExists(tenant, state) ? Results.Ok(state.Subscriptions(tenant, customerId)) : Results.NotFound()).Produces<IReadOnlyList<Subscription>>();
        api.MapGet("/billing/subscriptions/{id}", (string tenant, string id, MockSystemsState state) => TenantExists(tenant, state) ? state.Subscriptions(tenant).FirstOrDefault(x => x.Id == id) is { } subscription ? Results.Ok(subscription) : Results.NotFound() : Results.NotFound()).Produces<Subscription>();
        api.MapPost("/billing/subscriptions/{id}/cancellations", (string tenant, string id, CancellationRequest request, HttpRequest http, MockSystemsState state) => BillingWrite(tenant, id, "cancel_subscription", 0m, request.ReasonCode, request.Effective, http, state)).Produces<BillingResult>(StatusCodes.Status200OK).Produces<BillingResult>(StatusCodes.Status201Created);
        api.MapPost("/billing/customers/{id}/credits", (string tenant, string id, CreditRequest request, HttpRequest http, MockSystemsState state) => BillingWrite(tenant, id, "credit", request.Amount, request.ReasonCode, null, http, state)).Produces<BillingResult>(StatusCodes.Status200OK).Produces<BillingResult>(StatusCodes.Status201Created);
        api.MapGet("/helpdesk/tickets", (string tenant, MockSystemsState state) => TenantExists(tenant, state) ? Results.Ok(state.Tickets(tenant)) : Results.NotFound()).Produces<IReadOnlyList<Ticket>>();
        api.MapPost("/helpdesk/tickets", (string tenant, ImportTicketRequest request, MockSystemsState state) => !TenantExists(tenant, state) ? Results.NotFound() : Results.Ok(state.ImportTicket(tenant, request.ExternalId, request.CustomerEmail, request.Subject))).Produces<Ticket>();
        api.MapGet("/helpdesk/tickets/{id}", (string tenant, string id, MockSystemsState state) => TenantExists(tenant, state) ? state.Tickets(tenant).FirstOrDefault(x => x.Id == id) is { } ticket ? Results.Ok(ticket) : Results.NotFound() : Results.NotFound()).Produces<Ticket>();
        api.MapPut("/helpdesk/tickets/{id}", (string tenant, string id, UpdateTicketRequest request, HttpRequest http, MockSystemsState state) =>
            !TenantExists(tenant, state) ? Results.NotFound() : HelpdeskWrite(() => state.UpdateTicket(tenant, id, request.Status, request.Priority, request.AddTags, OptionalIdempotencyKey(http)))).Produces<Ticket>();
        api.MapPost("/helpdesk/tickets/{id}/notes", (string tenant, string id, MessageRequest request, HttpRequest http, MockSystemsState state) =>
            !TenantExists(tenant, state) ? Results.NotFound() : HelpdeskWrite(() => state.AddNote(tenant, id, request.Body, OptionalIdempotencyKey(http)))).Produces<Ticket>();
        api.MapPost("/helpdesk/tickets/{id}/replies", (string tenant, string id, MessageRequest request, HttpRequest http, MockSystemsState state) =>
            !TenantExists(tenant, state) ? Results.NotFound() : HelpdeskWrite(() => state.AddReply(tenant, id, request.Body, OptionalIdempotencyKey(http)))).Produces<Ticket>();
        api.MapPost("/email/send", (string tenant, EmailRequest request, HttpRequest http, MockSystemsState state) =>
        {
            if (!TenantExists(tenant, state)) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(request.To) || !request.To.EndsWith(".test", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Only synthetic .test recipients are accepted." });
            try { return Results.Accepted(value: state.SendEmail(tenant, request.To, request.Subject, request.Body, OptionalIdempotencyKey(http))); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
            catch (InvalidOperationException exception) { return Results.UnprocessableEntity(new { error = exception.Message }); }
        }).WithTags("Email").Produces<EmailMessage>(StatusCodes.Status202Accepted);
        app.MapOpenApi().WithTags("OpenAPI");
        return app;
    }

    private static bool TenantExists(string tenant, MockSystemsState state) => state.TenantNames.Contains(tenant, StringComparer.Ordinal);
    private static string? OptionalIdempotencyKey(HttpRequest request)
    {
        var value = request.Headers["Idempotency-Key"].ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
    private static IResult HelpdeskWrite(Func<Ticket?> write)
    {
        try { return write() is { } ticket ? Results.Ok(ticket) : Results.NotFound(); }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
        catch (InvalidOperationException exception) { return Results.UnprocessableEntity(new { error = exception.Message }); }
    }
    private static IResult BillingWrite(string tenant, string id, string operation, decimal amount, string reasonCode, string? effective, HttpRequest request, MockSystemsState state)
    {
        if (!TenantExists(tenant, state)) return Results.NotFound();
        try { var (result, duplicate) = state.ApplyBilling(tenant, request.Headers["Idempotency-Key"].ToString(), operation, id, amount, reasonCode, effective); return duplicate ? Results.Ok(result) : Results.Created($"/api/{tenant}/billing/{id}", result); }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
        catch (InvalidOperationException exception) { return Results.UnprocessableEntity(new { error = exception.Message }); }
    }
    private sealed record FaultSettingsRequest(int LatencyMs, double ErrorRate, bool Outage);
    private sealed record RefundRequest(decimal Amount, string Currency = "USD", string ReasonCode = "other");
    private sealed record CreditRequest(decimal Amount, string Currency = "USD", string ReasonCode = "other");
    private sealed record CancellationRequest(string Effective = "period_end", string ReasonCode = "other");
    private sealed record UpdateTicketRequest(string? Status, string? Priority, string[]? AddTags);
    private sealed record ImportTicketRequest(string ExternalId, string CustomerEmail, string Subject);
    private sealed record MessageRequest(string Body);
    private sealed record EmailRequest(string To, string Subject, string Body);
}
