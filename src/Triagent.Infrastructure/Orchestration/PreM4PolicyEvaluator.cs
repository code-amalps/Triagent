using System.Text.Json;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Orchestration;

public sealed record PolicyEvaluation(string Decision, IReadOnlyList<string> RuleIds, string? Reason = null);

/// <summary>
/// Fail-closed minimal policy evaluation used by the M3 orchestrator before the full policy engine lands in M4-S01.
/// It enforces the allowlist, tenant enablement, agent allowlist, argument schema, and the non-disableable
/// approval requirements for WriteHigh (POL-050) and customer-facing WriteMedium replies (POL-051).
/// </summary>
public static class PreM4PolicyEvaluator
{
    public static PolicyEvaluation Evaluate(string toolName, JsonElement args, IReadOnlyDictionary<string, ToolPolicy> policies,
        IReadOnlyCollection<string> allowedTools)
    {
        if (string.IsNullOrWhiteSpace(toolName) || !ToolRegistry.TryGet(toolName, out var definition))
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.UnknownTool], "The tool is not in the code-defined registry.");

        if (policies.TryGetValue(toolName, out var policy) && !policy.Enabled)
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.ToolDisabled], "The tool is disabled for this tenant.");

        if (!allowedTools.Contains(toolName, StringComparer.Ordinal))
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.ToolNotAllowed], "The tool is not in the agent's allowed tools.");

        if (args.ValueKind != JsonValueKind.Object)
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.InvalidArguments], "Tool arguments must be a JSON object.");
        var errors = LlmJsonSchemaValidator.Validate(args.GetRawText(), definition.ArgsSchemaJson);
        if (errors.Count > 0)
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.InvalidArguments], string.Join("; ", errors));

        if (definition.RequiresApprovalByDefault || policy?.RequiresApprovalOverride == true)
        {
            if (definition.Risk == ToolRiskLevels.WriteHigh)
                return new PolicyEvaluation(PolicyDecisions.RequireApproval, [PolicyRuleIds.WriteHighApproval],
                    "WriteHigh tools always require approval and the requirement cannot be disabled.");
            if (definition.Risk == ToolRiskLevels.WriteMedium)
                return new PolicyEvaluation(PolicyDecisions.RequireApproval, [PolicyRuleIds.ReplyApproval],
                    "Customer-facing tools require approval; auto-send policy is implemented in M4-S05.");
            return new PolicyEvaluation(PolicyDecisions.RequireApproval, [PolicyRuleIds.TenantApprovalOverride],
                "The tenant tool policy requires approval for this tool.");
        }

        return new PolicyEvaluation(PolicyDecisions.Allow,
            [PolicyRuleIds.UnknownTool, PolicyRuleIds.ToolDisabled, PolicyRuleIds.ToolNotAllowed, PolicyRuleIds.InvalidArguments]);
    }
}
