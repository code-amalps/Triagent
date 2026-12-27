using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Triagent.UnitTests;

/// <summary>
/// M4-S02 architecture guard: the tool gateway is the only production code path that constructs
/// system connectors or calls connector write operations (docs/03 "Only path to connectors").
/// Implemented as a source scan so the guard needs no extra package and fails on any new bypass.
/// </summary>
public sealed class ToolGatewayArchTests
{
    private static readonly string[] ConnectorFactoryAllowedFiles =
    [
        "Triagent.Infrastructure/Tools/ToolGateway.cs",
        "Triagent.Infrastructure/Connectors/ConnectorClientFactory.cs",
        "Triagent.Infrastructure/Connectors/SystemConnectors.cs",
        "Triagent.Application/Connectors/IConnector.cs",
        "Triagent.Api/Program.cs",
        "Triagent.Api/Resources/ConnectorEndpoints.cs",
        "Triagent.Worker/Program.cs"
    ];

    [Fact]
    public void System_connectors_are_only_constructed_by_the_tool_gateway()
    {
        var pattern = new Regex(@"new\s+(HelpdeskConnector|BillingConnector|CrmConnector|EmailConnector)\s*\(", RegexOptions.Compiled);
        var offenders = SourceFiles()
            .Where(file => pattern.IsMatch(file.Content))
            .Select(file => file.RelativePath)
            .ToArray();

        offenders.ShouldBe(["Triagent.Infrastructure/Tools/ToolGateway.cs"]);
    }

    [Fact]
    public void Connector_write_operations_are_only_called_by_the_tool_gateway()
    {
        var pattern = new Regex(
            @"\.(UpdateTicketAsync|AddInternalNoteAsync|AddReplyAsync|IssueRefundAsync|ApplyCreditAsync|CancelSubscriptionAsync)\s*\(",
            RegexOptions.Compiled);
        var offenders = SourceFiles()
            .Where(file => pattern.IsMatch(file.Content))
            .Select(file => file.RelativePath)
            .ToArray();

        offenders.ShouldBe(["Triagent.Infrastructure/Tools/ToolGateway.cs"]);
    }

    [Fact]
    public void System_connector_interfaces_are_only_referenced_by_the_gateway_and_their_adapters()
    {
        var pattern = new Regex(@"\b(IHelpdeskConnector|ICrmConnector|IBillingConnector|IEmailConnector)\b", RegexOptions.Compiled);
        var allowed = new[]
        {
            "Triagent.Infrastructure/Tools/ToolGateway.cs",
            "Triagent.Infrastructure/Connectors/SystemConnectors.cs",
            "Triagent.Application/Connectors/SystemConnectorContracts.cs"
        };
        var offenders = SourceFiles()
            .Where(file => pattern.IsMatch(file.Content))
            .Select(file => file.RelativePath)
            .Where(path => !allowed.Contains(path, StringComparer.Ordinal))
            .ToArray();

        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void Connector_factory_is_only_referenced_by_the_gateway_composition_root_and_read_only_health_probe()
    {
        var pattern = new Regex(@"\bIConnectorFactory\b", RegexOptions.Compiled);
        var offenders = SourceFiles()
            .Where(file => pattern.IsMatch(file.Content))
            .Select(file => file.RelativePath)
            .Where(path => !ConnectorFactoryAllowedFiles.Contains(path, StringComparer.Ordinal))
            .ToArray();

        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void The_only_connector_endpoint_that_talks_to_a_connector_is_the_read_only_get_health_probe()
    {
        var endpoint = SourceFiles().Single(file => file.RelativePath == "Triagent.Api/Resources/ConnectorEndpoints.cs");
        endpoint.Content.ShouldContain("ConnectorRequest(HttpMethod.Get, \"health/ready\")");
        endpoint.Content.ShouldNotContain("HttpMethod.Post");
        endpoint.Content.ShouldNotContain("HttpMethod.Put");
        endpoint.Content.ShouldNotContain("HttpMethod.Patch");
        endpoint.Content.ShouldNotContain("HttpMethod.Delete");
    }

    [Fact]
    public void Tool_gateway_is_the_only_declaration_and_no_legacy_tool_executor_remains()
    {
        var gatewayDeclarations = SourceFiles()
            .Where(file => Regex.IsMatch(file.Content, @"\bclass\s+ToolGateway\b"))
            .Select(file => file.RelativePath)
            .ToArray();
        gatewayDeclarations.ShouldBe(["Triagent.Infrastructure/Tools/ToolGateway.cs"]);
        SourceFiles().ShouldNotContain(file => Regex.IsMatch(file.Content, @"\b(ToolExecutor|IToolExecutor)\b"));
    }

    private static IReadOnlyList<SourceFile> SourceFiles()
    {
        var root = FindRepositoryRoot();
        var sourceRoot = Path.Combine(root, "src");
        Directory.Exists(sourceRoot).ShouldBeTrue($"Expected source directory at {sourceRoot}.");
        return Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Select(path => new SourceFile(
                Path.GetRelativePath(sourceRoot, path).Replace('\\', '/'),
                File.ReadAllText(path)))
            .ToArray();
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Triagent.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Could not locate the repository root (Triagent.sln) from the test output directory.");
    }

    private sealed record SourceFile(string RelativePath, string Content);
}
