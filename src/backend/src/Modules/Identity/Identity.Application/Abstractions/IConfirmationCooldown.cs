using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public interface IConfirmationCooldown
{
    // True when a new confirmation email may be sent to the account now. A true answer starts
    // the cooldown.
    bool TryStart(AccountId account);
}
