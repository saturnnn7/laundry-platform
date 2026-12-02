namespace Laundry.Telemetry.Domain;

// The last known state of one machine. It exists after the first accepted reading.
// The device is the authority: phase transitions are not checked.
public sealed class MachineState
{
    // For the storage mapping later.
    private MachineState()
    {
    }

    // A plain id; it comes from the Resources lookup.
    public Guid MachineId { get; private set; }

    public bool ReportedOnline { get; private set; }

    // Receive time of the last applied reading, UTC.
    public DateTimeOffset LastSeenAt { get; private set; }

    public DateTimeOffset LastDeviceTs { get; private set; }

    public Guid BootId { get; private set; }

    public long Seq { get; private set; }

    public MachinePhase Phase { get; private set; }

    public MachineStep? Step { get; private set; }

    public string? ProgramId { get; private set; }

    public int? RemainingSec { get; private set; }

    public bool DoorClosed { get; private set; }

    public bool Locked { get; private set; }

    public double? Vibration { get; private set; }

    public double? CurrentA { get; private set; }

    public double? TemperatureC { get; private set; }

    public string? FaultCode { get; private set; }

    public static MachineState Start(Guid machineId, DeviceSample sample, DateTimeOffset receivedAt)
    {
        if (machineId == Guid.Empty)
        {
            throw new ArgumentException("The machine id must not be empty.", nameof(machineId));
        }

        ArgumentNullException.ThrowIfNull(sample);

        var state = new MachineState { MachineId = machineId };
        state.Replace(sample, receivedAt);
        return state;
    }

    public SampleResult ApplySample(DeviceSample sample, DateTimeOffset receivedAt)
    {
        ArgumentNullException.ThrowIfNull(sample);

        if (sample.BootId == BootId)
        {
            if (sample.Seq == Seq)
            {
                return new SampleResult(SampleOutcome.Duplicate, 0);
            }

            if (sample.Seq < Seq)
            {
                return new SampleResult(SampleOutcome.OutOfOrder, 0);
            }

            var gap = sample.Seq - Seq - 1;
            Replace(sample, receivedAt);
            return new SampleResult(SampleOutcome.Applied, gap);
        }

        // Another boot: a restart if the device clock moved on, otherwise a late message of an older boot.
        if (sample.DeviceTs < LastDeviceTs)
        {
            return new SampleResult(SampleOutcome.OutOfOrder, 0);
        }

        Replace(sample, receivedAt);
        return new SampleResult(SampleOutcome.NewBoot, 0);
    }

    // For the last will and for a clean-stop offline status alike. An online status changes nothing:
    // only telemetry makes a machine alive.
    public StatusOutcome ApplyOfflineStatus(DateTimeOffset receivedAt, bool retained)
    {
        // A replay of a stored status must not contradict a fresh reading.
        if (retained && IsAlive(receivedAt))
        {
            return StatusOutcome.IgnoredRetained;
        }

        if (!ReportedOnline)
        {
            return StatusOutcome.AlreadyOffline;
        }

        ReportedOnline = false;
        return StatusOutcome.MarkedOffline;
    }

    public EffectiveState Evaluate(DateTimeOffset now)
    {
        var online = IsAlive(now);
        return new EffectiveState(
            MachineId,
            online,
            online ? ToCycleState(Phase) : CycleState.Unknown,
            LastSeenAt,
            LastDeviceTs,
            BootId,
            Seq,
            Phase,
            Step,
            ProgramId,
            RemainingSec,
            DoorClosed,
            Locked,
            Vibration,
            CurrentA,
            TemperatureC,
            FaultCode);
    }

    // The stored flag alone never keeps a machine alive: the last reading must be recent.
    private bool IsAlive(DateTimeOffset now)
    {
        if (!ReportedOnline)
        {
            return false;
        }

        var age = now - LastSeenAt;
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        return age <= SilenceRules.ThresholdFor(Phase);
    }

    private void Replace(DeviceSample sample, DateTimeOffset receivedAt)
    {
        BootId = sample.BootId;
        Seq = sample.Seq;
        LastDeviceTs = sample.DeviceTs;
        Phase = sample.Phase;
        Step = sample.Step;
        ProgramId = sample.ProgramId;
        RemainingSec = sample.RemainingSec;
        DoorClosed = sample.DoorClosed;
        Locked = sample.Locked;
        Vibration = sample.Vibration;
        CurrentA = sample.CurrentA;
        TemperatureC = sample.TemperatureC;
        FaultCode = sample.FaultCode;
        LastSeenAt = receivedAt.ToUniversalTime();
        ReportedOnline = true;
    }

    private static CycleState ToCycleState(MachinePhase phase) => phase switch
    {
        MachinePhase.Idle => CycleState.Idle,
        MachinePhase.Running => CycleState.Running,
        MachinePhase.Finished => CycleState.Finished,
        MachinePhase.Fault => CycleState.Fault,
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, "Unknown machine phase."),
    };
}
