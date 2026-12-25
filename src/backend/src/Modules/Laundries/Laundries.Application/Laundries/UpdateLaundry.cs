using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

// A null field stays as it is.
public sealed record UpdateLaundryCommand(
    AccountId Caller,
    Guid LaundryId,
    string? Name,
    string? City,
    string? TimeZoneId,
    string? Currency,
    string? OpensAt,
    string? ClosesAt,
    string? Visibility);

public sealed class UpdateLaundryHandler(ILaundryRepository laundries, ILaundriesUnitOfWork unitOfWork)
{
    // The order of the checks is fixed: 1 not found (also a Private laundry of someone else),
    // 2 admin required, 3 validation of the whole result.
    public async Task<Result<LaundryView>> HandleAsync(UpdateLaundryCommand command, CancellationToken cancellationToken)
    {
        var laundry = await laundries.FindAsync(new LaundryId(command.LaundryId), cancellationToken);
        var role = laundry?.RoleOf(command.Caller);
        if (laundry is null || !LaundryAccess.CanSee(laundry.Visibility, role))
        {
            return LaundryRequestErrors.NotFound;
        }

        if (!LaundryAccess.CanManage(role))
        {
            return LaundryRequestErrors.AdminRequired;
        }

        var opensAt = laundry.OpensAt;
        if (command.OpensAt is not null)
        {
            var parsed = LaundryFormats.ParseTime(command.OpensAt);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            opensAt = parsed.Value;
        }

        var closesAt = laundry.ClosesAt;
        if (command.ClosesAt is not null)
        {
            var parsed = LaundryFormats.ParseTime(command.ClosesAt);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            closesAt = parsed.Value;
        }

        var visibility = laundry.Visibility;
        if (command.Visibility is not null)
        {
            var parsed = LaundryFormats.ParseVisibility(command.Visibility);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            visibility = parsed.Value;
        }

        var updated = laundry.UpdateSettings(
            command.Name ?? laundry.Name,
            command.City ?? laundry.City,
            command.TimeZoneId ?? laundry.TimeZoneId,
            command.Currency ?? laundry.Currency,
            opensAt,
            closesAt,
            visibility);
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        var saved = await unitOfWork.CommitAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        return LaundryView.From(laundry, role);
    }
}
