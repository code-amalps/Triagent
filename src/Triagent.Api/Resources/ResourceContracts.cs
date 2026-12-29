using System.Globalization;
using System.Text.Json;
using FluentValidation;
using Triagent.Application.Tools;

namespace Triagent.Api.Resources;

public sealed record TenantSettings(
    bool AutoRunOnIntake = false,
    bool AutoSendReplies = false,
    string[]? AutoSendCategories = null,
    decimal ClassifyConfidenceMin = 0.6m,
    decimal AutoSendConfidenceMin = 0.85m,
    bool FourEyesRequired = true,
    int ApprovalTtlHours = 24,
    decimal RefundMaxAmount = 200,
    decimal CreditMaxAmount = 50,
    int RefundVelocityMax24H = 3)
{
    /// <summary>
    /// Reads the snake_case JSON stored in <c>tenants.settings</c> into the typed response contract.
    /// Missing or malformed keys fall back to the documented safe defaults and values are clamped
    /// to the same ranges enforced by <see cref="UpdateTenantRequestValidator"/> and the policy engine.
    /// </summary>
    public static TenantSettings FromStoredJson(JsonElement settings)
    {
        var defaults = new TenantSettings(AutoSendCategories: []);
        if (settings.ValueKind != JsonValueKind.Object) return defaults;

        return new TenantSettings(
            AutoRunOnIntake: ReadBool(settings, "auto_run_on_intake") ?? defaults.AutoRunOnIntake,
            AutoSendReplies: ReadBool(settings, "auto_send_replies") ?? defaults.AutoSendReplies,
            AutoSendCategories: ReadStringArray(settings, "auto_send_categories") ?? [],
            ClassifyConfidenceMin: Clamp(ReadDecimal(settings, "classify_confidence_min") ?? defaults.ClassifyConfidenceMin, 0m, 1m),
            AutoSendConfidenceMin: Clamp(ReadDecimal(settings, "auto_send_confidence_min") ?? defaults.AutoSendConfidenceMin, 0m, 1m),
            FourEyesRequired: ReadBool(settings, "four_eyes_required") ?? defaults.FourEyesRequired,
            ApprovalTtlHours: (int)Clamp(ReadDecimal(settings, "approval_ttl_hours") ?? defaults.ApprovalTtlHours, 1m, 168m),
            RefundMaxAmount: Clamp(ReadDecimal(settings, "refund_max_amount") ?? defaults.RefundMaxAmount, 0m, 10000m),
            CreditMaxAmount: Clamp(ReadDecimal(settings, "credit_max_amount") ?? defaults.CreditMaxAmount, 0m, 10000m),
            RefundVelocityMax24H: (int)Clamp(ReadDecimal(settings, "refund_velocity_max_24h") ?? defaults.RefundVelocityMax24H, 0m, 100m));
    }

    private static decimal Clamp(decimal value, decimal min, decimal max) => Math.Min(max, Math.Max(min, value));

    private static bool? ReadBool(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.True) return true;
        if (value.ValueKind == JsonValueKind.False) return false;
        if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static decimal? ReadDecimal(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        return null;
    }

    private static string[]? ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return null;
        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                items.Add(item.GetString()!.Trim());
        }
        return [.. items];
    }
}

public sealed record UpdateTenantRequest(string? Name, TenantSettings? Settings);
public sealed record CreateUserRequest(string? Email, string? DisplayName, string? Password, string? Role);
public sealed record UpdateUserRequest(string? DisplayName, string? Role, bool? IsActive);
public sealed record AgentRequest(string? Name, string? Description, string? SystemPrompt, string? Model,
    decimal Temperature, string[]? AllowedTools, bool IsDefault, bool IsEnabled);
public sealed record KbArticleRequest(string? Title, string? Body, string[]? Tags);
public sealed record CreateTicketRequest(string? ExternalId, string? Subject, string? Body, string? CustomerEmail,
    string? Category, string? Priority);
public sealed record ImportTicketLine(string? ExternalId, string? Subject, string? Body, string? CustomerEmail,
    DateTimeOffset? CreatedAt);
public sealed record ToolPolicyRequest(bool Enabled, bool? RequiresApprovalOverride, int? MaxPerHour);

