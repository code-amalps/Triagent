using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Orchestration;
using Xunit;

namespace Triagent.UnitTests;

public sealed class OrchestrationRegistrationTests
{
    [Fact]
    public void AddTriagentOrchestration_registers_defaults_and_required_services()
    {
        var services = new ServiceCollection();

        services.AddTriagentOrchestration(Configuration());

        var options = services.BuildServiceProvider().GetRequiredService<OrchestrationOptions>();
        options.MaxLlmCallsPerExecution.ShouldBe(5);
        options.MaxTokensPerExecution.ShouldBe(12000);
        options.MaxExecutionSeconds.ShouldBe(120);
        options.MaxActionsPerExecution.ShouldBe(3);
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(OrchestrationOptions)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IExecutionOrchestrator)
            && descriptor.ImplementationType == typeof(ExecutionOrchestrator)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(TimeProvider)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
    }

    [Fact]
    public void AddTriagentOrchestration_binds_configured_limits()
    {
        var services = new ServiceCollection();

        services.AddTriagentOrchestration(Configuration(new Dictionary<string, string?>
        {
            ["Limits:MaxLlmCallsPerExecution"] = "3",
            ["Limits:MaxTokensPerExecution"] = "500",
            ["Limits:MaxExecutionSeconds"] = "30",
            ["Limits:MaxActionsPerExecution"] = "2"
        }));

        var options = services.BuildServiceProvider().GetRequiredService<OrchestrationOptions>();
        options.MaxLlmCallsPerExecution.ShouldBe(3);
        options.MaxTokensPerExecution.ShouldBe(500);
        options.MaxExecutionSeconds.ShouldBe(30);
        options.MaxActionsPerExecution.ShouldBe(2);
    }

    [Fact]
    public void AddTriagentOrchestration_does_not_register_a_fault_injector_and_the_orchestrator_defaults_to_none()
    {
        var services = new ServiceCollection();

        services.AddTriagentOrchestration(Configuration());

        services.ShouldNotContain(descriptor => descriptor.ServiceType == typeof(IFaultInjector));
        var constructor = typeof(ExecutionOrchestrator).GetConstructors().ShouldHaveSingleItem();
        var parameter = constructor.GetParameters().Single(candidate => candidate.ParameterType == typeof(IFaultInjector));
        parameter.HasDefaultValue.ShouldBeTrue();
        parameter.DefaultValue.ShouldBeNull();
    }

    [Theory]
    [InlineData("Limits:MaxLlmCallsPerExecution", "0")]
    [InlineData("Limits:MaxLlmCallsPerExecution", "6")]
    [InlineData("Limits:MaxLlmCallsPerExecution", "-1")]
    [InlineData("Limits:MaxTokensPerExecution", "0")]
    [InlineData("Limits:MaxTokensPerExecution", "-5")]
    [InlineData("Limits:MaxExecutionSeconds", "0")]
    [InlineData("Limits:MaxExecutionSeconds", "-10")]
    [InlineData("Limits:MaxActionsPerExecution", "0")]
    [InlineData("Limits:MaxActionsPerExecution", "4")]
    public void AddTriagentOrchestration_rejects_invalid_limits(string key, string value)
    {
        var services = new ServiceCollection();

        var exception = Should.Throw<InvalidOperationException>(() =>
            services.AddTriagentOrchestration(Configuration(new Dictionary<string, string?> { [key] = value })));

        exception.Message.ShouldContain(key);
        services.ShouldBeEmpty();
    }

    private static IConfiguration Configuration(Dictionary<string, string?>? values = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(values ?? []).Build();
}
