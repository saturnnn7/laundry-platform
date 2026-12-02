using Laundry.Resources.Domain;

namespace Laundry.Resources.Infrastructure.Seed;

// Section "Seed:Resources". The defaults match the simulator.
internal sealed class ResourcesSeedOptions
{
    public const string SectionName = "Seed:Resources";
    public const int MaxCount = 100;

    public Guid LocationId { get; set; } = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");

    public string Kind { get; set; } = "washer";

    public int Count { get; set; } = 4;

    public bool TryGetKind(out MachineKind kind) =>
        Enum.TryParse(Kind?.Trim(), ignoreCase: true, out kind) && Enum.IsDefined(kind) && !int.TryParse(Kind.Trim(), out _);
}