public sealed class UpdateTenantRequestValidator : AbstractValidator<UpdateTenantRequest>
{
    public UpdateTenantRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(160);
        RuleFor(request => request.Settings).NotNull();
        RuleFor(request => request.Settings!.AutoSendCategories).NotNull()
            .Must(categories => categories is null || categories.Length <= 50);
        RuleFor(request => request.Settings!.ClassifyConfidenceMin).InclusiveBetween(0, 1);
        RuleFor(request => request.Settings!.AutoSendConfidenceMin).InclusiveBetween(0, 1);
        RuleFor(request => request.Settings!.ApprovalTtlHours).InclusiveBetween(1, 168);
        RuleFor(request => request.Settings!.RefundMaxAmount).InclusiveBetween(0.01m, 10000m);
        RuleFor(request => request.Settings!.CreditMaxAmount).InclusiveBetween(0.01m, 10000m);
        RuleFor(request => request.Settings!.RefundVelocityMax24H).InclusiveBetween(1, 100);
        RuleForEach(request => request.Settings!.AutoSendCategories!).NotEmpty().MaximumLength(80)
            .When(request => request.Settings?.AutoSendCategories is not null);
    }
}

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(request => request.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(request => request.DisplayName).NotEmpty().MaximumLength(120);
        RuleFor(request => request.Password).NotEmpty().MinimumLength(12).MaximumLength(128);
        RuleFor(request => request.Role).Must(IsRole).WithMessage("Role must be Viewer, Operator, Approver, or Admin.");
    }

    internal static bool IsRole(string? role) => role is "Viewer" or "Operator" or "Approver" or "Admin";
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(request => request).Must(request => request.DisplayName is not null || request.Role is not null || request.IsActive.HasValue)
            .WithMessage("At least one user field must be provided.");
        RuleFor(request => request.DisplayName).NotEmpty().MaximumLength(120).When(request => request.DisplayName is not null);
        RuleFor(request => request.Role).Must(role => role is null || CreateUserRequestValidator.IsRole(role));
    }
}

public sealed class AgentRequestValidator : AbstractValidator<AgentRequest>
{
    private static readonly HashSet<string> PlanEligibleTools =
        new(ToolRegistry.PlanEligibleNames, StringComparer.Ordinal);

    public AgentRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(120);
        RuleFor(request => request.Description).MaximumLength(1000);
        RuleFor(request => request.SystemPrompt).NotEmpty().MaximumLength(12000);
        RuleFor(request => request.Model).NotEmpty().MaximumLength(120);
        RuleFor(request => request.Temperature).InclusiveBetween(0, 2);
        RuleFor(request => request.AllowedTools).NotNull();
        RuleForEach(request => request.AllowedTools!).Must(PlanEligibleTools.Contains)
            .WithMessage("Allowed tools must be plan-eligible tools from the registry.");
        RuleFor(request => request.AllowedTools!).Must(tools => tools.Distinct(StringComparer.Ordinal).Count() == tools.Length)
            .WithMessage("Allowed tools must not contain duplicates.");
    }
}

public sealed class KbArticleRequestValidator : AbstractValidator<KbArticleRequest>
{
    public KbArticleRequestValidator()
    {
        RuleFor(request => request.Title).NotEmpty().MaximumLength(240);
        RuleFor(request => request.Body).NotEmpty().MaximumLength(30000);
        RuleFor(request => request.Tags).NotNull();
        RuleForEach(request => request.Tags!).NotEmpty().MaximumLength(80);
    }
}

public sealed class CreateTicketRequestValidator : AbstractValidator<CreateTicketRequest>
{
    public CreateTicketRequestValidator()
    {
        RuleFor(request => request.ExternalId).MaximumLength(160).Must(value => value is null || !string.IsNullOrWhiteSpace(value));
        RuleFor(request => request.Subject).NotEmpty().MaximumLength(500);
        RuleFor(request => request.Body).NotEmpty().MaximumLength(20000);
        RuleFor(request => request.CustomerEmail).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(request => request.Category).MaximumLength(80);
        RuleFor(request => request.Priority).Must(value => value is null or "Low" or "Normal" or "High" or "Urgent");
    }
}

public sealed class ToolPolicyRequestValidator : AbstractValidator<ToolPolicyRequest>
{
    public ToolPolicyRequestValidator()
    {
        RuleFor(request => request.RequiresApprovalOverride).Must(value => value is not false)
            .WithMessage("Approval requirements can only be tightened, never disabled.");
        RuleFor(request => request.MaxPerHour).InclusiveBetween(1, 10000).When(request => request.MaxPerHour.HasValue);
    }
}
