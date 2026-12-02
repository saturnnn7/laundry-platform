using Laundry.Telemetry.Domain;

namespace Laundry.Tests.Telemetry;

public class MachineStateTests
{
    private static readonly Guid MachineId = Guid.Parse("5a0f7c1e-3b2d-4c6a-9e84-1f2a3b4c5d6e");
    private static readonly Guid Boot1 = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Boot2 = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static DeviceSample Sample(
        long seq,
        MachinePhase phase = MachinePhase.Idle,
        Guid? boot = null,
        DateTimeOffset? deviceTs = null,
        MachineStep? step = null,
        string? programId = null,
        int? remainingSec = null,
        string? faultCode = null,
        bool doorClosed = true,
        bool locked = false) =>
        new(
            boot ?? Boot1,
            seq,
            deviceTs ?? T0.AddSeconds(seq),
            phase,
            step,
            programId,
            remainingSec,
            doorClosed,
            locked,
            vibration: 0.5,
            currentA: 1.25,
            temperatureC: 30.5,
            faultCode);

    private static MachineState Started(DeviceSample? sample = null, DateTimeOffset? at = null) =>
        MachineState.Start(MachineId, sample ?? Sample(0), at ?? T0);

    // ---- start

    [Fact]
    public void Start_CopiesEveryFieldAndIsOnline()
    {
        var sample = new DeviceSample(Boot1, 7, T0.AddSeconds(-2), MachinePhase.Running, MachineStep.Rinse, "cottons", 600, false, true, 1.5, 2.5, 40.0, null);

        var state = MachineState.Start(MachineId, sample, T0);

        Assert.Equal(MachineId, state.MachineId);
        Assert.True(state.ReportedOnline);
        Assert.Equal(T0, state.LastSeenAt);
        Assert.Equal(T0.AddSeconds(-2), state.LastDeviceTs);
        Assert.Equal(Boot1, state.BootId);
        Assert.Equal(7, state.Seq);
        Assert.Equal(MachinePhase.Running, state.Phase);
        Assert.Equal(MachineStep.Rinse, state.Step);
        Assert.Equal("cottons", state.ProgramId);
        Assert.Equal(600, state.RemainingSec);
        Assert.False(state.DoorClosed);
        Assert.True(state.Locked);
        Assert.Equal(1.5, state.Vibration);
        Assert.Equal(2.5, state.CurrentA);
        Assert.Equal(40.0, state.TemperatureC);
        Assert.Null(state.FaultCode);
        var effective = state.Evaluate(T0);
        Assert.True(effective.IsOnline);
        Assert.Equal(CycleState.Running, effective.CycleState);
    }

    [Fact]
    public void Start_EmptyMachineId_Throws() =>
        Assert.ThrowsAny<ArgumentException>(() => MachineState.Start(Guid.Empty, Sample(0), T0));

    [Fact]
    public void Start_ConvertsReceiveTimeToUtc()
    {
        var state = MachineState.Start(MachineId, Sample(0), new DateTimeOffset(2026, 12, 2, 14, 0, 0, TimeSpan.FromHours(2)));

        Assert.Equal(T0, state.LastSeenAt);
        Assert.Equal(TimeSpan.Zero, state.LastSeenAt.Offset);
    }

    // ---- cycle

    [Fact]
    public void Cycle_IdleRunningFinishedIdle_ReplacesOptionalFields()
    {
        var state = Started(Sample(0));

        var running = state.ApplySample(Sample(1, MachinePhase.Running, step: MachineStep.Wash, programId: "eco", remainingSec: 900, doorClosed: true, locked: true), T0.AddSeconds(1));
        Assert.Equal(new SampleResult(SampleOutcome.Applied, 0), running);
        Assert.Equal(MachineStep.Wash, state.Step);
        Assert.Equal("eco", state.ProgramId);
        Assert.Equal(900, state.RemainingSec);
        Assert.True(state.Locked);

        state.ApplySample(Sample(2, MachinePhase.Finished, programId: "eco", remainingSec: 0, locked: false), T0.AddSeconds(2));
        Assert.Equal(MachinePhase.Finished, state.Phase);
        Assert.Null(state.Step);
        Assert.Equal("eco", state.ProgramId);
        Assert.Equal(0, state.RemainingSec);
        Assert.False(state.Locked);

        state.ApplySample(Sample(3, MachinePhase.Idle, doorClosed: false), T0.AddSeconds(3));
        Assert.Equal(MachinePhase.Idle, state.Phase);
        Assert.Null(state.Step);
        Assert.Null(state.ProgramId);
        Assert.Null(state.RemainingSec);
        Assert.False(state.DoorClosed);
        Assert.Equal(3, state.Seq);
        Assert.Equal(T0.AddSeconds(3), state.LastSeenAt);
        Assert.Equal(T0.AddSeconds(3), state.LastDeviceTs);
    }

