namespace Laundry.Tests.Architecture;

// Checks the rule logic with hand-built projects.
public class DependencyRulesTests
{
    private const string BbDomain = "Laundry.BuildingBlocks.Domain";
    private const string BbApi = "Laundry.BuildingBlocks.Api";

    private static ProjectInfo P(string name, string[] references, string[]? packages = null) =>
        ProjectInfo.FromName(name, references, packages);

    private static IEnumerable<ProjectInfo> ModuleProjects(string m, params string[] extraApplicationReferences) =>
    [
        P($"Laundry.{m}.Contracts", [BbDomain]),
        P($"Laundry.{m}.Domain", [BbDomain]),
        P($"Laundry.{m}.Application", [$"Laundry.{m}.Domain", $"Laundry.{m}.Contracts", BbDomain, .. extraApplicationReferences]),
        P($"Laundry.{m}.Infrastructure", [$"Laundry.{m}.Application", $"Laundry.{m}.Domain"]),
        P($"Laundry.{m}.Api", [$"Laundry.{m}.Application", $"Laundry.{m}.Contracts", $"Laundry.{m}.Infrastructure", BbApi]),
    ];

    private static List<ProjectInfo> Valid() =>
    [
        P("Host", [BbApi, "Laundry.Alpha.Api", "Laundry.Beta.Api"]),
        P(BbDomain, []),
        P(BbApi, [BbDomain]),
        .. ModuleProjects("Alpha", "Laundry.Beta.Contracts"),
        .. ModuleProjects("Beta"),
    ];

    // Returns the valid set with extra references and packages added to one project.
    private static List<ProjectInfo> Broken(string name, string[]? references = null, string[]? packages = null) =>
        Valid()
            .Select(p => p.Name != name
                ? p
                : p with
                {
                    ProjectReferences = [.. p.ProjectReferences, .. references ?? []],
                    PackageReferences = [.. p.PackageReferences, .. packages ?? []],
                })
            .ToList();

    private static void AssertSingle(IReadOnlyList<string> violations, string project, string reference)
    {
        var message = Assert.Single(violations);
        Assert.StartsWith($"{project} -> {reference}:", message);
    }

    [Fact]
    public void Loader_NameParsing_RejectsUnknownNames() =>
        Assert.Throws<InvalidOperationException>(() => P("Something.Else", []));

    [Fact]
    public void Valid_AllRulesPass() => Assert.Empty(DependencyRules.All(Valid()));

    [Fact]
    public void Rule1_Valid() => Assert.Empty(DependencyRules.DomainIsIsolated(Valid()));

    [Fact]
    public void Rule1_DomainReferencingInfrastructure_IsReported() =>
        AssertSingle(
            DependencyRules.DomainIsIsolated(Broken("Laundry.Alpha.Domain", ["Laundry.Alpha.Infrastructure"])),
            "Laundry.Alpha.Domain",
            "Laundry.Alpha.Infrastructure");

    [Fact]
    public void Rule1_DomainWithPackage_IsReported() =>
        AssertSingle(
            DependencyRules.DomainIsIsolated(Broken("Laundry.Alpha.Domain", packages: ["Npgsql"])),
            "Laundry.Alpha.Domain",
            "Npgsql");

    [Fact]
    public void Rule2_Valid() => Assert.Empty(DependencyRules.ContractsAreIsolated(Valid()));

    [Fact]
    public void Rule2_ContractsReferencingDomain_IsReported() =>
        AssertSingle(
            DependencyRules.ContractsAreIsolated(Broken("Laundry.Alpha.Contracts", ["Laundry.Alpha.Domain"])),
            "Laundry.Alpha.Contracts",
            "Laundry.Alpha.Domain");

    [Fact]
    public void Rule3_Valid() => Assert.Empty(DependencyRules.ApplicationAvoidsOuterLayers(Valid()));

    [Fact]
    public void Rule3_ApplicationReferencingInfrastructure_IsReported() =>
        AssertSingle(
            DependencyRules.ApplicationAvoidsOuterLayers(Broken("Laundry.Alpha.Application", ["Laundry.Alpha.Infrastructure"])),
            "Laundry.Alpha.Application",
            "Laundry.Alpha.Infrastructure");

    [Fact]
    public void Rule3_ApplicationReferencingApi_IsReported() =>
        AssertSingle(
            DependencyRules.ApplicationAvoidsOuterLayers(Broken("Laundry.Alpha.Application", ["Laundry.Alpha.Api"])),
            "Laundry.Alpha.Application",
            "Laundry.Alpha.Api");

