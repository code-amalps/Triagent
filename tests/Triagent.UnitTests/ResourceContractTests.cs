using System.Text.Json;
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

        validator.TestValidate(new UpdateTenantRequest("Tenant", new TenantSettings(
                AutoRunOnIntake: true, AutoSendReplies: true, AutoSendCategories: ["order_status"],
                ClassifyConfidenceMin: 0.7m, AutoSendConfidenceMin: 0.9m, FourEyesRequired: false,
                ApprovalTtlHours: 168, RefundMaxAmount: 10000m, CreditMaxAmount: 0.01m, RefundVelocityMax24H: 100)))
            .ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(new UpdateTenantRequest("", new TenantSettings(AutoSendCategories: [new string('x', 81)])))
            .ShouldHaveValidationErrorFor(request => request.Name);
        validator.TestValidate(new UpdateTenantRequest("Tenant", new TenantSettings(AutoSendCategories: null)))
            .ShouldHaveValidationErrorFor(request => request.Settings!.AutoSendCategories);
    }

    [Fact]
    public void Stored_tenant_settings_are_read_with_safe_defaults_and_clamped_ranges()
    {
        var defaults = TenantSettings.FromStoredJson(JsonDocument.Parse("{}").RootElement);
        defaults.AutoRunOnIntake.ShouldBeFalse();
        defaults.AutoSendReplies.ShouldBeFalse();
        defaults.AutoSendCategories.ShouldBe([]);
        defaults.ClassifyConfidenceMin.ShouldBe(0.6m);
        defaults.AutoSendConfidenceMin.ShouldBe(0.85m);
        defaults.FourEyesRequired.ShouldBeTrue();
        defaults.ApprovalTtlHours.ShouldBe(24);
        defaults.RefundMaxAmount.ShouldBe(200m);
        defaults.CreditMaxAmount.ShouldBe(50m);
        defaults.RefundVelocityMax24H.ShouldBe(3);

        var settings = TenantSettings.FromStoredJson(JsonDocument.Parse("""
            {"auto_run_on_intake":true,"auto_send_replies":true,"auto_send_categories":[" order_status ","",null],
             "classify_confidence_min":1.4,"auto_send_confidence_min":-2,"four_eyes_required":false,
             "approval_ttl_hours":999,"refund_max_amount":20000,"credit_max_amount":-5,"refund_velocity_max_24h":0}
            """).RootElement);
        settings.AutoRunOnIntake.ShouldBeTrue();
        settings.AutoSendReplies.ShouldBeTrue();
        settings.AutoSendCategories.ShouldBe(["order_status"]);
        settings.ClassifyConfidenceMin.ShouldBe(1m);
        settings.AutoSendConfidenceMin.ShouldBe(0m);
        settings.FourEyesRequired.ShouldBeFalse();
        settings.ApprovalTtlHours.ShouldBe(168);
        settings.RefundMaxAmount.ShouldBe(10000m);
        settings.CreditMaxAmount.ShouldBe(0m);
        settings.RefundVelocityMax24H.ShouldBe(0);

        TenantSettings.FromStoredJson(JsonDocument.Parse("null").RootElement).AutoSendCategories.ShouldBe([]);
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
