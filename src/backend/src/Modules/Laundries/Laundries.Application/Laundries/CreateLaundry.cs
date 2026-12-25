using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Laundries.Application;

public sealed record CreateLaundryCommand(
    AccountId Caller,
    string? Name,
    string? City,
    string? TimeZoneId,
    string? Currency,
    string? OpensAt,
    string? ClosesAt,
    string? Visibility);

public sealed class CreateLaundryHandler(
    ILaundryRepository laundries,
    ILaundriesUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<Result<LaundryView>> HandleAsync(CreateLaundryCommand command, CancellationToken cancellationToken)
    {
        var opensAt = LaundryFormats.ParseTime(command.OpensAt);
        if (opensAt.IsFailure)
        {
            return opensAt.Error;
        }

        var closesAt = LaundryFormats.ParseTime(command.ClosesAt);
        if (closesAt.IsFailure)
        {
            return closesAt.Error;
        }

        var visibility = LaundryFormats.ParseVisibility(command.Visibility);
        if (visibility.IsFailure)
        {
            return visibility.Error;
        }

        var created = LaundryAggregate.Create(
            command.Caller,
            command.Name,
            command.City,
            command.TimeZoneId,
            command.Currency,
            opensAt.Value,
            closesAt.Value,
            visibility.Value,
            WholeMicroseconds(timeProvider.GetUtcNow()));
        if (created.IsFailure)
        {
            return created.Error;
        }

        laundries.Add(created.Value);
        var saved = await unitOfWork.CommitAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        return LaundryView.From(created.Value, LaundryRole.Admin);
    }

    // The database keeps microseconds. The answer to this request must show the same instant that
    // a later read shows, so the clock value is cut here, before it is stored.
    private static DateTimeOffset WholeMicroseconds(DateTimeOffset time) =>
        new(time.UtcTicks - (time.UtcTicks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
}
