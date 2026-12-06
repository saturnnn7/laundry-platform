// Checks the license of every NuGet package of the backend solution, transitive packages included.
// Run from the repository root: dotnet run tools/check-licenses.cs -- [--solution PATH] [--self-test]
// Exit codes: 0 all packages pass, 1 at least one package fails, 2 the tool could not do its job.
// Only the base class library is used, so the script needs no package of its own.

using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;

try
{
    return Checker.Run(args);
}
catch (ToolException ex)
{
    Console.Error.WriteLine("error: " + ex.Message);
    return 2;
}

// The tool could not do its job: bad data file, restore failed, nuspec not found.
class ToolException(string message) : Exception(message);

record Package(string Id, string Version);

// What the nuspec says about the license. Expression is null when there is no SPDX expression.
record LicenseInfo(string? Expression, string Note);

enum Outcome
{
    Pass,
    PassByException,
    Fail,
}

record Verdict(Outcome Outcome, string Detail);

record ExceptionEntry(string Id, string Version, string Reason);

static class Checker
{
    const string SolutionPath = "src/backend/Laundry.slnx";
    const string AllowedFile = "tools/licenses-allowed.txt";
    const string ExceptionsFile = "tools/licenses-exceptions.txt";
    const string NoExpression = "no license expression";
    const string ExceptionRow = "allowed by exception";

    public static int Run(string[] args)
    {
        var solution = SolutionPath;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--self-test")
            {
                return SelfTest.Run();
            }

            if (args[i] == "--solution" && i + 1 < args.Length)
            {
                solution = args[++i];
            }
            else
            {
                throw new ToolException($"Unknown argument '{args[i]}'. Use --solution PATH or --self-test.");
            }
        }

        var root = FindRepoRoot();
        var allowed = ParseAllowlist(ReadDataFile(Path.Combine(root, AllowedFile)));
        var exceptions = ParseExceptions(ReadDataFile(Path.Combine(root, ExceptionsFile)));
        var solutionFile = Path.GetFullPath(Path.Combine(root, solution));
        if (!File.Exists(solutionFile))
        {
            throw new ToolException($"The solution file was not found: {solution}");
        }

