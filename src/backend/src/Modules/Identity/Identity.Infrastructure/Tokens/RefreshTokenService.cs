using System.Security.Cryptography;
using System.Text;
using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;
using Laundry.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Laundry.Identity.Infrastructure.Tokens;

// The client gets 32 random bytes as base64url text. The database keeps the SHA-256 of the UTF-8
// bytes of that text, as 64 lowercase hex characters, so a copy of the table cannot be used to refresh.
internal sealed class RefreshTokenService(
    IdentityDbContext db,
    IAccountService accounts,
    TimeProvider time,
    ILogger<RefreshTokenService> logger) : IRefreshTokenService
{
    public async Task<RefreshToken> IssueAsync(AccountId account, CancellationToken cancellationToken)
    {
        var (token, row) = NewRow(account.Value, Guid.NewGuid());
        db.RefreshTokens.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return token;
    }

    public async Task<Result<RefreshedSession>> RotateAsync(string token, CancellationToken cancellationToken)
    {
        var invalid = Result.Failure<RefreshedSession>(IdentityErrors.InvalidRefreshToken);
        var hash = Hash(token);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var current = await db.RefreshTokens.AsNoTracking()
            .Where(r => r.TokenHash == hash)
            .Select(r => new { r.Id, r.UserId, r.FamilyId })
            .FirstOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return invalid;
        }

        // One statement decides who uses the token: of any number of parallel calls, exactly
        // one changes a row.
        var now = time.GetUtcNow();
        var changed = await db.RefreshTokens
            .Where(r => r.Id == current.Id && r.UsedAt == null && r.RevokedAt == null && r.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.UsedAt, now), cancellationToken);
        if (changed != 1)
        {
            // Not usable. If it was already used, someone shows it a second time: end the whole login.
            // The revoke is committed here, so the 401 does not undo it.
            var usedBefore = await db.RefreshTokens.AsNoTracking()
                .Where(r => r.Id == current.Id)
                .Select(r => r.UsedAt != null)
                .FirstOrDefaultAsync(cancellationToken);
            if (usedBefore)
            {
                await db.RefreshTokens
                    .Where(r => r.FamilyId == current.FamilyId && r.RevokedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(r => r.RevokedAt, now), cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                logger.LogWarning(
                    "A used refresh token was presented again. Family {FamilyId} of account {AccountId} is revoked.",
                    current.FamilyId,
                    current.UserId);
            }

            return invalid;
        }

        var account = await accounts.GetByIdAsync(new AccountId(current.UserId), cancellationToken);
        if (account.IsFailure)
        {
            return invalid;
        }

        var (next, row) = NewRow(current.UserId, current.FamilyId);
        db.RefreshTokens.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new RefreshedSession(account.Value, next);
    }

    public async Task RevokeFamilyAsync(string token, CancellationToken cancellationToken)
    {
        var hash = Hash(token);
        var familyId = await db.RefreshTokens.AsNoTracking()
            .Where(r => r.TokenHash == hash)
            .Select(r => (Guid?)r.FamilyId)
            .FirstOrDefaultAsync(cancellationToken);
        if (familyId is null)
        {
            return;
        }

        var now = time.GetUtcNow();
        await db.RefreshTokens
            .Where(r => r.FamilyId == familyId && r.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.RevokedAt, now), cancellationToken);
    }

    private (RefreshToken Token, RefreshTokenRow Row) NewRow(Guid userId, Guid familyId)
    {
        var value = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(RefreshTokenRules.TokenBytes));
        var now = time.GetUtcNow();
        var expiresAt = now + RefreshTokenRules.Lifetime;
        var row = new RefreshTokenRow
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = Hash(value),
            CreatedAt = now,
            ExpiresAt = expiresAt,
        };

        return (new RefreshToken(value, expiresAt), row);
    }

    internal static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
