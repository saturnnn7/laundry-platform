using Laundry.Telemetry.Application.Messages;

namespace Laundry.Telemetry.Application.Storage;

public sealed record StoredDeviceEvent(
    Guid EventId,
    string DeviceId,
    Guid MachineId,
    Guid BootId,
    DeviceEventType Type,
    DateTimeOffset DeviceTs,
    DateTimeOffset ReceivedAt);
