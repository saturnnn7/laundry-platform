namespace Laundry.Telemetry.Infrastructure.Retention;

// Section "Telemetry:Retention".
internal sealed class ReadingRetentionOptions
{
    public const string SectionName = "Telemetry:Retention";

    public TimeSpan ReadingsAge { get; set; } = TimeSpan.FromDays(3);

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    public int BatchSize { get; set; } = 10000;
}
