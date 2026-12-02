namespace Laundry.Telemetry.Domain;

public enum SampleOutcome
{
    Applied,
    NewBoot,
    Duplicate,
    OutOfOrder,
}

public enum StatusOutcome
{
    MarkedOffline,
    AlreadyOffline,
    IgnoredRetained,
}

// SeqGap is the number of missed seq values before an applied sample, 0 if none.
public readonly record struct SampleResult(SampleOutcome Outcome, long SeqGap);
