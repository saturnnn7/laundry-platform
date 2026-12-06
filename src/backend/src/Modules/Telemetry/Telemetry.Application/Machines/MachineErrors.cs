using Laundry.BuildingBlocks.Domain;

namespace Laundry.Telemetry.Application.Machines;

public static class MachineErrors
{
    public static readonly Error MachineNotFound =
        Error.NotFound("machine-not-found", "The machine was not found.");

    public static readonly Error LocationNotFound =
        Error.NotFound("location-not-found", "The location was not found.");

    public static readonly Error InvalidCursor =
        Error.Validation("invalid-cursor", "The cursor is not valid.");

    public static readonly Error InvalidLimit =
        Error.Validation("invalid-limit", $"The limit must be between {ListLocationMachinesHandler.MinLimit} and {ListLocationMachinesHandler.MaxLimit}.");
}