        var packages = ListPackages(solutionFile);
        var packagesFolder = FindPackagesFolder();
        return Report(packages, packagesFolder, allowed, exceptions);
    }

    // ---- the run

    static int Report(List<Package> packages, string packagesFolder, HashSet<string> allowed, Dictionary<string, ExceptionEntry> exceptions)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var failures = new List<string>();
        var byException = new List<string>();
        var usedExceptions = new HashSet<string>();

        foreach (var package in packages)
        {
            var info = ReadNuspec(NuspecPath(packagesFolder, package));
            var label = info.Expression ?? NoExpression;
            var verdict = Judge(package, info, allowed, exceptions);

            // A package that passes by exception is counted in its own row, not under its license.
            var row = verdict.Outcome == Outcome.PassByException ? ExceptionRow : label;
            counts[row] = counts.GetValueOrDefault(row) + 1;

            if (verdict.Outcome == Outcome.Fail)
            {
                failures.Add($"FAIL {package.Id} {package.Version}: {label} ({verdict.Detail})");
            }
            else if (verdict.Outcome == Outcome.PassByException)
            {
                usedExceptions.Add(ExceptionKey(package.Id, package.Version));
                byException.Add($"EXCEPTION {package.Id} {package.Version}: {verdict.Detail}");
            }
        }

        Console.WriteLine($"Packages checked: {packages.Count}");
        Console.WriteLine();
        Console.WriteLine("License -> count");
        foreach (var (license, count) in counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal))
        {
            Console.WriteLine($"  {license} -> {count}");
        }

        Console.WriteLine();
        byException.ForEach(Console.WriteLine);
        foreach (var entry in exceptions.Where(e => !packages.Any(p => ExceptionKey(p.Id, p.Version) == e.Key)).Select(e => e.Value))
        {
            Console.WriteLine($"unused exception: {entry.Id} {entry.Version}");
        }

        failures.ForEach(Console.WriteLine);
        Console.WriteLine(failures.Count == 0 ? "OK: every package has an allowed license." : $"FAILED: {failures.Count} package(s) without an allowed license.");
        return failures.Count == 0 ? 0 : 1;
    }

    // A package passes with an allowed expression, or through an exception for its id and exact version.
    public static Verdict Judge(Package package, LicenseInfo info, HashSet<string> allowed, Dictionary<string, ExceptionEntry> exceptions)
    {
        if (info.Expression is not null && Spdx.IsAllowed(info.Expression, allowed))
        {
            return new Verdict(Outcome.Pass, "allowed");
        }

        if (exceptions.TryGetValue(ExceptionKey(package.Id, package.Version), out var entry))
        {
            return new Verdict(Outcome.PassByException, entry.Reason);
        }

        return new Verdict(Outcome.Fail, info.Expression is null ? info.Note : "not allowed by the allowlist");
    }

    // ---- data files

    static string ReadDataFile(string path) =>
        File.Exists(path) ? File.ReadAllText(path) : throw new ToolException($"The data file was not found: {path}");

    // One SPDX id per line, '#' starts a comment. Ids are compared without regard to case.
    public static HashSet<string> ParseAllowlist(string text)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in DataLines(text))
        {
            allowed.Add(line);
        }

        return allowed.Count > 0 ? allowed : throw new ToolException("The allowlist has no license.");
    }

    // One line per exception and per version: PackageId | Version | reason. All three fields are
    // required, so an upgrade of the package has to be looked at again.
    public static Dictionary<string, ExceptionEntry> ParseExceptions(string text)
    {
        var exceptions = new Dictionary<string, ExceptionEntry>();
        foreach (var line in DataLines(text))
        {
            var parts = line.Split('|', 3).Select(p => p.Trim()).ToArray();
            if (parts.Length < 3 || parts.Any(p => p.Length == 0))
            {
                throw new ToolException($"An exception needs a package id, a version and a reason ('PackageId | Version | reason'): {line}");
            }

            exceptions[ExceptionKey(parts[0], parts[1])] = new ExceptionEntry(parts[0], parts[1], parts[2]);
        }

        return exceptions;
    }

    // The id is compared without regard to case, the version must match exactly.
    static string ExceptionKey(string id, string version) => id.ToLowerInvariant() + "|" + version;

    static IEnumerable<string> DataLines(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'));

    // ---- nuspec

    // Reads the license of one package. Only type="expression" counts.
    public static LicenseInfo ReadLicense(XDocument nuspec)
    {
        var metadata = nuspec.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
        var license = metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "license");
        if (license is null)
        {
            var hasUrl = metadata?.Elements().Any(e => e.Name.LocalName == "licenseUrl") ?? false;
            return new LicenseInfo(null, hasUrl ? "only a licenseUrl" : "no license element");
        }

        var type = (string?)license.Attribute("type");
        var value = license.Value.Trim();
        if (string.Equals(type, "expression", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
        {
            return new LicenseInfo(value, "expression");
        }

        return new LicenseInfo(null, $"license element of type '{type ?? "none"}', not an expression");
    }

    static LicenseInfo ReadNuspec(string path)
    {
        if (!File.Exists(path))
        {
            throw new ToolException($"The nuspec file was not found: {path}. Run 'dotnet restore' first.");
        }

        return ReadLicense(XDocument.Load(path));
    }

    // The global packages folder keeps ids and versions in lower case.
    static string NuspecPath(string packagesFolder, Package package)
    {
        var id = package.Id.ToLowerInvariant();
        return Path.Combine(packagesFolder, id, package.Version.ToLowerInvariant(), id + ".nuspec");
    }

    static string FindPackagesFolder()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment;
        }

        var result = Exec("dotnet", ["nuget", "locals", "global-packages", "--list"]);
        const string prefix = "global-packages:";
        var line = result.Output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        if (result.ExitCode != 0 || line is null)
        {
            throw new ToolException("Could not find the NuGet global packages folder.");
        }

        return line[prefix.Length..].Trim();
    }

    // ---- package list

    // Lists packages from 'dotnet list ... --format json'. If the assets files are missing, restore once and retry.
    static List<Package> ListPackages(string solutionFile)
    {
        var packages = TryList(solutionFile);
        if (packages is null)
        {
            Console.WriteLine("Restoring the solution first.");
            var restore = Exec("dotnet", ["restore", solutionFile]);
            if (restore.ExitCode != 0)
            {
                throw new ToolException("dotnet restore failed:" + Environment.NewLine + restore.Output);
            }

            packages = TryList(solutionFile)
                ?? throw new ToolException("dotnet list package failed after a restore.");
        }

        return packages;
    }

    static List<Package>? TryList(string solutionFile)
    {
        var result = Exec("dotnet", ["list", solutionFile, "package", "--include-transitive", "--format", "json"]);
        if (result.ExitCode != 0)
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(result.Output);
            return ReadPackages(json.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Every package once per id and version, whatever project or framework it comes from.
    static List<Package>? ReadPackages(JsonElement root)
    {
        // Problems such as a missing assets file mean the list is incomplete.
        if (root.TryGetProperty("problems", out var problems) && problems.GetArrayLength() > 0)
        {
            return null;
        }

        var found = new Dictionary<string, Package>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in root.GetProperty("projects").EnumerateArray())
        {
            if (!project.TryGetProperty("frameworks", out var frameworks))
            {
                continue;
            }

            foreach (var framework in frameworks.EnumerateArray())
            {
                foreach (var list in new[] { "topLevelPackages", "transitivePackages" })
                {
                    if (!framework.TryGetProperty(list, out var items))
                    {
                        continue;
                    }

                    foreach (var item in items.EnumerateArray())
                    {
                        var package = new Package(item.GetProperty("id").GetString()!, item.GetProperty("resolvedVersion").GetString()!);
                        found[package.Id + "/" + package.Version] = package;
                    }
                }
            }
        }

        return found.Values.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Version, StringComparer.Ordinal).ToList();
    }

    // ---- helpers

    static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "tools", "check-licenses.cs")))
            {
                return dir.FullName;
            }
        }

        throw new ToolException("Run the tool from the repository root.");
    }

    // Runs a process and returns its exit code and its output. Both streams are read, so a full pipe cannot block it.
    static (int ExitCode, string Output) Exec(string file, string[] arguments)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new ToolException($"Could not start {file}.");
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + errors.Result);
    }
}

