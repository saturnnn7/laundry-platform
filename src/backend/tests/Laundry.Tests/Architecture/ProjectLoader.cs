using System.Xml.Linq;

namespace Laundry.Tests.Architecture;

public static class ProjectLoader
{
    public static string FindBackendRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Laundry.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Laundry.slnx was not found in any parent folder of '{AppContext.BaseDirectory}'.");
    }

    public static IReadOnlyList<ProjectInfo> Load()
    {
        var srcDir = Path.Combine(FindBackendRoot(), "src");
        if (!Directory.Exists(srcDir))
        {
            throw new InvalidOperationException($"Folder '{srcDir}' does not exist.");
        }

        var projects = Directory
            .EnumerateFiles(srcDir, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(Path.GetRelativePath(srcDir, path)))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(Read)
            .ToList();

        if (projects.Count == 0)
        {
            throw new InvalidOperationException($"No csproj file was found under '{srcDir}'.");
        }

        return projects;
    }

    private static bool IsBuildOutput(string relativePath) =>
        relativePath.Split('/', '\\').Any(part => part is "bin" or "obj");

    private static ProjectInfo Read(string path)
    {
        var root = XDocument.Load(path).Root
            ?? throw new InvalidOperationException($"'{path}' has no root element.");

        var projectReferences = root
            .Descendants("ProjectReference")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .Select(include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/')))
            .ToList();

        var packageReferences = root
            .Descendants("PackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .ToList();

        return ProjectInfo.FromName(Path.GetFileNameWithoutExtension(path), projectReferences, packageReferences);
    }
}
