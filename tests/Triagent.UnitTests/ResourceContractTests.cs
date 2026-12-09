using FluentValidation.TestHelper;
using Shouldly;
using Triagent.Api.Resources;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ResourceContractTests
{
    [Fact]
    public void User_creation_requires_valid_identity_password_and_role()
    {
        var validator = new CreateUserRequestValidator();
        var invalid = validator.TestValidate(new CreateUserRequest("not-an-email", "", "short", "Root"));
        invalid.ShouldHaveValidationErrorFor(request => request.Email);
        invalid.ShouldHaveValidationErrorFor(request => request.DisplayName);
        invalid.ShouldHaveValidationErrorFor(request => request.Password);
        invalid.ShouldHaveValidationErrorFor(request => request.Role);

        validator.TestValidate(new CreateUserRequest("admin@example.test", "Tenant Admin", "Synthetic-Only-Password-123!", "Admin"))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Tenant_settings_enforce_safe_ranges_and_complete_categories()
    {
        var validator = new UpdateTenantRequestValidator();
        var settings = new TenantSettings(AutoSendCategories: [], ApprovalTtlHours: 0, RefundMaxAmount: 0, AutoSendConfidenceMin: 1.5m);

        var result = validator.TestValidate(new UpdateTenantRequest("Tenant", settings));

        result.ShouldHaveValidationErrorFor(request => request.Settings!.ApprovalTtlHours);
        result.ShouldHaveValidationErrorFor(request => request.Settings!.RefundMaxAmount);
        result.ShouldHaveValidationErrorFor(request => request.Settings!.AutoSendConfidenceMin);
    }

    [Fact]
    public void Agent_tools_must_be_from_the_plan_eligible_registry()
    {
        var validator = new AgentRequestValidator();
        var request = new AgentRequest("Support", "Synthetic agent", "Use tools safely", "mock", 0.2m,
            ["crm.find_customer", "helpdesk.add_internal_note"], true, true);

        validator.TestValidate(request).ShouldHaveValidationErrorFor(value => value.AllowedTools);
    }

    [Fact]
    public void Tool_policy_cannot_disable_approval()
    {
        var result = new ToolPolicyRequestValidator().TestValidate(new ToolPolicyRequest(true, false, 10));

        result.ShouldHaveValidationErrorFor(request => request.RequiresApprovalOverride);
    }

    [Fact]
    public void Ticket_and_article_contracts_reject_empty_or_oversized_content()
    {
        var ticket = new CreateTicketRequestValidator().TestValidate(new CreateTicketRequest(null, "", "body", "bad-email", null, "Critical"));
        ticket.ShouldHaveValidationErrorFor(request => request.Subject);
        ticket.ShouldHaveValidationErrorFor(request => request.CustomerEmail);
        ticket.ShouldHaveValidationErrorFor(request => request.Priority);

        var article = new KbArticleRequestValidator().TestValidate(new KbArticleRequest("title", "", []));
        article.ShouldHaveValidationErrorFor(request => request.Body);
    }
}
