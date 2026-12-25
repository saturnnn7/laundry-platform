using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Application;

public static class ProgramErrors
{
    public static readonly Error NotFound =
        Error.NotFound("program-not-found", "The laundry has no program with this key.");

    public static readonly Error KeyTaken =
        Error.Conflict("program-key-taken", "The laundry already has a program with this key.");

    public static readonly Error FieldImmutable =
        Error.Validation("program-field-immutable", "The key and the kind of a program cannot be changed. Send only the name and the minutes.");

    public static readonly Error KindInvalid =
        Error.Validation("program-kind-invalid", "The program kind must be washer or dryer.");
}
