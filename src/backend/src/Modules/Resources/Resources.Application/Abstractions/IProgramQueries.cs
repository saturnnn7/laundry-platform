using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

// Query side: reads straight from the database and loads no aggregate.
public interface IProgramQueries
{
    // The programs of one laundry ordered by id ascending: at most limit programs with an id greater
    // than afterId (all from the start when it is null), of one kind when kind is given.
    Task<IReadOnlyList<ProgramRow>> ListAsync(Guid laundryId, MachineKind? kind, Guid? afterId, int limit, CancellationToken cancellationToken);
}

public sealed record ProgramRow(Guid Id, string Key, MachineKind Kind, string Name, int Minutes);
