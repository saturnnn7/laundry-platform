using Laundry.Telemetry.Domain;

namespace Laundry.Telemetry.Application.Storage;

// Command side only. Changes to a tracked state are saved by ITelemetryUnitOfWork.
public interface IMachineStateRepository
{
    // Returns null when the machine has no state yet.
    Task<MachineState?> FindAsync(Guid machineId, CancellationToken cancellationToken);

    void Add(MachineState state);
}