    [Fact]
    public void Fault_ThenCleared_DropsTheFaultCode()
    {
        var state = Started(Sample(0));

        state.ApplySample(Sample(1, MachinePhase.Fault, faultCode: "E_DOOR"), T0.AddSeconds(1));
        Assert.Equal("E_DOOR", state.FaultCode);
        Assert.Equal(CycleState.Fault, state.Evaluate(T0.AddSeconds(1)).CycleState);

        state.ApplySample(Sample(2, MachinePhase.Idle), T0.AddSeconds(2));
        Assert.Null(state.FaultCode);
        Assert.Equal(CycleState.Idle, state.Evaluate(T0.AddSeconds(2)).CycleState);
    }

    [Fact]
    public void Evaluate_FollowsEveryPhase()
    {
        foreach (var (phase, expected) in new[]
        {
            (MachinePhase.Idle, CycleState.Idle),
            (MachinePhase.Running, CycleState.Running),
            (MachinePhase.Finished, CycleState.Finished),
            (MachinePhase.Fault, CycleState.Fault),
        })
        {
            var state = Started(Sample(0, phase, faultCode: phase == MachinePhase.Fault ? "E_X" : null));

            Assert.Equal(expected, state.Evaluate(T0).CycleState);
        }
    }

    // ---- seq

    [Fact]
    public void SeqGap_IsReported_NotTreatedAsAnError()
    {
        var state = Started(Sample(0));

        var result = state.ApplySample(Sample(4), T0.AddSeconds(4));

        Assert.Equal(new SampleResult(SampleOutcome.Applied, 3), result);
        Assert.Equal(4, state.Seq);
    }

    [Fact]
    public void NextSeq_HasNoGap()
    {
        var state = Started(Sample(0));

        Assert.Equal(0, state.ApplySample(Sample(1), T0.AddSeconds(1)).SeqGap);
    }

    [Fact]
    public void Duplicate_ChangesNothing()
    {
        var state = Started(Sample(5, MachinePhase.Idle));
        var again = Sample(5, MachinePhase.Running, step: MachineStep.Fill, remainingSec: 10);

        var result = state.ApplySample(again, T0.AddSeconds(30));

        Assert.Equal(new SampleResult(SampleOutcome.Duplicate, 0), result);
        Assert.Equal(T0, state.LastSeenAt);
        Assert.Equal(MachinePhase.Idle, state.Phase);
        Assert.Null(state.Step);
        Assert.Null(state.RemainingSec);
        Assert.Equal(5, state.Seq);
    }

    [Fact]
    public void OutOfOrder_SameBoot_ChangesNothing()
    {
        var state = Started(Sample(5));

        var result = state.ApplySample(Sample(3, MachinePhase.Running, step: MachineStep.Fill), T0.AddSeconds(30));

        Assert.Equal(new SampleResult(SampleOutcome.OutOfOrder, 0), result);
        Assert.Equal(T0, state.LastSeenAt);
        Assert.Equal(MachinePhase.Idle, state.Phase);
        Assert.Equal(5, state.Seq);
    }

    // ---- boot

    [Fact]
    public void NewBoot_WithLaterDeviceTime_ReplacesBootAndSeq()
    {
        var state = Started(Sample(40));

        var result = state.ApplySample(Sample(0, boot: Boot2, deviceTs: T0.AddMinutes(5)), T0.AddMinutes(5));

        Assert.Equal(new SampleResult(SampleOutcome.NewBoot, 0), result);
        Assert.Equal(Boot2, state.BootId);
        Assert.Equal(0, state.Seq);
        Assert.Equal(T0.AddMinutes(5), state.LastSeenAt);
    }

    [Fact]
    public void NewBoot_IsAppliedWhateverItsSeq()
    {
        var state = Started(Sample(2));

        var result = state.ApplySample(Sample(9, boot: Boot2, deviceTs: T0.AddMinutes(1)), T0.AddMinutes(1));

        Assert.Equal(SampleOutcome.NewBoot, result.Outcome);
        Assert.Equal(0, result.SeqGap);
        Assert.Equal(9, state.Seq);
    }

    [Fact]
    public void NewBoot_WithTheSameDeviceTime_IsAccepted()
    {
        var state = Started(Sample(2, deviceTs: T0));

        var result = state.ApplySample(Sample(0, boot: Boot2, deviceTs: T0), T0.AddSeconds(1));

        Assert.Equal(SampleOutcome.NewBoot, result.Outcome);
    }