// Evaluates an SPDX license expression against the allowlist.
// Grammar: or := and ("OR" and)*   and := term ("AND" term)*   term := "(" or ")" | id ["WITH" id]
// A WITH clause is never allowed. An expression that cannot be read is not allowed.
static class Spdx
{
    public static bool IsAllowed(string expression, HashSet<string> allowed)
    {
        var tokens = Tokenize(expression);
        var position = 0;
        var result = ParseOr(tokens, ref position, allowed, out var ok);
        return ok && position == tokens.Count && result;
    }

    static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var word = new System.Text.StringBuilder();
        void Flush()
        {
            if (word.Length > 0)
            {
                tokens.Add(word.ToString());
                word.Clear();
            }
        }

        foreach (var c in text)
        {
            if (c is '(' or ')')
            {
                Flush();
                tokens.Add(c.ToString());
            }
            else if (char.IsWhiteSpace(c))
            {
                Flush();
            }
            else
            {
                word.Append(c);
            }
        }

        Flush();
        return tokens;
    }

    static bool IsWord(string token, string word) => string.Equals(token, word, StringComparison.OrdinalIgnoreCase);

    static bool ParseOr(List<string> tokens, ref int position, HashSet<string> allowed, out bool ok)
    {
        var result = ParseAnd(tokens, ref position, allowed, out ok);
        while (ok && position < tokens.Count && IsWord(tokens[position], "OR"))
        {
            position++;
            var right = ParseAnd(tokens, ref position, allowed, out ok);
            result = result || right;
        }

        return result;
    }

    static bool ParseAnd(List<string> tokens, ref int position, HashSet<string> allowed, out bool ok)
    {
        var result = ParseTerm(tokens, ref position, allowed, out ok);
        while (ok && position < tokens.Count && IsWord(tokens[position], "AND"))
        {
            position++;
            var right = ParseTerm(tokens, ref position, allowed, out ok);
            result = result && right;
        }

        return result;
    }

    static bool ParseTerm(List<string> tokens, ref int position, HashSet<string> allowed, out bool ok)
    {
        ok = false;
        if (position >= tokens.Count)
        {
            return false;
        }

        var token = tokens[position++];
        if (token == "(")
        {
            var inner = ParseOr(tokens, ref position, allowed, out ok);
            if (!ok || position >= tokens.Count || tokens[position] != ")")
            {
                ok = false;
                return false;
            }

            position++;
            return inner;
        }

        if (token == ")" || IsWord(token, "AND") || IsWord(token, "OR") || IsWord(token, "WITH"))
        {
            return false;
        }

        ok = true;
        if (position < tokens.Count && IsWord(tokens[position], "WITH"))
        {
            position += 2;
            return false;
        }

        return allowed.Contains(token);
    }
}

