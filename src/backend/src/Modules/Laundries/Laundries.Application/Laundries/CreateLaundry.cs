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
            Instants.WholeMicroseconds(timeProvider.GetUtcNow()));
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
}
