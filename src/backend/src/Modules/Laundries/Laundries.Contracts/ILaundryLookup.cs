namespace Laundry.Laundries.Contracts;

// What other modules may ask the Laundries module: the role of an account in a laundry, and whether
// a laundry exists and is Public. Ids are plain Guids.
public interface ILaundryLookup
{
    // The role of the account in the laundry, or null when the account is not a member or the
    // laundry does not exist.
    Task<LaundryMemberRole?> GetRoleAsync(Guid laundryId, Guid accountId, CancellationToken cancellationToken);

    Task<LaundryExistence> GetExistenceAsync(Guid laundryId, CancellationToken cancellationToken);
}

// The roles of a member, as this contract names them.
public enum LaundryMemberRole
{
    Resident,
    Technician,
    Admin,
}

public enum LaundryExistence
{
    Missing,
    Public,
    Private,
}
