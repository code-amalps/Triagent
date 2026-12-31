using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Triagent.Application.Auditing;
using Triagent.Application.Connectors;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Tools;

/// <summary>
/// The single entry point for every tool call (docs/03 "Only path to connectors", docs/06 section 4).
/// Pipeline: registry/allowlist -> JSON schema -> tenant check -> semantic ownership binding -> policy
/// -> approval proof -> idempotency hook -> execute -> audit. Every outcome is audited as tool.executed.
/// </summary>
public sealed class ToolGateway(
    TriagentDbContext db,
    IConnectorFactory connectorFactory,
    IKnowledgeBaseSearch knowledgeBaseSearch,
    IConfiguration configuration,
    ITenantContext tenantContext,
    IAuditLog audit,
    ILogger<ToolGateway> logger,
    TimeProvider? timeProvider = null) : IToolGateway
{
    private const string ActorId = "tool-gateway";
    private const int MaxExplicitIdempotencyKeyLength = 200;

    /// <summary>
    /// A crashed worker can leave an InProgress record behind after the connector may already have applied the effect.
    /// After this lease, a retry with the same key takes over the record and re-sends the same Idempotency-Key so a
    /// provider that honours it returns the stored response instead of applying a second effect.
    /// </summary>
    public static TimeSpan InProgressLeaseDuration { get; } = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };
    private static readonly JsonSerializerOptions ResultJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan ConnectorTimeout = TimeSpan.FromSeconds(10);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement args, ToolInvocationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var name = toolName ?? string.Empty;
        var outcome = await ExecuteCoreAsync(name, args, context, cancellationToken);
        WriteAudit(name, outcome.Result, context, outcome.ApprovalId);
        return outcome.Result;
    }

    public static string ComputeIdempotencyKey(Guid tenantId, Guid executionId, int stepSeq, string toolName, string argsHash)
    {
        var input = $"{tenantId:D}|{executionId:D}|{stepSeq}|{toolName}|{argsHash}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    private async Task<GatewayOutcome> ExecuteCoreAsync(string toolName, JsonElement args, ToolInvocationContext context,
        CancellationToken cancellationToken)
    {
        // 1. Registry / allowlist: only code-defined tools exist. Anything else is blocked with POL-001.
        if (string.IsNullOrWhiteSpace(toolName) || !ToolRegistry.TryGet(toolName, out var definition))
            return ToolExecutionResult.UnknownTool(toolName, [PolicyRuleIds.UnknownTool]);

        // 2. JSON schema, before any tenant or connector lookup.
        if (args.ValueKind == JsonValueKind.Undefined)
            return ToolExecutionResult.InvalidArguments(definition, ["$: tool arguments must be provided as a JSON value."]);
        var validationErrors = LlmJsonSchemaValidator.Validate(args.GetRawText(), definition.ArgsSchemaJson);
        if (validationErrors.Count > 0) return ToolExecutionResult.InvalidArguments(definition, validationErrors);

        // 3. Tenant context and tenant row.
        var tenantId = tenantContext.TenantId;
        if (tenantId is null)
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.TenantRequired, "A tenant context is required before calling a tool.");
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(row => row.Id == tenantId.Value, cancellationToken);
        if (tenant is null)
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.TenantRequired, "The tenant context is not valid.");

        // Tenant thresholds and tool policies are loaded from the tenant's own rows so callers cannot
        // bypass POL-002/POL-004 or relax approval requirements by supplying a weaker PolicyContext.
        var now = _timeProvider.GetUtcNow();
        var toolPolicies = (await db.ToolPolicies.AsNoTracking()
                .Where(row => row.TenantId == tenant.Id).ToListAsync(cancellationToken))
            .GroupBy(row => row.ToolName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var policyContext = context.Policy with
        {
            Now = now,
            Settings = PolicySettings.FromJson(tenant.Settings?.RootElement),
            ToolPolicies = toolPolicies
        };

        // Effective phase allowlist (POL-003). Callers supply the code-chosen lookup/housekeeping tools,
        // the agent snapshot allowlist for planned actions, and allowlist + reply tool for the reply stage.
        if (!policyContext.AllowedTools.Contains(definition.Name, StringComparer.Ordinal))
            return ToolExecutionResult.Blocked(definition, [PolicyRuleIds.ToolNotAllowed], "The tool is not in the agent's allowed tools.");

        var action = new PolicyAction(definition.Name, args);

        // 4. Semantic ownership binding (POL-010 / POL-020 / POL-030), before policy and before any idempotency or connector effect.
        var ownership = PolicyEngine.ValidateOwnership(action, policyContext);
        if (ownership.Decision == PolicyDecisions.Block)
            return ToolExecutionResult.Blocked(definition, ownership.RuleIds, ownership.Reason ?? "The action failed semantic ownership validation.");

        // 5. Policy engine: tenant enablement, caps, windows, order status, velocity, rate limits, approval requirements.
        var evaluation = PolicyEngine.Evaluate(action, policyContext);
        if (evaluation.Decision == PolicyDecisions.Block)
            return ToolExecutionResult.Blocked(definition, evaluation.RuleIds, evaluation.Reason ?? "The action is blocked by policy.");

        var argsHash = ApprovalArgsHash.Compute(definition.Name, args);
        Guid? acceptedApprovalId = null;
        if (evaluation.Decision == PolicyDecisions.RequireApproval)
        {
            var proof = context.Approval;
            if (proof is null || !proof.IsValidFor(definition.Name, argsHash, now, context.ExecutionId))
                return ToolExecutionResult.ApprovalRequired(definition, evaluation.RuleIds,
                    proof is null
                        ? "The action requires approval and no approval proof was supplied."
                        : "The approval proof is not valid for this tool, arguments, execution or time.");
            acceptedApprovalId = proof.ApprovalId;
        }

        var isWrite = definition.Risk is ToolRiskLevels.WriteLow or ToolRiskLevels.WriteMedium or ToolRiskLevels.WriteHigh;
        if (!isWrite)
        {
            try
            {
                return await DispatchAsync(definition, args, tenant, idempotencyKey: null, cancellationToken);
            }
            catch (JsonException)
            {
                return ToolExecutionResult.InvalidArguments(definition, ["$: tool arguments could not be read."]);
            }
        }

        // 6. Idempotency hook for every write: key, InProgress record, connector header, stored response, replay.
        var key = ResolveIdempotencyKey(tenant.Id, definition.Name, context, argsHash, out var keyError);
        if (key is null)
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyContextRequired, keyError!);

        return new GatewayOutcome(await ExecuteWriteAsync(definition, args, tenant, key, argsHash, now, cancellationToken),
            acceptedApprovalId);
    }

    private static string? ResolveIdempotencyKey(Guid tenantId, string toolName, ToolInvocationContext context, string argsHash, out string? error)
    {
        error = null;
        if (!string.IsNullOrWhiteSpace(context.IdempotencyKey))
        {
            var explicitKey = context.IdempotencyKey.Trim();
            if (explicitKey.Length > MaxExplicitIdempotencyKeyLength)
            {
                error = $"The idempotency key must be between 1 and {MaxExplicitIdempotencyKeyLength} characters.";
                return null;
            }
            return explicitKey;
        }

        if (context.ExecutionId is { } executionId && context.StepSeq is { } stepSeq)
            return ComputeIdempotencyKey(tenantId, executionId, stepSeq, toolName, argsHash);

        error = "Write tools require an execution id and step sequence, or an explicit idempotency key.";
        return null;
    }

    private async Task<ToolExecutionResult> ExecuteWriteAsync(ToolDefinition definition, JsonElement args, Tenant tenant, string key,
        string argsHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenantId = tenant.Id;
        var existing = await db.IdempotencyRecords.SingleOrDefaultAsync(row => row.TenantId == tenantId && row.Key == key, cancellationToken);
        IdempotencyRecord record;
        if (existing is not null)
        {
            if (!string.Equals(existing.ToolName, definition.Name, StringComparison.Ordinal)
                || !string.Equals(existing.ArgsHash, argsHash, StringComparison.Ordinal))
                return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyReplayFailed,
                    "The idempotency key was already used for a different tool call.");
            switch (existing.Status)
            {
                case ToolIdempotencyStatuses.Succeeded:
                    return ReplayStoredResult(definition, existing);
                case ToolIdempotencyStatuses.InProgress:
                    if (now - existing.CreatedAt < InProgressLeaseDuration)
                        return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyInProgress,
                            "A tool call with the same idempotency key is already in progress.");
                    if (!await TryClaimExistingAsync(existing, ToolIdempotencyStatuses.InProgress, now, cancellationToken))
                        return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyInProgress,
                            "A tool call with the same idempotency key is already in progress.");
                    record = existing;
                    break;
                case ToolIdempotencyStatuses.Failed:
                    // A previous attempt failed before a confirmed effect; retry with the same key so providers
                    // that honour Idempotency-Key still dedupe, and update this same record.
                    if (!await TryClaimExistingAsync(existing, ToolIdempotencyStatuses.Failed, now, cancellationToken))
                        return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyInProgress,
                            "A tool call with the same idempotency key is already in progress.");
                    record = existing;
                    break;
                default:
                    return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyReplayFailed,
                        "The stored idempotency record is not in a replayable state.");
            }
        }
        else
        {
            record = new IdempotencyRecord
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                Key = key,
                ToolName = definition.Name,
                ArgsHash = argsHash,
                Status = ToolIdempotencyStatuses.InProgress,
                CreatedAt = now
            };
            db.IdempotencyRecords.Add(record);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                db.Entry(record).State = EntityState.Detached;
                return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyInProgress,
                    "A tool call with the same idempotency key is already in progress.");
            }
        }

        ToolExecutionResult result;
        try
        {
            result = await DispatchAsync(definition, args, tenant, key, cancellationToken);
        }
        catch (JsonException)
        {
            result = ToolExecutionResult.InvalidArguments(definition, ["$: tool arguments could not be read."]);
        }

        if (result.Succeeded)
        {
            record.Status = ToolIdempotencyStatuses.Succeeded;
            record.CompletedAt = _timeProvider.GetUtcNow();
            record.Response = JsonDocument.Parse(JsonSerializer.Serialize(result with { IdempotentReplay = false }, ResultJsonOptions));
        }
        else
        {
            record.Status = ToolIdempotencyStatuses.Failed;
            record.CompletedAt = _timeProvider.GetUtcNow();
            record.Response = null;
        }
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    private async Task<bool> TryClaimExistingAsync(IdempotencyRecord existing, string expectedStatus, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (db.Database.IsRelational())
        {
            var updated = expectedStatus == ToolIdempotencyStatuses.Failed
                ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE idempotency_records
                    SET status = 'InProgress', completed_at = NULL, response = NULL, created_at = {now}
                    WHERE id = {existing.Id} AND status = 'Failed'
                    """, cancellationToken)
                : await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE idempotency_records
                    SET created_at = {now}
                    WHERE id = {existing.Id} AND status = 'InProgress' AND created_at <= {now - InProgressLeaseDuration}
                    """, cancellationToken);
            if (updated == 0)
            {
                await db.Entry(existing).ReloadAsync(cancellationToken);
                return false;
            }
        }

        existing.Status = ToolIdempotencyStatuses.InProgress;
        existing.CompletedAt = null;
        existing.Response = null;
        existing.CreatedAt = now;
        return true;
    }

    private static ToolExecutionResult ReplayStoredResult(ToolDefinition definition, IdempotencyRecord record)
    {
        if (record.Response is null || record.Response.RootElement.ValueKind != JsonValueKind.Object)
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyReplayFailed,
                "The stored idempotency response is missing.");

        try
        {
            var stored = record.Response.RootElement.Deserialize<ToolExecutionResult>(ResultJsonOptions);
            if (stored is null || !stored.Succeeded)
                return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyReplayFailed,
                    "The stored idempotency response could not be replayed.");
            return stored with { IdempotentReplay = true };
        }
        catch (JsonException)
        {
            return ToolExecutionResult.Failure(definition, ToolErrorCodes.IdempotencyReplayFailed,
                "The stored idempotency response could not be replayed.");
        }
    }

    private Task<ToolExecutionResult> DispatchAsync(ToolDefinition definition, JsonElement args, Tenant tenant,
        string? idempotencyKey, CancellationToken cancellationToken) =>
        definition.Name switch
        {
            "crm.find_customer" => FindCustomerAsync(definition, args, tenant, cancellationToken),
            "billing.get_orders" => GetOrdersAsync(definition, args, tenant, cancellationToken),
            "billing.get_subscription" => GetSubscriptionAsync(definition, args, tenant, cancellationToken),
            "helpdesk.get_ticket" => GetTicketAsync(definition, args, tenant, cancellationToken),
            "kb.search" => SearchKnowledgeBaseAsync(definition, args, cancellationToken),
            "helpdesk.add_internal_note" => AddInternalNoteAsync(definition, args, tenant, idempotencyKey, cancellationToken),
            "helpdesk.update_ticket" => UpdateTicketAsync(definition, args, tenant, idempotencyKey, cancellationToken),
            "helpdesk.add_reply" => AddReplyAsync(definition, args, tenant, idempotencyKey, cancellationToken),
            "email.send" => SendEmailAsync(definition, args, tenant, idempotencyKey, cancellationToken),
            "billing.issue_refund" => IssueRefundAsync(definition, args, tenant, idempotencyKey, cancellationToken),
            "billing.apply_credit" => ApplyCreditAsync(definition, args, tenant, idempotencyKey, cancellationToken),
            "billing.cancel_subscription" => CancelSubscriptionAsync(definition, args, tenant, idempotencyKey, cancellationToken),
            _ => throw new InvalidOperationException($"Registered tool '{definition.Name}' has no executor.")
        };

    private Task<ToolExecutionResult> FindCustomerAsync(ToolDefinition definition, JsonElement args, Tenant tenant, CancellationToken cancellationToken)
    {
        var input = Deserialize<EmailArgs>(args);
        return WithConnectorAsync(definition, tenant, "crm", async (connector, tenantSlug, _, ct) =>
        {
            var customer = await new CrmConnector(connector, tenantSlug).FindCustomerAsync(input.Email, ct);
            return customer is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, customer);
        }, idempotencyKey: null, cancellationToken);
    }

    private Task<ToolExecutionResult> GetOrdersAsync(ToolDefinition definition, JsonElement args, Tenant tenant, CancellationToken cancellationToken)
    {
        var input = Deserialize<OrdersArgs>(args);
        return WithConnectorAsync(definition, tenant, "billing", async (connector, tenantSlug, _, ct) =>
        {
            var orders = await new BillingConnector(connector, tenantSlug).GetOrdersAsync(input.CustomerId, input.Limit ?? 10, ct);
            return ToolExecutionResult.Ok(definition, orders);
        }, idempotencyKey: null, cancellationToken);
    }

    private Task<ToolExecutionResult> GetSubscriptionAsync(ToolDefinition definition, JsonElement args, Tenant tenant, CancellationToken cancellationToken)
    {
        var input = Deserialize<CustomerArgs>(args);
        return WithConnectorAsync(definition, tenant, "billing", async (connector, tenantSlug, _, ct) =>
        {
            var subscription = await new BillingConnector(connector, tenantSlug).GetSubscriptionAsync(input.CustomerId, ct);
            return subscription is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, subscription);
        }, idempotencyKey: null, cancellationToken);
    }

    private Task<ToolExecutionResult> GetTicketAsync(ToolDefinition definition, JsonElement args, Tenant tenant, CancellationToken cancellationToken)
    {
        var input = Deserialize<TicketArgs>(args);
        return WithConnectorAsync(definition, tenant, "helpdesk", async (connector, tenantSlug, _, ct) =>
        {
            var ticket = await new HelpdeskConnector(connector, tenantSlug).GetTicketAsync(input.TicketId, ct);
            return ticket is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, ticket);
        }, idempotencyKey: null, cancellationToken);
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

    private Task<ToolExecutionResult> AddInternalNoteAsync(ToolDefinition definition, JsonElement args, Tenant tenant, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var input = Deserialize<NoteArgs>(args);
        return WithConnectorAsync(definition, tenant, "helpdesk", async (connector, tenantSlug, key, ct) =>
        {
            var ticket = await new HelpdeskConnector(connector, tenantSlug).AddInternalNoteAsync(input.TicketId, input.Note, key, ct);
            return ticket is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, ticket);
        }, idempotencyKey, cancellationToken);
    }

    private Task<ToolExecutionResult> UpdateTicketAsync(ToolDefinition definition, JsonElement args, Tenant tenant, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var input = Deserialize<UpdateTicketArgs>(args);
        return WithConnectorAsync(definition, tenant, "helpdesk", async (connector, tenantSlug, key, ct) =>
        {
            var ticket = await new HelpdeskConnector(connector, tenantSlug).UpdateTicketAsync(
                input.TicketId, input.Status, input.Priority, input.AddTags, key, ct);
            return ticket is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, ticket);
        }, idempotencyKey, cancellationToken);
    }

    private Task<ToolExecutionResult> AddReplyAsync(ToolDefinition definition, JsonElement args, Tenant tenant, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var input = Deserialize<ReplyArgs>(args);
        return WithConnectorAsync(definition, tenant, "helpdesk", async (connector, tenantSlug, key, ct) =>
        {
            var ticket = await new HelpdeskConnector(connector, tenantSlug).AddReplyAsync(input.TicketId, input.Body, key, ct);
            return ticket is null ? ToolExecutionResult.NotFound(definition) : ToolExecutionResult.Ok(definition, ticket);
        }, idempotencyKey, cancellationToken);
    }

    private Task<ToolExecutionResult> SendEmailAsync(ToolDefinition definition, JsonElement args, Tenant tenant, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var input = Deserialize<EmailSendArgs>(args);
        var key = RequireWriteKey(definition, idempotencyKey);
        return WithConnectorAsync(definition, tenant, "email", async (connector, tenantSlug, _, ct) =>
        {
            var message = await new EmailConnector(connector, tenantSlug).SendAsync(input.To, input.Subject, input.Body, key, ct);
            return ToolExecutionResult.Ok(definition, message);
        }, key, cancellationToken);
    }

    private Task<ToolExecutionResult> IssueRefundAsync(ToolDefinition definition, JsonElement args, Tenant tenant, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var input = Deserialize<RefundArgs>(args);
        var key = RequireWriteKey(definition, idempotencyKey);
        return WithConnectorAsync(definition, tenant, "billing", async (connector, tenantSlug, _, ct) =>
        {
            var result = await new BillingConnector(connector, tenantSlug).IssueRefundAsync(
                input.OrderId, input.Amount, input.Currency, input.ReasonCode, key, ct);
            return ToolExecutionResult.Ok(definition, result);
        }, key, cancellationToken);
    }

    private Task<ToolExecutionResult> ApplyCreditAsync(ToolDefinition definition, JsonElement args, Tenant tenant, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var input = Deserialize<CreditArgs>(args);
        var key = RequireWriteKey(definition, idempotencyKey);
        return WithConnectorAsync(definition, tenant, "billing", async (connector, tenantSlug, _, ct) =>
        {
            var result = await new BillingConnector(connector, tenantSlug).ApplyCreditAsync(
                input.CustomerId, input.Amount, input.Currency, input.ReasonCode, key, ct);
            return ToolExecutionResult.Ok(definition, result);
        }, key, cancellationToken);
    }

    private Task<ToolExecutionResult> CancelSubscriptionAsync(ToolDefinition definition, JsonElement args, Tenant tenant, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var input = Deserialize<SubscriptionCancelArgs>(args);
        var key = RequireWriteKey(definition, idempotencyKey);
        return WithConnectorAsync(definition, tenant, "billing", async (connector, tenantSlug, _, ct) =>
        {
            var result = await new BillingConnector(connector, tenantSlug).CancelSubscriptionAsync(
                input.SubscriptionId, input.Effective, input.ReasonCode, key, ct);
            return ToolExecutionResult.Ok(definition, result);
        }, key, cancellationToken);
    }

    private static string RequireWriteKey(ToolDefinition definition, string? idempotencyKey) =>
        string.IsNullOrWhiteSpace(idempotencyKey)
            ? throw new InvalidOperationException($"Write tool '{definition.Name}' requires an idempotency key.")
            : idempotencyKey;

    private async Task<ToolExecutionResult> WithConnectorAsync(
        ToolDefinition definition,
        Tenant tenant,
        string kind,
        Func<IConnector, string, string?, CancellationToken, Task<ToolExecutionResult>> execute,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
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
            return await execute(connector, tenant.Slug, idempotencyKey, cancellationToken);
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

    private void WriteAudit(string toolName, ToolExecutionResult result, ToolInvocationContext context, Guid? approvalId)
    {
        var correlationId = string.IsNullOrWhiteSpace(context.CorrelationId)
            ? context.ExecutionId?.ToString("D") ?? ActorId
            : context.CorrelationId;
        // Only code-defined tool names are used as audit entity ids; unknown names stay in the summary only.
        var entityId = ToolRegistry.TryGet(toolName, out _) ? toolName : "unknown";
        var summary = JsonSerializer.SerializeToElement(new
        {
            tool = toolName,
            status = result.Status,
            errorCode = result.ErrorCode,
            phase = context.Phase,
            risk = result.Risk,
            customerId = context.CustomerId ?? context.Policy.VerifiedCustomerId,
            ruleIds = result.RuleIds ?? [],
            approvalId,
            idempotentReplay = result.IdempotentReplay
        }, ResultJsonOptions);
        audit.Write(new AuditWriteRequest(AuditActorType.System, ActorId, "tool.executed", "tool", entityId,
            correlationId, context.ExecutionId, Reason: result.Succeeded ? null : result.ErrorCode, Summary: summary));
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

    private readonly record struct GatewayOutcome(ToolExecutionResult Result, Guid? ApprovalId = null)
    {
        public static implicit operator GatewayOutcome(ToolExecutionResult result) => new(result);
    }

    private sealed record EmailArgs(string Email);
    private sealed record OrdersArgs(string CustomerId, int? Limit);
    private sealed record CustomerArgs(string CustomerId);
    private sealed record TicketArgs(string TicketId);
    private sealed record KbSearchArgs(string Query, int? TopK);
    private sealed record NoteArgs(string TicketId, string Note);
    private sealed record UpdateTicketArgs(string TicketId, string? Status, string? Priority, string[]? AddTags);
    private sealed record ReplyArgs(string TicketId, string Body);
    private sealed record EmailSendArgs(string To, string Subject, string Body);
    private sealed record RefundArgs(string OrderId, decimal Amount, string Currency, string ReasonCode);
    private sealed record CreditArgs(string CustomerId, decimal Amount, string Currency, string ReasonCode);
    private sealed record SubscriptionCancelArgs(string SubscriptionId, string Effective, string ReasonCode);
}