    [Fact]
    public void Rule4_Valid() => Assert.Empty(DependencyRules.InfrastructureAvoidsApi(Valid()));

    [Fact]
    public void Rule4_InfrastructureReferencingApi_IsReported() =>
        AssertSingle(
            DependencyRules.InfrastructureAvoidsApi(Broken("Laundry.Alpha.Infrastructure", ["Laundry.Alpha.Api"])),
            "Laundry.Alpha.Infrastructure",
            "Laundry.Alpha.Api");

    [Fact]
    public void Rule5_Valid() => Assert.Empty(DependencyRules.CrossModuleOnlyThroughContracts(Valid()));

    [Theory]
    [InlineData("Domain")]
    [InlineData("Application")]
    [InlineData("Infrastructure")]
    [InlineData("Api")]
    public void Rule5_OtherModuleNonContracts_IsReported(string layer) =>
        AssertSingle(
            DependencyRules.CrossModuleOnlyThroughContracts(Broken("Laundry.Alpha.Application", [$"Laundry.Beta.{layer}"])),
            "Laundry.Alpha.Application",
            $"Laundry.Beta.{layer}");

    [Fact]
    public void Rule6_Valid() => Assert.Empty(DependencyRules.BuildingBlocksStayBelowModules(Valid()));

    [Fact]
    public void Rule6_BuildingBlocksDomainWithProject_IsReported() =>
        AssertSingle(
            DependencyRules.BuildingBlocksStayBelowModules(Broken(BbDomain, ["Laundry.Alpha.Contracts"])),
            BbDomain,
            "Laundry.Alpha.Contracts");

    [Fact]
    public void Rule6_BuildingBlocksDomainWithPackage_IsReported() =>
        AssertSingle(
            DependencyRules.BuildingBlocksStayBelowModules(Broken(BbDomain, packages: ["Npgsql"])),
            BbDomain,
            "Npgsql");

    [Fact]
    public void Rule6_BuildingBlocksApiReferencingModule_IsReported() =>
        AssertSingle(
            DependencyRules.BuildingBlocksStayBelowModules(Broken(BbApi, ["Laundry.Alpha.Contracts"])),
            BbApi,
            "Laundry.Alpha.Contracts");

    [Fact]
    public void Rule6_OtherBuildingBlocksReferencingModuleOrHost_IsReported()
    {
        var projects = Valid();
        projects.Add(P("Laundry.BuildingBlocks.Infrastructure", [BbDomain, "Laundry.Alpha.Contracts", "Host"]));

        var violations = DependencyRules.BuildingBlocksStayBelowModules(projects);

        Assert.Equal(2, violations.Count);
        Assert.All(violations, v => Assert.StartsWith("Laundry.BuildingBlocks.Infrastructure -> ", v));
    }

    [Fact]
    public void Rule7_Valid() => Assert.Empty(DependencyRules.NoReferenceToHostOrTests(Valid()));

    [Fact]
    public void Rule7_ModuleReferencingHost_IsReported() =>
        AssertSingle(
            DependencyRules.NoReferenceToHostOrTests(Broken("Laundry.Alpha.Api", ["Host"])),
            "Laundry.Alpha.Api",
            "Host");

    [Fact]
    public void Rule7_ModuleReferencingTestProject_IsReported() =>
        AssertSingle(
            DependencyRules.NoReferenceToHostOrTests(Broken("Laundry.Alpha.Domain", ["Laundry.Tests"])),
            "Laundry.Alpha.Domain",
            "Laundry.Tests");

    [Fact]
    public void Rule7_BuildingBlocksReferencingTestProject_IsReported() =>
        AssertSingle(
            DependencyRules.NoReferenceToHostOrTests(Broken(BbApi, ["Laundry.Tests"])),
            BbApi,
            "Laundry.Tests");

    [Fact]
    public void Rule8_Valid() => Assert.Empty(DependencyRules.OnlyHostReferencesModuleApi(Valid()));

    [Fact]
    public void Rule8_ModuleReferencingOtherModuleApi_IsReported() =>
        AssertSingle(
            DependencyRules.OnlyHostReferencesModuleApi(Broken("Laundry.Alpha.Application", ["Laundry.Beta.Api"])),
            "Laundry.Alpha.Application",
            "Laundry.Beta.Api");

    [Fact]
    public void Rule8_BuildingBlocksReferencingModuleApi_IsReported() =>
        AssertSingle(
            DependencyRules.OnlyHostReferencesModuleApi(Broken(BbApi, ["Laundry.Alpha.Api"])),
            BbApi,
            "Laundry.Alpha.Api");
}