// Built-in samples: no restore, no network.
static class SelfTest
{
    static int _failed;

    public static int Run()
    {
        var allowed = Checker.ParseAllowlist("# test\nMIT\nApache-2.0\nBSD-2-Clause\nBSD-3-Clause\nISC\nPostgreSQL\n");

        CheckExpression("MIT", true, allowed);
        CheckExpression("mit", true, allowed);
        CheckExpression("GPL-3.0-only", false, allowed);
        CheckExpression("MIT OR GPL-3.0-only", true, allowed);
        CheckExpression("MIT AND GPL-3.0-only", false, allowed);
        CheckExpression("(MIT OR Apache-2.0) AND BSD-3-Clause", true, allowed);
        CheckExpression("(MIT OR Apache-2.0) AND GPL-3.0-only", false, allowed);
        CheckExpression("Apache-2.0 WITH LLVM-exception", false, allowed);
        CheckExpression("MIT OR (Apache-2.0", false, allowed);

        CheckNuspec("<package><metadata><license type=\"expression\">MIT</license></metadata></package>", "MIT");
        CheckNuspec("<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><license type=\"expression\">Apache-2.0</license></metadata></package>", "Apache-2.0");
        CheckNuspec("<package><metadata><id>x</id></metadata></package>", null);
        CheckNuspec("<package><metadata><licenseUrl>https://example.org/license</licenseUrl></metadata></package>", null);
        CheckNuspec("<package><metadata><license type=\"file\">LICENSE.txt</license></metadata></package>", null);

        CheckException();
        Console.WriteLine(_failed == 0 ? "Self-test passed." : $"Self-test FAILED: {_failed} check(s).");
        return _failed == 0 ? 0 : 1;
    }

    static void CheckExpression(string expression, bool expected, HashSet<string> allowed) =>
        Expect(Spdx.IsAllowed(expression, allowed) == expected, $"'{expression}' should be {(expected ? "allowed" : "refused")}");

    static void CheckNuspec(string xml, string? expected) =>
        Expect(Checker.ReadLicense(XDocument.Parse(xml)).Expression == expected, $"nuspec should give '{expected ?? "no license expression"}': {xml}");

    static void CheckException()
    {
        var allowed = Checker.ParseAllowlist("MIT");
        var package = new Package("Some.Package", "1.0.0");
        var noLicense = new LicenseInfo(null, "no license element");

        var none = Checker.Judge(package, noLicense, allowed, []);
        Expect(none.Outcome == Outcome.Fail, "a package with no license should fail");

        var exceptions = Checker.ParseExceptions("# header\nsome.package | 1.0.0 | vendor confirmed the terms\n");
        var through = Checker.Judge(package, noLicense, allowed, exceptions);
        Expect(through.Outcome == Outcome.PassByException, "an exception with the matching version should let the package through");

        var otherVersion = Checker.Judge(package with { Version = "1.0.1" }, noLicense, allowed, exceptions);
        Expect(otherVersion.Outcome == Outcome.Fail, "the same id with another version should fail");

        Expect(Rejects("Some.Package | 1.0.0 |   \n"), "an exception without a reason should be an error");
        Expect(Rejects("Some.Package |  | a reason\n"), "an exception without a version should be an error");
        Expect(Rejects("Some.Package | a reason\n"), "an exception with only two fields should be an error");
    }

    static bool Rejects(string exceptionsText)
    {
        try
        {
            Checker.ParseExceptions(exceptionsText);
            return false;
        }
        catch (ToolException)
        {
            return true;
        }
    }

    static void Expect(bool condition, string message)
    {
        if (!condition)
        {
            _failed++;
            Console.WriteLine("FAILED: " + message);
        }
    }
}
