namespace Laundry.Tests.Architecture;

// Checks the real project files of src/backend/src against the dependency rules.
public class ArchitectureTests
{
    private static readonly Lazy<IReadOnlyList<ProjectInfo>> Projects = new(ProjectLoader.Load);

    private static void AssertNoViolations(IReadOnlyList<string> violations) =>
        Assert.True(violations.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, violations));

    [Fact]
    public void Loader_FindsTheExpectedProjects()
    {
        var names = Projects.Value.Select(p => p.Name).ToList();

        Assert.Contains("Host", names);
        Assert.Contains("Laundry.BuildingBlocks.Domain", names);
        Assert.Contains("Laundry.BuildingBlocks.Api", names);
        foreach (var module in new[] { "Identity", "Laundries", "Resources", "Telemetry" })
        {
            foreach (var layer in Enum.GetNames<ModuleLayer>())
            {
                Assert.Contains($"Laundry.{module}.{layer}", names);
            }
        }
    }

    [Fact]
    public void Rule1_ModuleDomainIsIsolated() =>
        AssertNoViolations(DependencyRules.DomainIsIsolated(Projects.Value));

    [Fact]
    public void Rule2_ModuleContractsAreIsolated() =>
        AssertNoViolations(DependencyRules.ContractsAreIsolated(Projects.Value));

    [Fact]
    public void Rule3_ModuleApplicationAvoidsInfrastructureAndApi() =>
        AssertNoViolations(DependencyRules.ApplicationAvoidsOuterLayers(Projects.Value));

    [Fact]
    public void Rule4_ModuleInfrastructureAvoidsApi() =>
        AssertNoViolations(DependencyRules.InfrastructureAvoidsApi(Projects.Value));

    [Fact]
    public void Rule5_ModulesTalkOnlyThroughContracts() =>
        AssertNoViolations(DependencyRules.CrossModuleOnlyThroughContracts(Projects.Value));

    [Fact]
    public void Rule6_BuildingBlocksStayBelowModules() =>
        AssertNoViolations(DependencyRules.BuildingBlocksStayBelowModules(Projects.Value));

    [Fact]
    public void Rule7_NothingReferencesHostOrTests() =>
        AssertNoViolations(DependencyRules.NoReferenceToHostOrTests(Projects.Value));

    [Fact]
    public void Rule8_OnlyHostReferencesModuleApi() =>
        AssertNoViolations(DependencyRules.OnlyHostReferencesModuleApi(Projects.Value));
}
