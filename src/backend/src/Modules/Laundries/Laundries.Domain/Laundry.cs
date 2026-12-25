using Laundry.BuildingBlocks.Domain;

namespace Laundry.Laundries.Domain;

// A laundry and its members. The aggregate keeps one rule across the members: a laundry always has
// at least one Admin.
//
// Version counts the changes that must not run in parallel: a real change of the settings, a real
// role change or a removal. It is the concurrency token, so two requests that each remove "the
// other" Admin, or that each change one of the opening hours, cannot both succeed. Adding a member
// and an update that changes nothing do not change it.
//
// ChangeRole and RemoveMember need the members loaded, because they count the Admins. AddMember
// works on a laundry loaded without its members: it checks duplicates only among the loaded ones,
// and the primary key of the table is the final check.
public sealed class Laundry
{
    public const int NameMaxLength = 100;
    public const int CityMaxLength = 100;
    public const int TimeZoneIdMaxLength = 64;
    public const int CurrencyLength = 3;

    private readonly List<Membership> _memberships = [];

    private Laundry()
    {
    }

    public LaundryId Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string City { get; private set; } = string.Empty;

    public string TimeZoneId { get; private set; } = string.Empty;

    public string Currency { get; private set; } = string.Empty;

    public TimeOnly OpensAt { get; private set; }

    public TimeOnly ClosesAt { get; private set; }

