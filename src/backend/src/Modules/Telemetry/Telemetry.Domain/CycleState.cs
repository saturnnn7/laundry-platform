namespace Laundry.Telemetry.Domain;

// The effective state of a machine. Unknown is derived: the device reported offline or went silent.
public enum CycleState
{
    Unknown,
    Idle,
    Running,
    Finished,
    Fault,
}
