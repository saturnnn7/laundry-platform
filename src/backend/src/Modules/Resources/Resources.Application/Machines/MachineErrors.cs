using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Application;

public static class MachineErrors
{
    // Also the answer for a Private laundry the caller is not a member of. It must look the same.
    public static readonly Error LaundryNotFound =
        Error.NotFound("laundry-not-found", "The laundry was not found.");

    // Also the answer for a machine of a laundry the caller may not see.
    public static readonly Error MachineNotFound =
        Error.NotFound("machine-not-found", "The machine was not found.");

    public static readonly Error AdminRequired =
        Error.Forbidden("laundry-admin-required", "Only an admin of the laundry can do this.");

    public static readonly Error DeviceIdTaken =
        Error.Conflict("device-id-taken", "A machine with this device id is already registered.");

    public static readonly Error FieldImmutable =
        Error.Validation("machine-field-immutable", "The device id and the kind of a machine cannot be changed. Send only the name.");

    public static readonly Error KindInvalid =
        Error.Validation("machine-kind-invalid", "The machine kind must be washer or dryer.");
}
