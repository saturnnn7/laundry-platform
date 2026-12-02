namespace Laundry.Telemetry.Infrastructure.Ingestion;

// Section "Telemetry:Ingestion". The largest message is 64 KiB, so the default stays modest.
internal sealed class IngestionOptions
{
    public const string SectionName = "Telemetry:Ingestion";
    public const int MaxQueueCapacity = 100000;

    public int QueueCapacity { get; set; } = 2000;
}
