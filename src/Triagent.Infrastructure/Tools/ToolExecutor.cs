using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Triagent.Application.Connectors;
using Triagent.Application.Llm;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Tools;

public sealed class ToolExecutor(
    TriagentDbContext db,
    IConnectorFactory connectorFactory,
    IKnowledgeBaseSearch knowledgeBaseSearch,
    IConfiguration configuration,
    ITenantContext tenantContext,
    ILogger<ToolExecutor> logger) : IToolExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };
    private static readonly TimeSpan ConnectorTimeout = TimeSpan.FromSeconds(10);

    public async Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement args, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(toolName) || !ToolRegistry.TryGet(toolName, out var definition))
            return ToolExecutionResult.UnknownTool(toolName ?? string.Empty);

        // Safe by default until the M4 tool gateway exists: WriteMedium and WriteHigh never execute here.
        if (definition.RequiresApprovalByDefault) return ToolExecutionResult.NotEnabledYet(definition);

        if (args.ValueKind == JsonValueKind.Undefined)
            return ToolExecutionResult.InvalidArguments(definition, ["$: tool arguments must be provided as a JSON value."]);

        var validationErrors = LlmJsonSchemaValidator.Validate(args.GetRawText(), definition.ArgsSchemaJson);
        if (validationErrors.Count > 0) return ToolExecutionResult.InvalidArguments(definition, validationErrors);

        if (tenantContext.TenantId is null)
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.TenantRequired, "A tenant context is required before calling a tool.");

        try
        {
            return definition.Name switch
            {
                "crm.find_customer" => await FindCustomerAsync(definition, args, cancellationToken),
                "billing.get_orders" => await GetOrdersAsync(definition, args, cancellationToken),
                "billing.get_subscription" => await GetSubscriptionAsync(definition, args, cancellationToken),
                "helpdesk.get_ticket" => await GetTicketAsync(definition, args, cancellationToken),
                "kb.search" => await SearchKnowledgeBaseAsync(definition, args, cancellationToken),
                "helpdesk.add_internal_note" => await AddInternalNoteAsync(definition, args, cancellationToken),
                "helpdesk.update_ticket" => await UpdateTicketAsync(definition, args, cancellationToken),
                _ => throw new InvalidOperationException($"Registered tool '{definition.Name}' has no executor.")
            };
        }
        catch (JsonException)
        {
            return ToolExecutionResult.InvalidArguments(definition, ["$: tool arguments could not be read."]);
        }
    }

    private async Task<ToolExecutionResult> FindCustomerAsync(ToolDefinition definition, JsonElement args, CancellationToken cancellationToken)
    {
        var input = Deserialize<EmailArgs>(args);
        return await WithConnectorAsync(definition, "crm", async (connector, tenantSlug, ct) =>
        {
            var customer = await new CrmConnector(connector, tenantSlug).FindCustomerAsync(input.Email, ct);
            return customer is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, customer);
        }, cancellationToken);
    }

    private async Task<ToolExecutionResult> GetOrdersAsync(ToolDefinition definition, JsonElement args, CancellationToken cancellationToken)
    {
        var input = Deserialize<OrdersArgs>(args);
        return await WithConnectorAsync(definition, "billing", async (connector, tenantSlug, ct) =>
        {
            var orders = await new BillingConnector(connector, tenantSlug).GetOrdersAsync(input.CustomerId, input.Limit ?? 10, ct);
            return ToolExecutionResult.Ok(definition, orders);
        }, cancellationToken);
    }

    private async Task<ToolExecutionResult> GetSubscriptionAsync(ToolDefinition definition, JsonElement args, CancellationToken cancellationToken)
    {
        var input = Deserialize<CustomerArgs>(args);
        return await WithConnectorAsync(definition, "billing", async (connector, tenantSlug, ct) =>
        {
            var subscription = await new BillingConnector(connector, tenantSlug).GetSubscriptionAsync(input.CustomerId, ct);
            return subscription is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, subscription);
        }, cancellationToken);
    }

    private async Task<ToolExecutionResult> GetTicketAsync(ToolDefinition definition, JsonElement args, CancellationToken cancellationToken)
    {
        var input = Deserialize<TicketArgs>(args);
        return await WithConnectorAsync(definition, "helpdesk", async (connector, tenantSlug, ct) =>
        {
            var ticket = await new HelpdeskConnector(connector, tenantSlug).GetTicketAsync(input.TicketId, ct);
            return ticket is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, ticket);
        }, cancellationToken);
    }

    private async Task<ToolExecutionResult> SearchKnowledgeBaseAsync(ToolDefinition definition, JsonElement args, CancellationToken cancellationToken)
    {
        var input = Deserialize<KbSearchArgs>(args);
        try
        {
            var hits = await knowledgeBaseSearch.SearchAsync(input.Query, input.TopK ?? KnowledgeBaseSearchLimits.DefaultTopK, cancellationToken);
            return ToolExecutionResult.Ok(definition, hits);
        }
        catch (ArgumentException exception)
        {
            return ToolExecutionResult.InvalidArguments(definition, [exception.Message]);
        }
    }

    private async Task<ToolExecutionResult> AddInternalNoteAsync(ToolDefinition definition, JsonElement args, CancellationToken cancellationToken)
    {
        var input = Deserialize<NoteArgs>(args);
        return await WithConnectorAsync(definition, "helpdesk", async (connector, tenantSlug, ct) =>
        {
            var ticket = await new HelpdeskConnector(connector, tenantSlug).AddInternalNoteAsync(input.TicketId, input.Note, ct);
            return ticket is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, ticket);
        }, cancellationToken);
    }

    private async Task<ToolExecutionResult> UpdateTicketAsync(ToolDefinition definition, JsonElement args, CancellationToken cancellationToken)
    {
        var input = Deserialize<UpdateTicketArgs>(args);
        return await WithConnectorAsync(definition, "helpdesk", async (connector, tenantSlug, ct) =>
        {
            var ticket = await new HelpdeskConnector(connector, tenantSlug).UpdateTicketAsync(
                input.TicketId, input.Status, input.Priority, input.AddTags, ct);
            return ticket is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, ticket);
        }, cancellationToken);
    }

    private async Task<ToolExecutionResult> WithConnectorAsync(
        ToolDefinition definition,
        string kind,
        Func<IConnector, string, CancellationToken, Task<ToolExecutionResult>> execute,
        CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId;
        if (tenantId is null)
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.TenantRequired, "A tenant context is required before calling a tool.");

        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(row => row.Id == tenantId.Value, cancellationToken);
        if (tenant is null)
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.TenantRequired, "The tenant context is not valid.");

        var connectorRow = await db.Connectors.AsNoTracking().SingleOrDefaultAsync(row => row.Kind == kind, cancellationToken);
        if (connectorRow is null || !connectorRow.IsEnabled || !IsUsableConnectorBaseAddress(connectorRow.BaseUrl, out var baseAddress))
            return ToolExecutionResult.NotConfigured(definition, kind);

        IConnector? connector = null;
        try
        {
            connector = connectorFactory.Create(
                $"tool-{kind}",
                baseAddress,
                ConnectorTimeout,
                configuration.GetValue<bool>("Connectors:AllowPrivateNetworks"),
                maxRetries: 2);
            return await execute(connector, tenant.Slug, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Tool {Tool} connector call was cancelled before completion.", definition.Name);
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.ConnectorUnavailable, "Connector call failed.");
        }
        catch (ConnectorResponseException exception)
        {
            logger.LogWarning("Tool {Tool} connector call returned HTTP {StatusCode}.", definition.Name, (int)exception.StatusCode);
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.ConnectorError,
                $"Connector returned HTTP {(int)exception.StatusCode}.");
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException or InvalidOperationException or JsonException or UriFormatException or NotSupportedException or ArgumentException)
        {
            logger.LogWarning("Tool {Tool} connector call failed ({ExceptionType}).", definition.Name, exception.GetType().Name);
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.ConnectorUnavailable, "Connector call failed.");
        }
        finally
        {
            connector?.Dispose();
        }
    }

    private static bool IsUsableConnectorBaseAddress(string baseUrl, out Uri baseAddress)
    {
        if (Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
            && string.IsNullOrEmpty(parsed.UserInfo))
        {
            baseAddress = parsed;
            return true;
        }

        baseAddress = null!;
        return false;
    }

    private static T Deserialize<T>(JsonElement args) where T : class =>
        JsonSerializer.Deserialize<T>(args.GetRawText(), JsonOptions)
        ?? throw new InvalidOperationException("Tool arguments could not be deserialized.");

    private sealed record EmailArgs(string Email);
    private sealed record OrdersArgs(string CustomerId, int? Limit);
    private sealed record CustomerArgs(string CustomerId);
    private sealed record TicketArgs(string TicketId);
    private sealed record KbSearchArgs(string Query, int? TopK);
    private sealed record NoteArgs(string TicketId, string Note);
    private sealed record UpdateTicketArgs(string TicketId, string? Status, string? Priority, string[]? AddTags);
}