    [Fact]
    public void LateMessageOfTheOldBoot_AfterANewBoot_IsIgnored()
    {
        var state = Started(Sample(40));
        state.ApplySample(Sample(0, boot: Boot2, deviceTs: T0.AddMinutes(5)), T0.AddMinutes(5));

        var result = state.ApplySample(Sample(41, boot: Boot1, deviceTs: T0.AddSeconds(41)), T0.AddMinutes(6));

        Assert.Equal(SampleOutcome.OutOfOrder, result.Outcome);
        Assert.Equal(Boot2, state.BootId);
        Assert.Equal(0, state.Seq);
        Assert.Equal(T0.AddMinutes(5), state.LastSeenAt);
    }

    [Fact]
    public void DifferentBoot_WithAnOlderDeviceTime_IsOutOfOrder()
    {
        var state = Started(Sample(3, deviceTs: T0.AddMinutes(10)));

        var result = state.ApplySample(Sample(0, boot: Boot2, deviceTs: T0), T0.AddMinutes(11));

        Assert.Equal(new SampleResult(SampleOutcome.OutOfOrder, 0), result);
        Assert.Equal(Boot1, state.BootId);
        Assert.Equal(3, state.Seq);
    }

    // ---- offline

    [Fact]
    public void OfflineByLastWill_IsUnknown_ButReadingsStayReadable()
    {
        var state = Started(Sample(0, MachinePhase.Running, step: MachineStep.Spin, programId: "eco", remainingSec: 120));

        var outcome = state.ApplyOfflineStatus(T0.AddSeconds(5), retained: false);

        Assert.Equal(StatusOutcome.MarkedOffline, outcome);
        var effective = state.Evaluate(T0.AddSeconds(5));
        Assert.False(effective.IsOnline);
        Assert.Equal(CycleState.Unknown, effective.CycleState);
        Assert.Equal(T0, effective.LastSeenAt);
        Assert.Equal(MachinePhase.Running, effective.Phase);
        Assert.Equal(MachineStep.Spin, effective.Step);
        Assert.Equal("eco", effective.ProgramId);
        Assert.Equal(120, effective.RemainingSec);
        Assert.Equal(0, effective.Seq);
    }

    [Fact]
    public void OfflineByCleanStop_IsTheSameAsTheLastWill()
    {
        var state = Started();

        // A clean stop is also a live, not retained, offline message.
        Assert.Equal(StatusOutcome.MarkedOffline, state.ApplyOfflineStatus(T0.AddSeconds(1), retained: false));
        Assert.False(state.Evaluate(T0.AddSeconds(1)).IsOnline);
    }

    [Fact]
    public void NextAppliedSample_MakesTheMachineOnlineAgain()
    {
        var state = Started();
        state.ApplyOfflineStatus(T0.AddSeconds(1), retained: false);

        state.ApplySample(Sample(1), T0.AddSeconds(2));

        var effective = state.Evaluate(T0.AddSeconds(2));
        Assert.True(effective.IsOnline);
        Assert.Equal(CycleState.Idle, effective.CycleState);
    }

    [Fact]
    public void DuplicateSample_DoesNotMakeAnOfflineMachineOnline()
    {
        var state = Started();
        state.ApplyOfflineStatus(T0.AddSeconds(1), retained: false);

        state.ApplySample(Sample(0), T0.AddSeconds(2));

        Assert.False(state.Evaluate(T0.AddSeconds(2)).IsOnline);
    }

    [Fact]
    public void OfflineTwice_IsAlreadyOffline()
    {
        var state = Started();

        Assert.Equal(StatusOutcome.MarkedOffline, state.ApplyOfflineStatus(T0.AddSeconds(1), retained: false));
        Assert.Equal(StatusOutcome.AlreadyOffline, state.ApplyOfflineStatus(T0.AddSeconds(2), retained: false));
        Assert.Equal(StatusOutcome.AlreadyOffline, state.ApplyOfflineStatus(T0.AddSeconds(3), retained: true));
    }

    [Fact]
    public void RetainedOffline_WithAFreshReading_IsIgnored()
    {
        var state = Started(Sample(0, MachinePhase.Running, step: MachineStep.Wash));

        var outcome = state.ApplyOfflineStatus(T0.AddSeconds(10), retained: true);

        Assert.Equal(StatusOutcome.IgnoredRetained, outcome);
        Assert.True(state.Evaluate(T0.AddSeconds(10)).IsOnline);
        Assert.True(state.ReportedOnline);
    }

