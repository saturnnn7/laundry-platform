using Laundry.Resources.Contracts;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Microsoft.Extensions.Logging;
using ContractsKind = Laundry.Resources.Contracts.MachineKind;

namespace Laundry.Telemetry.Application.Ingestion;

// One message is one transaction. The checks run in a fixed order: parse, machine, location, kind.
// Logs never hold a payload, and a topic is logged only after it is made safe.
public sealed class TelemetryMessageHandler(
    IMessageParser parser,
    IMachineLookup machines,
    IMachineStateRepository states,
    IReadingStore readings,
    IDeviceEventStore events,
    ITelemetryUnitOfWork unitOfWork,
    ILogger<TelemetryMessageHandler> logger) : ITelemetryMessageHandler
{
    private const int MaxLoggedTopic = 100;

    public async Task<HandleResult> HandleAsync(IncomingMessage message, CancellationToken ct)
    {
        var parsed = parser.Parse(message);
        if (parsed is ParseResult.Dropped dropped)
        {
            LogParserDrop(message, dropped);
            return HandleResult.Dropped(ToDropReason(dropped.Reason));
        }

        var (topic, content) = (ParseResult.Parsed)parsed;
        var machine = await machines.FindByDeviceIdAsync(topic.DeviceId, ct);
        if (machine is null)
        {
            logger.LogWarning("Dropped a message of an unknown device on {Topic}.", SafeTopic(message.Topic));
            return HandleResult.Dropped(HandleDropReason.UnknownDevice);
        }

        if (machine.LocationId != topic.LocationId)
        {
            logger.LogWarning("Dropped a message with the wrong location on {Topic}.", SafeTopic(message.Topic));
            return HandleResult.Dropped(HandleDropReason.LocationMismatch);
        }

        switch (content)
        {
            case TelemetryReading reading:
                if (ToDeviceKind(machine.Kind) != reading.Kind)
                {
                    logger.LogWarning("Dropped a reading whose kind differs from the machine on {Topic}.", SafeTopic(message.Topic));
                    return HandleResult.Dropped(HandleDropReason.KindMismatch);
                }

                return await HandleReadingAsync(message, machine, reading, ct);

            case DeviceStatus status:
                return await HandleStatusAsync(message, machine, status, ct);

            case DeviceEvent deviceEvent:
                return await HandleEventAsync(message, machine, deviceEvent, ct);

            default:
                return HandleResult.Dropped(HandleDropReason.SchemaViolation);
        }
    }

    private async Task<HandleResult> HandleReadingAsync(IncomingMessage message, MachineRef machine, TelemetryReading reading, CancellationToken ct)
    {
        DeviceSample sample;
        try
        {
            sample = new DeviceSample(
                reading.BootId, reading.Seq, reading.Ts, reading.Phase, reading.Step, reading.ProgramId, reading.RemainingSec,
                reading.DoorClosed, reading.Locked, reading.Vibration, reading.CurrentA, reading.TemperatureC, reading.FaultCode);
        }
        catch (ArgumentException)
        {
            // The parser rejects these values, so this is a bug in the parser. Do not lose the pipeline over it.
            logger.LogWarning("Dropped a reading with impossible values on {Topic}.", SafeTopic(message.Topic));
            return HandleResult.Dropped(HandleDropReason.SchemaViolation);
        }

        var state = await states.FindAsync(machine.MachineId, ct);
        SampleResult result;
        if (state is null)
        {
            states.Add(MachineState.Start(machine.MachineId, sample, message.ReceivedAt));
            result = new SampleResult(SampleOutcome.Applied, 0);
        }
        else
        {
            result = state.ApplySample(sample, message.ReceivedAt);
        }

        // An out-of-order reading is valid history. A duplicate stores nothing.
        if (result.Outcome != SampleOutcome.Duplicate)
        {
            await readings.AddIfNewAsync(ToStoredReading(reading, machine, message.ReceivedAt), ct);
        }

        await unitOfWork.SaveChangesAsync(ct);
        LogSample(message, result);
        return new HandleResult(ToOutcome(result.Outcome), SeqGap: result.SeqGap);
    }

    private async Task<HandleResult> HandleStatusAsync(IncomingMessage message, MachineRef machine, DeviceStatus status, CancellationToken ct)
    {
        if (status.State == DeviceState.Online)
        {
            // Only telemetry makes a machine alive.
            logger.LogDebug("Online status ignored on {Topic}.", SafeTopic(message.Topic));
            return new HandleResult(HandleOutcome.StatusIgnored);
        }

        var state = await states.FindAsync(machine.MachineId, ct);
        if (state is null)
        {
            logger.LogDebug("Offline status for a machine without state ignored on {Topic}.", SafeTopic(message.Topic));
            return new HandleResult(HandleOutcome.StatusIgnored);
        }

        var outcome = state.ApplyOfflineStatus(message.ReceivedAt, message.Retained);
        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation("Offline status on {Topic}: {Outcome}.", SafeTopic(message.Topic), outcome);
        return new HandleResult(outcome switch
        {
            StatusOutcome.MarkedOffline => HandleOutcome.MarkedOffline,
            StatusOutcome.AlreadyOffline => HandleOutcome.AlreadyOffline,
            _ => HandleOutcome.StatusIgnored,
        });
    }

    private async Task<HandleResult> HandleEventAsync(IncomingMessage message, MachineRef machine, DeviceEvent deviceEvent, CancellationToken ct)
    {
        var stored = new StoredDeviceEvent(
            deviceEvent.EventId, deviceEvent.DeviceId, machine.MachineId, deviceEvent.BootId, deviceEvent.Type, deviceEvent.Ts, message.ReceivedAt);
        if (!await events.AddIfNewAsync(stored, ct))
        {
            logger.LogDebug("Duplicate event on {Topic}.", SafeTopic(message.Topic));
            return new HandleResult(HandleOutcome.EventDuplicate);
        }

        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation("Stored a {Type} event on {Topic}.", deviceEvent.Type, SafeTopic(message.Topic));
        return new HandleResult(HandleOutcome.EventStored);
    }

    private void LogSample(IncomingMessage message, SampleResult result)
    {
        if (result.Outcome == SampleOutcome.NewBoot)
        {
            logger.LogInformation("Device restart (new boot) on {Topic}.", SafeTopic(message.Topic));
        }
        else if (result.SeqGap > 0)
        {
            logger.LogInformation("Gap of {Gap} readings on {Topic}.", result.SeqGap, SafeTopic(message.Topic));
        }
        else
        {
            logger.LogDebug("Reading {Outcome} on {Topic}.", result.Outcome, SafeTopic(message.Topic));
        }
    }

    private void LogParserDrop(IncomingMessage message, ParseResult.Dropped dropped)
    {
        if (dropped.Reason == DropReason.ChannelNotHandled)
        {
            logger.LogDebug("Channel not handled on {Topic}.", SafeTopic(message.Topic));
            return;
        }

        logger.LogWarning("Dropped a message on {Topic}: {Reason}. {Detail}", SafeTopic(message.Topic), dropped.Reason, dropped.Detail);
    }

    private static StoredReading ToStoredReading(TelemetryReading r, MachineRef machine, DateTimeOffset receivedAt) => new(
        r.DeviceId, machine.MachineId, receivedAt.ToUniversalTime(), r.BootId, r.Seq, r.Ts, r.Phase, r.Step, r.ProgramId,
        r.RemainingSec, r.DoorClosed, r.Locked, r.Vibration, r.CurrentA, r.TemperatureC, r.FaultCode);

    private static DeviceKind ToDeviceKind(ContractsKind kind) => kind switch
    {
        ContractsKind.Washer => DeviceKind.Washer,
        ContractsKind.Dryer => DeviceKind.Dryer,
        _ => throw new InvalidOperationException($"Unknown machine kind {kind}."),
    };

    private static HandleOutcome ToOutcome(SampleOutcome outcome) => outcome switch
    {
        SampleOutcome.Applied => HandleOutcome.Applied,
        SampleOutcome.NewBoot => HandleOutcome.NewBoot,
        SampleOutcome.Duplicate => HandleOutcome.Duplicate,
        _ => HandleOutcome.OutOfOrder,
    };

    private static HandleDropReason ToDropReason(DropReason reason) => reason switch
    {
        DropReason.PayloadTooLarge => HandleDropReason.PayloadTooLarge,
        DropReason.TopicInvalid => HandleDropReason.TopicInvalid,
        DropReason.ChannelNotHandled => HandleDropReason.ChannelNotHandled,
        DropReason.InvalidJson => HandleDropReason.InvalidJson,
        DropReason.DeviceIdMismatch => HandleDropReason.DeviceIdMismatch,
        _ => HandleDropReason.SchemaViolation,
    };

    // Printable ASCII only, at most 100 characters.
    internal static string SafeTopic(string? topic)
    {
        if (string.IsNullOrEmpty(topic))
        {
            return string.Empty;
        }

        var length = Math.Min(topic.Length, MaxLoggedTopic);
        return string.Create(length, topic, static (span, source) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var c = source[i];
                span[i] = c is >= ' ' and <= '~' ? c : '?';
            }
        });
    }
}
