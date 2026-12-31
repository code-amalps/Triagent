using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Triagent.UnitTests;

/// <summary>
/// M5-S02 architecture guard: the fault-injection hook is test/dev-only. Production source may declare it
/// and call it from the orchestrator, but no production implementation or composition-root registration exists.
/// Implemented as a source scan so the guard needs no extra package and fails on any new production hook.
/// </summary>
public sealed class FaultInjectionArchTests
{
    [Fact]
    public void Fault_injector_is_only_referenced_by_its_contract_and_the_orchestrator()
    {
        var offenders = SourceFiles()
            .Where(file => Regex.IsMatch(file.Content, @"\bIFaultInjector\b"))
            .Select(file => file.RelativePath)
            .Order(StringComparer.Ordinal)
            .ToArray();

        offenders.ShouldBe(
        [
            "Triagent.Application/Orchestration/FaultInjection.cs",
            "Triagent.Infrastructure/Orchestration/ExecutionOrchestrator.cs"
        ]);
    }

    [Fact]
    public void No_production_implementation_of_the_fault_injector_or_crash_exception_is_used()
    {
        var implementation = new Regex(@":\s*[^\r\n{]*\bIFaultInjector\b", RegexOptions.Compiled);
        var implementations = SourceFiles()
            .Where(file => implementation.IsMatch(file.Content))
            .Select(file => file.RelativePath)
            .ToArray();
        implementations.ShouldBeEmpty();

        var crashReferences = SourceFiles()
            .Where(file => Regex.IsMatch(file.Content, @"\bSimulatedWorkerCrashException\b"))
            .Select(file => file.RelativePath)
            .ToArray();
        crashReferences.ShouldBe(["Triagent.Application/Orchestration/FaultInjection.cs"]);
    }

    [Fact]
    public void Production_composition_roots_do_not_register_a_fault_injector()
    {
        var roots = SourceFiles()
            .Where(file => file.RelativePath is "Triagent.Api/Program.cs" or "Triagent.Worker/Program.cs"
                or "Triagent.Infrastructure/Orchestration/OrchestrationServiceCollectionExtensions.cs")
            .ToArray();
        roots.Length.ShouldBe(3);
        roots.ShouldAllBe(file => !Regex.IsMatch(file.Content, @"\b(IFaultInjector|ScriptedFaultInjector|FaultInjection)\b"));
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
