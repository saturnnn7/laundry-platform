using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Laundry.Telemetry.Application.Messages;

namespace Laundry.Tests.Telemetry;

// Fixture lines come from the simulator dry run. Schemas are read from docs/api/contracts.
internal static class TelemetryTestData
{
    public sealed record Line(string File, string Topic, JsonObject Payload)
    {
        public DeviceTopic ParsedTopic => DeviceTopic.TryParse(Topic, out var t) ? t : throw new InvalidOperationException(Topic);

        public IncomingMessage ToMessage() => new(Topic, Encoding.UTF8.GetBytes(Payload.ToJsonString()), false, DateTimeOffset.UtcNow);
    }

    public static string RepoRoot { get; } = FindRepoRoot();

    public static string ContractsDir => Path.Combine(RepoRoot, "docs", "api", "contracts");

    public static IReadOnlyList<Line> All { get; } = LoadAll();

    public static IEnumerable<Line> OfChannel(DeviceChannel channel) => All.Where(l => l.ParsedTopic.Channel == channel);

    public static Line First(DeviceChannel channel, Func<JsonObject, bool>? where = null) =>
        OfChannel(channel).First(l => where is null || where(l.Payload));

    public static string ReadSchemaFile(string name) => File.ReadAllText(Path.Combine(ContractsDir, name + ".schema.json"));

    // A copy of the payload, changed by the action, as UTF-8 bytes.
    public static byte[] Edit(Line line, Action<JsonObject> change)
    {
        var copy = (JsonObject)line.Payload.DeepClone();
        change(copy);
        return Encoding.UTF8.GetBytes(copy.ToJsonString());
    }

    public static IncomingMessage Message(Line line, byte[] payload) => new(line.Topic, payload, false, DateTimeOffset.UtcNow);

    private static List<Line> LoadAll()
    {
        var lines = new List<Line>();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Telemetry", "Fixtures"), "*.jsonl").Order())
        {
            foreach (var text in File.ReadAllLines(file))
            {
                var node = JsonNode.Parse(text)!.AsObject();
                lines.Add(new Line(Path.GetFileName(file), node["topic"]!.GetValue<string>(), node["payload"]!.AsObject()));
            }
        }

        return lines;
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "docs", "api", "contracts")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("docs/api/contracts was not found above the test output.");
    }
}
