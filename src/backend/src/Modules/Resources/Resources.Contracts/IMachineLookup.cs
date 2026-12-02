namespace Laundry.Resources.Contracts;

public interface IMachineLookup
{
    // The match is case-sensitive. Returns null for an unknown or badly formed device id.
    Task<MachineRef?> FindByDeviceIdAsync(string deviceId, CancellationToken ct);
}