    public Visibility Visibility { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public int Version { get; private set; }

    public IReadOnlyCollection<Membership> Memberships => _memberships.AsReadOnly();

    public static Result<Laundry> Create(
        AccountId creator,
        string? name,
        string? city,
        string? timeZoneId,
        string? currency,
        TimeOnly opensAt,
        TimeOnly closesAt,
        Visibility visibility,
        DateTimeOffset now,
        LaundryId? id = null)
    {
        if (creator.Value == Guid.Empty)
        {
            return LaundryErrors.AccountInvalid;
        }

        if (id is { Value: var given } && given == Guid.Empty)
        {
            return LaundryErrors.LaundryIdInvalid;
        }

        var settings = Validate(name, city, timeZoneId, currency, opensAt, closesAt, visibility);
        if (settings.IsFailure)
        {
            return settings.Error;
        }

        var utcNow = now.ToUniversalTime();
        var laundry = new Laundry
        {
            Id = id ?? LaundryId.New(),
            CreatedAt = utcNow,
            Version = 1,
        };
        laundry.Apply(settings.Value);
        laundry._memberships.Add(new Membership(laundry.Id, creator, LaundryRole.Admin, utcNow));
        return laundry;
    }

    // Changes every setting or none. A real change raises the Version, so two updates that were
    // read from the same state cannot both be saved: each may be valid alone and wrong together.
    // An update that changes nothing leaves the Version alone.
    public Result UpdateSettings(
        string? name,
        string? city,
        string? timeZoneId,
        string? currency,
        TimeOnly opensAt,
        TimeOnly closesAt,
        Visibility visibility)
    {
        var settings = Validate(name, city, timeZoneId, currency, opensAt, closesAt, visibility);
        if (settings.IsFailure)
        {
            return Result.Failure(settings.Error);
        }

        if (Apply(settings.Value))
        {
            Version++;
        }

        return Result.Success();
    }

    // The role of the account here, or null when it is not a member. Needs the members loaded.
    public LaundryRole? RoleOf(AccountId accountId) =>
        _memberships.Find(m => m.AccountId == accountId)?.Role;

    public Result<Membership> AddMember(AccountId accountId, LaundryRole role, DateTimeOffset now)
    {
        if (accountId.Value == Guid.Empty)
        {
            return LaundryErrors.AccountInvalid;
        }

        if (!Enum.IsDefined(role))
        {
            return LaundryErrors.RoleInvalid;
        }

        if (_memberships.Exists(m => m.AccountId == accountId))
        {
            return LaundryErrors.AlreadyMember;
        }

        var membership = new Membership(Id, accountId, role, now.ToUniversalTime());
        _memberships.Add(membership);
        return membership;
    }

    public Result ChangeRole(AccountId accountId, LaundryRole role)
    {
        if (!Enum.IsDefined(role))
        {
            return Result.Failure(LaundryErrors.RoleInvalid);
        }

        var member = _memberships.Find(m => m.AccountId == accountId);
        if (member is null)
        {
            return Result.Failure(LaundryErrors.MemberNotFound);
        }

        if (member.Role == role)
        {
            return Result.Success();
        }

        if (member.Role == LaundryRole.Admin && IsLastAdmin())
        {
            return Result.Failure(LaundryErrors.LastAdmin);
        }

        member.Role = role;
        Version++;
        return Result.Success();
    }

    // Leaving a laundry is removing yourself.
    public Result RemoveMember(AccountId accountId)
    {
        var member = _memberships.Find(m => m.AccountId == accountId);
        if (member is null)
        {
            return Result.Failure(LaundryErrors.MemberNotFound);
        }

        if (member.Role == LaundryRole.Admin && IsLastAdmin())
        {
            return Result.Failure(LaundryErrors.LastAdmin);
        }

        _memberships.Remove(member);
        Version++;
        return Result.Success();
    }

    private bool IsLastAdmin() => _memberships.Count(m => m.Role == LaundryRole.Admin) <= 1;

    // True when at least one value really changed.
    private bool Apply(Settings settings)
    {
        var changed = Name != settings.Name
            || City != settings.City
            || TimeZoneId != settings.TimeZoneId
            || Currency != settings.Currency
            || OpensAt != settings.OpensAt
            || ClosesAt != settings.ClosesAt
            || Visibility != settings.Visibility;

        Name = settings.Name;
        City = settings.City;
        TimeZoneId = settings.TimeZoneId;
        Currency = settings.Currency;
        OpensAt = settings.OpensAt;
        ClosesAt = settings.ClosesAt;
        Visibility = settings.Visibility;
        return changed;
    }

    private static Result<Settings> Validate(
        string? name,
        string? city,
        string? timeZoneId,
        string? currency,
        TimeOnly opensAt,
        TimeOnly closesAt,
        Visibility visibility)
    {
        var trimmedName = name?.Trim();
        if (string.IsNullOrEmpty(trimmedName) || trimmedName.Length > NameMaxLength || trimmedName.Any(char.IsControl))
        {
            return LaundryErrors.NameInvalid;
        }

        var trimmedCity = city?.Trim();
        if (string.IsNullOrEmpty(trimmedCity) || trimmedCity.Length > CityMaxLength || trimmedCity.Any(char.IsControl))
        {
            return LaundryErrors.CityInvalid;
        }

        if (!IanaTimeZone.IsValid(timeZoneId))
        {
            return LaundryErrors.TimeZoneInvalid;
        }

        if (currency is null || currency.Length != CurrencyLength || !currency.All(char.IsAsciiLetter))
        {
            return LaundryErrors.CurrencyInvalid;
        }

        if (!IsWholeMinute(opensAt) || !IsWholeMinute(closesAt))
        {
            return LaundryErrors.HoursNotWholeMinutes;
        }

        if (opensAt >= closesAt)
        {
            return LaundryErrors.HoursInvalid;
        }

        if (!Enum.IsDefined(visibility))
        {
            return LaundryErrors.VisibilityInvalid;
        }

        return new Settings(trimmedName, trimmedCity, timeZoneId!, currency.ToUpperInvariant(), opensAt, closesAt, visibility);
    }

    private static bool IsWholeMinute(TimeOnly time) => time.Ticks % TimeSpan.TicksPerMinute == 0;

    private readonly record struct Settings(
        string Name,
        string City,
        string TimeZoneId,
        string Currency,
        TimeOnly OpensAt,
        TimeOnly ClosesAt,
        Visibility Visibility);
}
