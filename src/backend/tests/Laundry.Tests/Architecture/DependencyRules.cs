namespace Laundry.Tests.Architecture;

// Each rule takes the projects and returns violation messages. An empty list means the rule holds.
public static class DependencyRules
{
    public const string BuildingBlocksDomain = "Laundry.BuildingBlocks.Domain";
    public const string BuildingBlocksApi = "Laundry.BuildingBlocks.Api";
    public const string TestProject = "Laundry.Tests";

    public static IReadOnlyList<string> All(IReadOnlyList<ProjectInfo> projects) =>
    [
        .. DomainIsIsolated(projects),
        .. ContractsAreIsolated(projects),
        .. ApplicationAvoidsOuterLayers(projects),
        .. InfrastructureAvoidsApi(projects),
        .. CrossModuleOnlyThroughContracts(projects),
        .. BuildingBlocksStayBelowModules(projects),
        .. NoReferenceToHostOrTests(projects),
        .. OnlyHostReferencesModuleApi(projects),
    ];

    // Rule 1
    public static IReadOnlyList<string> DomainIsIsolated(IReadOnlyList<ProjectInfo> projects)
    {
        const string rule = "Rule 1: a module Domain project may reference only " + BuildingBlocksDomain + " and no package.";
        var result = new List<string>();
        foreach (var p in OfLayer(projects, ModuleLayer.Domain))
        {
            result.AddRange(p.ProjectReferences.Where(r => r != BuildingBlocksDomain).Select(r => Message(p, r, rule)));
            result.AddRange(p.PackageReferences.Select(r => Message(p, r, rule)));
        }

        return result;
    }

    // Rule 2
    public static IReadOnlyList<string> ContractsAreIsolated(IReadOnlyList<ProjectInfo> projects)
    {
        const string rule = "Rule 2: a module Contracts project may reference only " + BuildingBlocksDomain + ".";
        return OfLayer(projects, ModuleLayer.Contracts)
            .SelectMany(p => p.ProjectReferences.Where(r => r != BuildingBlocksDomain).Select(r => Message(p, r, rule)))
            .ToList();
    }

    // Rule 3
    public static IReadOnlyList<string> ApplicationAvoidsOuterLayers(IReadOnlyList<ProjectInfo> projects)
    {
        const string rule = "Rule 3: a module Application project must not reference an Infrastructure or Api project.";
        return OfLayer(projects, ModuleLayer.Application)
            .SelectMany(p => p.ProjectReferences
                .Where(r => LayerOf(r) is ModuleLayer.Infrastructure or ModuleLayer.Api)
                .Select(r => Message(p, r, rule)))
            .ToList();
    }

    // Rule 4
    public static IReadOnlyList<string> InfrastructureAvoidsApi(IReadOnlyList<ProjectInfo> projects)
    {
        const string rule = "Rule 4: a module Infrastructure project must not reference an Api project.";
        return OfLayer(projects, ModuleLayer.Infrastructure)
            .SelectMany(p => p.ProjectReferences.Where(r => LayerOf(r) == ModuleLayer.Api).Select(r => Message(p, r, rule)))
            .ToList();
    }

    // Rule 5
    public static IReadOnlyList<string> CrossModuleOnlyThroughContracts(IReadOnlyList<ProjectInfo> projects)
    {
        const string rule = "Rule 5: a module project may reference another module only through its Contracts project.";
        var result = new List<string>();
        foreach (var p in projects.Where(p => p.Kind == ProjectKind.Module))
        {
            foreach (var r in p.ProjectReferences)
            {
                if (ProjectInfo.TryParseName(r, out var kind, out var module, out var layer)
                    && kind == ProjectKind.Module
                    && module != p.Module
                    && layer != ModuleLayer.Contracts)
                {
                    result.Add(Message(p, r, rule));
                }
            }
        }

        return result;
    }

    // Rule 6
    public static IReadOnlyList<string> BuildingBlocksStayBelowModules(IReadOnlyList<ProjectInfo> projects)
    {
        var result = new List<string>();
        foreach (var p in projects.Where(p => p.Kind == ProjectKind.BuildingBlocks))
        {
            switch (p.Name)
            {
                case BuildingBlocksDomain:
                    const string domainRule = "Rule 6: " + BuildingBlocksDomain + " references no project and no package.";
                    result.AddRange(p.ProjectReferences.Select(r => Message(p, r, domainRule)));
                    result.AddRange(p.PackageReferences.Select(r => Message(p, r, domainRule)));
                    break;
                case BuildingBlocksApi:
                    const string apiRule = "Rule 6: " + BuildingBlocksApi + " may reference only " + BuildingBlocksDomain + ".";
                    result.AddRange(p.ProjectReferences.Where(r => r != BuildingBlocksDomain).Select(r => Message(p, r, apiRule)));
                    break;
                default:
                    const string otherRule = "Rule 6: a BuildingBlocks project must not reference a module project or the Host.";
                    result.AddRange(p.ProjectReferences.Where(IsModuleOrHost).Select(r => Message(p, r, otherRule)));
                    break;
            }
        }

        return result;
    }

    // Rule 7
    public static IReadOnlyList<string> NoReferenceToHostOrTests(IReadOnlyList<ProjectInfo> projects)
    {
        const string hostRule = "Rule 7: no project under src may reference the Host.";
        const string testRule = "Rule 7: no module or BuildingBlocks project may reference the test project.";
        var result = new List<string>();
        foreach (var p in projects)
        {
            result.AddRange(p.ProjectReferences.Where(r => r == ProjectInfo.HostName).Select(r => Message(p, r, hostRule)));
            if (p.Kind != ProjectKind.Host)
            {
                result.AddRange(p.ProjectReferences.Where(r => r == TestProject).Select(r => Message(p, r, testRule)));
            }
        }

        return result;
    }

    // Rule 8
    public static IReadOnlyList<string> OnlyHostReferencesModuleApi(IReadOnlyList<ProjectInfo> projects)
    {
        const string rule = "Rule 8: only the Host may reference a module Api project.";
        return projects
            .Where(p => p.Kind != ProjectKind.Host)
            .SelectMany(p => p.ProjectReferences.Where(r => LayerOf(r) == ModuleLayer.Api).Select(r => Message(p, r, rule)))
            .ToList();
    }

    private static IEnumerable<ProjectInfo> OfLayer(IReadOnlyList<ProjectInfo> projects, ModuleLayer layer) =>
        projects.Where(p => p.Kind == ProjectKind.Module && p.Layer == layer);

    // The layer of a referenced module project, or null for anything else.
    private static ModuleLayer? LayerOf(string name) =>
        ProjectInfo.TryParseName(name, out var kind, out _, out var layer) && kind == ProjectKind.Module ? layer : null;

    private static bool IsModuleOrHost(string name) =>
        ProjectInfo.TryParseName(name, out var kind, out _, out _) && kind is ProjectKind.Module or ProjectKind.Host;

    private static string Message(ProjectInfo project, string reference, string rule) =>
        $"{project.Name} -> {reference}: {rule}";
}
