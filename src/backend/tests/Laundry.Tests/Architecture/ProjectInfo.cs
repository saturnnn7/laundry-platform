using System.Text.RegularExpressions;

namespace Laundry.Tests.Architecture;

public enum ProjectKind
{
    Host,
    BuildingBlocks,
    Module,
}

public enum ModuleLayer
{
    Contracts,
    Domain,
    Application,
    Infrastructure,
    Api,
}

public sealed record ProjectInfo(
    string Name,
    ProjectKind Kind,
    string? Module,
    ModuleLayer? Layer,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> PackageReferences)
{
    public const string HostName = "Host";
    public const string BuildingBlocksPrefix = "Laundry.BuildingBlocks.";

    private static readonly Regex ModuleName = new(
        @"^Laundry\.(?<module>[A-Z][A-Za-z0-9]*)\.(?<layer>Contracts|Domain|Application|Infrastructure|Api)$",
        RegexOptions.CultureInvariant);

    // Names follow Host, Laundry.BuildingBlocks.<Layer> and Laundry.<Module>.<Layer>.
    public static bool TryParseName(string name, out ProjectKind kind, out string? module, out ModuleLayer? layer)
    {
        kind = default;
        module = null;
        layer = null;

        if (name == HostName)
        {
            kind = ProjectKind.Host;
            return true;
        }

        if (name.StartsWith(BuildingBlocksPrefix, StringComparison.Ordinal))
        {
            kind = ProjectKind.BuildingBlocks;
            return true;
        }

        var match = ModuleName.Match(name);
        if (!match.Success)
        {
            return false;
        }

        kind = ProjectKind.Module;
        module = match.Groups["module"].Value;
        layer = Enum.Parse<ModuleLayer>(match.Groups["layer"].Value);
        return true;
    }

    public static ProjectInfo FromName(
        string name,
        IEnumerable<string> projectReferences,
        IEnumerable<string>? packageReferences = null)
    {
        if (!TryParseName(name, out var kind, out var module, out var layer))
        {
            throw new InvalidOperationException(
                $"Project name '{name}' does not match Host, Laundry.BuildingBlocks.<Layer> or Laundry.<Module>.<Layer>.");
        }

        return new ProjectInfo(
            name,
            kind,
            module,
            layer,
            projectReferences.ToList(),
            (packageReferences ?? []).ToList());
    }
}
