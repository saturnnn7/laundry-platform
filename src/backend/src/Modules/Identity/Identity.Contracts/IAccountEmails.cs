namespace Laundry.Identity.Contracts;

// What other modules may ask Identity about accounts: the email of each account in a set, and
// nothing else. Ids are plain Guids.
public interface IAccountEmails
{
    // One query for the whole set. An id that Identity does not know is absent from the result.
    Task<IReadOnlyDictionary<Guid, string>> GetEmailsAsync(
        IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken);
}
