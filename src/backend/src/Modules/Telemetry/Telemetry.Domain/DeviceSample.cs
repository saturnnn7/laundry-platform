namespace Laundry.Telemetry.Domain;

// What the machine state needs from one telemetry reading. The parser already rejects impossible
// values, so a failed guard here is a bug in the caller.
public sealed record DeviceSample
{
    public DeviceSample(
        Guid bootId,
        long seq,
        DateTimeOffset deviceTs,
        MachinePhase phase,
        MachineStep? step,
        string? programId,
        int? remainingSec,
        bool doorClosed,
        bool locked,
        double? vibration,
        double? currentA,
        double? temperatureC,
        string? faultCode)
    {
        if (seq < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seq), "The sequence number must not be negative.");
        }

        if (remainingSec < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(remainingSec), "The remaining time must not be negative.");
        }

        if (!Enum.IsDefined(phase))
        {
            throw new ArgumentOutOfRangeException(nameof(phase), "Unknown machine phase.");
        }

        if (step is { } value && !Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(nameof(step), "Unknown machine step.");
        }

        if (phase == MachinePhase.Fault && string.IsNullOrEmpty(faultCode))
        {
            throw new ArgumentException("The fault phase needs a fault code.", nameof(faultCode));
        }

        BootId = bootId;
        Seq = seq;
        DeviceTs = deviceTs.ToUniversalTime();
        Phase = phase;
        Step = step;
        ProgramId = programId;
        RemainingSec = remainingSec;
        DoorClosed = doorClosed;
        Locked = locked;
        Vibration = vibration;
        CurrentA = currentA;
        TemperatureC = temperatureC;
        FaultCode = faultCode;
    }

    public Guid BootId { get; }

    public long Seq { get; }

    public DateTimeOffset DeviceTs { get; }

    public MachinePhase Phase { get; }

    public MachineStep? Step { get; }

    public string? ProgramId { get; }

    public int? RemainingSec { get; }

    public bool DoorClosed { get; }

    public bool Locked { get; }

    public double? Vibration { get; }

    public double? CurrentA { get; }

    public double? TemperatureC { get; }

    public string? FaultCode { get; }
}