    [Fact]
    public void RetainedOffline_WithAStaleReading_MarksOffline()
    {
        var state = Started(Sample(0, MachinePhase.Running, step: MachineStep.Wash));

        var outcome = state.ApplyOfflineStatus(T0.AddSeconds(31), retained: true);

        Assert.Equal(StatusOutcome.MarkedOffline, outcome);
        Assert.False(state.ReportedOnline);
        Assert.Equal(CycleState.Unknown, state.Evaluate(T0.AddSeconds(31)).CycleState);
    }

    [Fact]
    public void RetainedOffline_AtTheThreshold_IsStillIgnored()
    {
        var state = Started(Sample(0, MachinePhase.Idle));

        Assert.Equal(StatusOutcome.IgnoredRetained, state.ApplyOfflineStatus(T0.AddSeconds(180), retained: true));
    }

    [Fact]
    public void RetainedOffline_NeverMakesAMachineAlive()
    {
        var state = Started();
        state.ApplyOfflineStatus(T0.AddSeconds(1), retained: false);

        state.ApplyOfflineStatus(T0.AddSeconds(2), retained: true);

        Assert.False(state.Evaluate(T0.AddSeconds(2)).IsOnline);
    }

    [Fact]
    public void ReloadedState_StoredOnlineButOldReading_EvaluatesOffline()
    {
        // The restart case: the stored flag says online, the last reading is ten minutes old.
        var state = Started(Sample(0, MachinePhase.Idle));
        Assert.True(state.ReportedOnline);

        var effective = state.Evaluate(T0.AddMinutes(10));

        Assert.False(effective.IsOnline);
        Assert.Equal(CycleState.Unknown, effective.CycleState);
        Assert.Equal(T0, effective.LastSeenAt);
    }

    // ---- silence

    [Theory]
    [InlineData(MachinePhase.Running, 30)]
    [InlineData(MachinePhase.Idle, 180)]
    [InlineData(MachinePhase.Finished, 180)]
    [InlineData(MachinePhase.Fault, 180)]
    public void Silence_ExactlyAtTheThreshold_IsOnline_OneMillisecondMore_IsOffline(MachinePhase phase, int seconds)
    {
        var state = Started(Sample(0, phase, faultCode: phase == MachinePhase.Fault ? "E_X" : null));
        var threshold = TimeSpan.FromSeconds(seconds);

        Assert.Equal(threshold, SilenceRules.ThresholdFor(phase));
        Assert.True(state.Evaluate(T0 + threshold).IsOnline);
        Assert.False(state.Evaluate(T0 + threshold + TimeSpan.FromMilliseconds(1)).IsOnline);
    }

    [Fact]
    public void Threshold_FollowsTheLastAppliedPhase()
    {
        var state = Started(Sample(0, MachinePhase.Idle));
        Assert.True(state.Evaluate(T0.AddSeconds(100)).IsOnline);

        state.ApplySample(Sample(1, MachinePhase.Running, step: MachineStep.Fill), T0.AddSeconds(100));

        Assert.True(state.Evaluate(T0.AddSeconds(130)).IsOnline);
        Assert.False(state.Evaluate(T0.AddSeconds(131)).IsOnline);

        state.ApplySample(Sample(2, MachinePhase.Idle), T0.AddSeconds(131));
        Assert.True(state.Evaluate(T0.AddSeconds(131 + 180)).IsOnline);
    }

    [Fact]
    public void LastSeenAtInTheFuture_CountsAsAgeZero()
    {
        var state = Started(Sample(0, MachinePhase.Running, step: MachineStep.Fill), T0.AddMinutes(5));

        var effective = state.Evaluate(T0);

        Assert.True(effective.IsOnline);
        Assert.Equal(CycleState.Running, effective.CycleState);
    }

    // ---- guards

    [Fact]
    public void Guard_NegativeSeq_Throws() =>
        Assert.ThrowsAny<ArgumentException>(() => Sample(-1));

    [Fact]
    public void Guard_NegativeRemainingSec_Throws() =>
        Assert.ThrowsAny<ArgumentException>(() => Sample(0, MachinePhase.Running, remainingSec: -1));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Guard_FaultWithoutCode_Throws(string? code) =>
        Assert.ThrowsAny<ArgumentException>(() => Sample(0, MachinePhase.Fault, faultCode: code));

    [Fact]
    public void Guard_UnknownPhase_Throws() =>
        Assert.ThrowsAny<ArgumentException>(() => Sample(0, (MachinePhase)99));

    [Fact]
    public void SampleWithOffset_IsStoredInUtc()
    {
        var sample = Sample(0, deviceTs: new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.FromHours(1)));

        Assert.Equal(T0, sample.DeviceTs);
        Assert.Equal(TimeSpan.Zero, sample.DeviceTs.Offset);
    }
}
