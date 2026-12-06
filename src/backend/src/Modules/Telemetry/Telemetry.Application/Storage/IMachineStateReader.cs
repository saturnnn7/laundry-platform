using Laundry.Telemetry.Domain;

namespace Laundry.Telemetry.Application.Storage;

// Query side. The states are read without tracking and in one query.
public interface IMachineStateReader
{
    // A machine with no state is missing from the result.
    Task<IReadOnlyDictionary<Guid, MachineState>> GetByIdsAsync(IReadOnlyCollection<Guid> machineIds, CancellationToken cancellationToken);
}
