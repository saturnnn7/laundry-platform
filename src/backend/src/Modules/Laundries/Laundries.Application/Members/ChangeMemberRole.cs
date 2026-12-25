using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Contracts;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record ChangeMemberRoleCommand(AccountId Caller, Guid LaundryId, Guid Target, string? Role);

public sealed class ChangeMemberRoleHandler(
    ILaundryRepository laundries,
    ILaundriesUnitOfWork unitOfWork,
    IAccountEmails accountEmails)
{
    // The order of the checks is fixed: 1 not found (also a Private laundry of someone else),
    // 2 admin required, 3 the role, 4 member not found, 5 last admin, then the save.
    public async Task<Result<MemberView>> HandleAsync(ChangeMemberRoleCommand command, CancellationToken cancellationToken)
    {
        var laundry = await laundries.FindAsync(new LaundryId(command.LaundryId), cancellationToken);
        var callerRole = laundry?.RoleOf(command.Caller);
        if (laundry is null || !LaundryAccess.CanSee(laundry.Visibility, callerRole))
        {
            return LaundryRequestErrors.NotFound;
        }

        if (!LaundryAccess.CanManage(callerRole))
        {
            return LaundryRequestErrors.AdminRequired;
        }

        var role = LaundryFormats.ParseRole(command.Role);
        if (role.IsFailure)
        {
            return role.Error;
        }

        var target = new AccountId(command.Target);
        var changed = laundry.ChangeRole(target, role.Value);
        if (changed.IsFailure)
        {
            return changed.Error;
        }

        var saved = await unitOfWork.CommitAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        var member = laundry.Memberships.Single(m => m.AccountId == target);
        var emails = await accountEmails.GetEmailsAsync([command.Target], cancellationToken);
        return new MemberView(command.Target, emails.GetValueOrDefault(command.Target), member.Role, member.JoinedAt);
    }
}
