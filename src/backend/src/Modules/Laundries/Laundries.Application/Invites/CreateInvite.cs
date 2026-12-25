using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record CreateInviteCommand(AccountId Caller, Guid LaundryId, string? Role, int? MaxUses, string? ExpiresAt);

public sealed class CreateInviteHandler(
    ILaundryQueries queries,
    IInviteRepository invites,
    ILaundriesUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    // The order of the checks is fixed: 1 not found (also a Private laundry of someone else),
    // 2 admin required, 3 the input: role, uses, expiry.
    public async Task<Result<CreatedInviteView>> HandleAsync(CreateInviteCommand command, CancellationToken cancellationToken)
    {
        var laundryId = new LaundryId(command.LaundryId);
        var view = await queries.FindAsync(laundryId, command.Caller, cancellationToken);
        if (view is null || !LaundryAccess.CanSee(view.Visibility, view.Role))
        {
            return LaundryRequestErrors.NotFound;
        }

        if (!LaundryAccess.CanManage(view.Role))
        {
            return LaundryRequestErrors.AdminRequired;
        }

        // An unknown word is as wrong as Admin: an invite gives Resident or Technician only.
        var role = LaundryFormats.ParseRole(command.Role);
        if (role.IsFailure)
        {
            return LaundryErrors.InviteRoleInvalid;
        }

        var now = Instants.WholeMicroseconds(timeProvider.GetUtcNow());
        var expiresAt = LaundryFormats.ParseExpiresAt(command.ExpiresAt);

        // The domain checks the role, the uses and the range of the expiry, in that order. A
        // malformed expiry is reported after those, so the order stays the same for every body.
        var code = InviteCodes.Generate();
        var created = Invite.Create(
            laundryId,
            InviteCodes.Hash(code),
            role.Value,
            command.MaxUses ?? 0,
            expiresAt.IsSuccess ? Instants.WholeMicroseconds(expiresAt.Value) : now.AddDays(1),
            now);
        if (created.IsFailure)
        {
            return created.Error;
        }

        if (expiresAt.IsFailure)
        {
            return expiresAt.Error;
        }

        invites.Add(created.Value);
        var saved = await unitOfWork.CommitAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        var invite = created.Value;
        return new CreatedInviteView(
            new InviteView(invite.Id.Value, invite.Role, invite.MaxUses, invite.UsedCount, invite.ExpiresAt, invite.GetState(now), invite.CreatedAt),
            code);
    }
}
