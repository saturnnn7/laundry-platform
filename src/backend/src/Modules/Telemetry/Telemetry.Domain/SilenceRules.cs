namespace Laundry.Telemetry.Domain;

// How long a machine may stay silent before it counts as offline. The one place for these values.
// They are three report intervals: 10 s while running, 60 s otherwise.
public static class SilenceRules
{
    public static readonly TimeSpan Running = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan Other = TimeSpan.FromSeconds(180);

    public static TimeSpan ThresholdFor(MachinePhase phase) => phase switch
    {
        MachinePhase.Running => Running,
        MachinePhase.Idle or MachinePhase.Finished or MachinePhase.Fault => Other,
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, "Unknown machine phase."),
    };
}
