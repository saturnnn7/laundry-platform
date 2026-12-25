using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Laundry.Laundries.Infrastructure.Laundries;

internal sealed class LaundryJoins(LaundriesDbContext context) : ILaundryJoins
{
    private const string UniqueViolation = "23505";

    public async Task<Result> JoinWithInviteAsync(
        InviteId inviteId,
        LaundryId laundryId,
        LaundryRole role,
        AccountId account,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var utcNow = now.ToUniversalTime();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        // The only place that changes the counter. One statement checks and counts: two requests
        // for the last use cannot both pass, because the second one waits for the row lock of the
        // first and then sees the new count. It reads nothing first, so there is nothing to go stale.
        var spent = await context.Database.ExecuteSqlAsync(
            $"""
            UPDATE laundries.invites
            SET "UsedCount" = "UsedCount" + 1
            WHERE "Id" = {inviteId.Value}
              AND "UsedCount" < "MaxUses"
              AND "RevokedAt" IS NULL
              AND "ExpiresAt" > {utcNow}
            """,
            cancellationToken);
        if (spent == 0)
        {
            return Result.Failure(LaundryRequestErrors.InviteNotFound);
        }

        var added = await AddMemberAsync(laundryId, account, role, utcNow, cancellationToken);
        if (added.IsFailure)
        {
            // Leaving the block without a commit rolls the use back.
            return added;
        }

        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    public Task<Result> JoinPublicAsync(LaundryId laundryId, AccountId account, DateTimeOffset now, CancellationToken cancellationToken) =>
        AddMemberAsync(laundryId, account, LaundryRole.Resident, now.ToUniversalTime(), cancellationToken);

    // The laundry is loaded without its members: adding a member does not read or change the Version.
    // The primary key (laundry, account) is the final check against a second join at the same time.
    private async Task<Result> AddMemberAsync(
        LaundryId laundryId, AccountId account, LaundryRole role, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var laundry = await context.Laundries.FirstOrDefaultAsync(l => l.Id == laundryId, cancellationToken);
        if (laundry is null)
        {
            return Result.Failure(LaundryRequestErrors.NotFound);
        }

        var added = laundry.AddMember(account, role, now);
        if (added.IsFailure)
        {
            return Result.Failure(added.Error);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: UniqueViolation })
        {
            return Result.Failure(LaundryErrors.AlreadyMember);
        }
    }
}
