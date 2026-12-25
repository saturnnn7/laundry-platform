using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Laundries.Infrastructure.Laundries;

// The read side: it projects straight from the tables and loads no aggregate.
internal sealed class LaundryQueries(LaundriesDbContext context) : ILaundryQueries
{
    public async Task<LaundryView?> FindAsync(LaundryId id, AccountId caller, CancellationToken cancellationToken)
    {
        var row = await context.Laundries
            .AsNoTracking()
            .Where(l => l.Id == id)
            .Select(l => new
            {
                l.Id,
                l.Name,
                l.City,
                l.TimeZoneId,
                l.Currency,
                l.OpensAt,
                l.ClosesAt,
                l.Visibility,
                l.CreatedAt,
                Role = context.Memberships
                    .Where(m => m.LaundryId == l.Id && m.AccountId == caller)
                    .Select(m => (LaundryRole?)m.Role)
                    .FirstOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new LaundryView(
                row.Id.Value,
                row.Name,
                row.City,
                row.TimeZoneId,
                row.Currency,
                row.OpensAt,
                row.ClosesAt,
                row.Visibility,
                row.CreatedAt,
                row.Role);
    }

    public async Task<IReadOnlyList<MyLaundryView>> ListMineAsync(
        AccountId caller, Guid? afterLaundryId, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // The id is a converted type with no ordering operators, so the cursor test is plain SQL.
        // Both the test and the ORDER BY compare uuid values in the database.
        var memberships = afterLaundryId is { } after
            ? context.Memberships.FromSql($"SELECT * FROM laundries.memberships WHERE \"LaundryId\" > {after}")
            : context.Memberships;

        var rows = await memberships
            .AsNoTracking()
            .Where(m => m.AccountId == caller)
            .Join(context.Laundries, m => m.LaundryId, l => l.Id, (m, l) => new { l.Id, l.Name, l.City, l.Visibility, m.Role })
            .OrderBy(r => r.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return rows.Select(r => new MyLaundryView(r.Id.Value, r.Name, r.City, r.Visibility, r.Role)).ToList();
    }

    public async Task<IReadOnlyList<PublicLaundryView>> ListPublicAsync(
        string? name, string? city, Guid? afterLaundryId, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // As in the other lists: the cursor test on a converted id is plain SQL.
        var laundries = afterLaundryId is { } after
            ? context.Laundries.FromSql($"SELECT * FROM laundries.laundries WHERE \"Id\" > {after}")
            : context.Laundries;

        var query = laundries.AsNoTracking().Where(l => l.Visibility == Visibility.Public);
        if (name is not null)
        {
            var pattern = ContainsPattern(name);
            query = query.Where(l => EF.Functions.ILike(l.Name, pattern, LikeEscape));
        }

        if (city is not null)
        {
            var pattern = ContainsPattern(city);
            query = query.Where(l => EF.Functions.ILike(l.City, pattern, LikeEscape));
        }

        var rows = await query
            .OrderBy(l => l.Id)
            .Take(limit)
            .Select(l => new { l.Id, l.Name, l.City, l.TimeZoneId, l.Currency, l.OpensAt, l.ClosesAt })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new PublicLaundryView(r.Id.Value, r.Name, r.City, r.TimeZoneId, r.Currency, r.OpensAt, r.ClosesAt))
            .ToList();
    }

    private const string LikeEscape = "\\";

    // "%text%" for ILIKE, with the escape character, % and _ of the text made literal.
    private static string ContainsPattern(string text) =>
        "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";

    public async Task<IReadOnlyList<MemberRow>> ListMembersAsync(
        LaundryId laundryId, Guid? afterAccountId, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // As in the list of laundries: the cursor test on a converted id is plain SQL.
        var memberships = afterAccountId is { } after
            ? context.Memberships.FromSql($"SELECT * FROM laundries.memberships WHERE \"AccountId\" > {after}")
            : context.Memberships;

        var rows = await memberships
            .AsNoTracking()
            .Where(m => m.LaundryId == laundryId)
            .OrderBy(m => m.AccountId)
            .Take(limit)
            .Select(m => new { m.AccountId, m.Role, m.JoinedAt })
            .ToListAsync(cancellationToken);

        return rows.Select(r => new MemberRow(r.AccountId.Value, r.Role, r.JoinedAt)).ToList();
    }

    public async Task<IReadOnlyList<InviteRow>> ListInvitesAsync(
        LaundryId laundryId, Guid? afterInviteId, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // As in the other lists: the cursor test on a converted id is plain SQL.
        var invites = afterInviteId is { } after
            ? context.Invites.FromSql($"SELECT * FROM laundries.invites WHERE \"Id\" > {after}")
            : context.Invites;

        var rows = await invites
            .AsNoTracking()
            .Where(i => i.LaundryId == laundryId)
            .OrderBy(i => i.Id)
            .Take(limit)
            .Select(i => new { i.Id, i.Role, i.MaxUses, i.UsedCount, i.ExpiresAt, i.RevokedAt, i.CreatedAt })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new InviteRow(r.Id.Value, r.Role, r.MaxUses, r.UsedCount, r.ExpiresAt, r.RevokedAt, r.CreatedAt))
            .ToList();
    }
}
