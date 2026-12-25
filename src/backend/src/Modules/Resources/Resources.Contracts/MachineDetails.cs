namespace Laundry.Resources.Contracts;

public sealed record MachineDetails(Guid MachineId, Guid LocationId, string DeviceId, string? Name, MachineKind Kind);
