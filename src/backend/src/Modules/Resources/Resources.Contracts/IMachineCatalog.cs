namespace Laundry.Resources.Contracts;

// Read-only questions about machines, for other modules.
public interface IMachineCatalog
{
    // Returns null for an unknown machine.
    Task<MachineDetails?> FindByIdAsync(Guid machineId, CancellationToken cancellationToken);

    // Machines of one location ordered by machine id ascending: at most limit machines with an id
    // greater than afterMachineId (all from the start when it is null).
    Task<IReadOnlyList<MachineDetails>> ListByLocationAsync(Guid locationId, Guid? afterMachineId, int limit, CancellationToken cancellationToken);
}
