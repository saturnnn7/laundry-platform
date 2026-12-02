namespace Laundry.Resources.Contracts;

public sealed record MachineRef(Guid MachineId, Guid LocationId, string DeviceId, MachineKind Kind);
