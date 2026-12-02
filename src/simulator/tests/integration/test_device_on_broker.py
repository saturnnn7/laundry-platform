"""A simulated device against the real broker: connect, will, reconnect, commands."""

import uuid
from datetime import UTC, datetime, timedelta

from laundry_sim.contracts import Channel, Contracts, format_ts
from laundry_sim.mqtt.settings import BrokerSettings

from .support import LOCATION, DeviceRun, Probe, Seen, validate_seen

DEVICE = "sim-0001"


def is_status(item: Seen, state: str, boot_id: str | None = None) -> bool:
    payload = item.payload
    return (
        item.device_id == DEVICE
        and item.channel == "status"
        and isinstance(payload, dict)
        and payload.get("state") == state
        and (boot_id is None or payload.get("bootId") == boot_id)
    )


def is_telemetry(item: Seen, boot_id: str) -> bool:
    return (
        item.device_id == DEVICE
        and item.channel == "telemetry"
        and isinstance(item.payload, dict)
        and item.payload.get("bootId") == boot_id
    )


def test_online_telemetry_and_clean_offline(
    broker: BrokerSettings, contracts: Contracts, probe: Probe, device_run: DeviceRun
):
    device_run.start()
    boot = device_run.boot_id
    online = probe.wait_for(lambda s: is_status(s, "online", boot), "status online")
    assert online.payload["firmware"].startswith("laundry-sim")
    first = probe.wait_for(lambda s: is_telemetry(s, boot), "first telemetry")
    assert first.payload["seq"] == 0

    # A probe that connects later gets the retained online status.
    late = Probe(broker).start()
    try:
        late.wait_for(lambda s: is_status(s, "online", boot), "retained online status")
    finally:
        late.close()

    since = len(probe.seen)
    result = device_run.stop()
    assert result.ended_by == "stopped"
    # The device's own offline status carries deviceId; the last will does not.
    offline = probe.wait_for(
        lambda s: is_status(s, "offline") and "deviceId" in s.payload,
        "the offline status from the device",
        since=since,
    )
    assert offline.payload["deviceId"] == DEVICE
    validate_seen(
        contracts, [s for s in probe.seen if is_telemetry(s, boot) or s is online or s is offline]
    )


def test_last_will_and_reconnect_without_a_seq_gap(
    contracts: Contracts, probe: Probe, device_run: DeviceRun
):
    device_run.start()
    boot = device_run.boot_id
    probe.wait_for(lambda s: is_status(s, "online", boot), "status online")
    probe.wait_for(lambda s: is_telemetry(s, boot), "first telemetry")

    since = len(probe.seen)
    device_run.clients[DEVICE].drop()
    will = probe.wait_for(lambda s: is_status(s, "offline"), "the last will", since=since)
    assert will.payload == {"state": "offline"}
    again = len(probe.seen)
    probe.wait_for(
        lambda s: is_status(s, "online", boot),
        "online after reconnect",
        since=again - 1 if again else 0,
    )
    probe.wait_for(
        lambda s: is_telemetry(s, boot) and s.payload["seq"] >= 1,
        "telemetry after reconnect",
        since=since,
    )

    seqs = [s.payload["seq"] for s in probe.seen if is_telemetry(s, boot)]
    seqs = list(dict.fromkeys(seqs))  # QoS 1 may repeat a message
    assert seqs == list(range(len(seqs))), f"gap in seq: {seqs}"
    result = device_run.stop()
    assert result.ended_by == "stopped"
    assert result.reconnects == 1
    validate_seen(contracts, [s for s in probe.seen if is_telemetry(s, boot)])


def test_command_round_trip(contracts: Contracts, probe: Probe, device_run: DeviceRun):
    device_run.start()
    boot = device_run.boot_id
    probe.wait_for(lambda s: is_status(s, "online", boot), "status online")
    probe.wait_for(lambda s: is_telemetry(s, boot), "first telemetry")

    now = datetime.now(UTC)
    command = {
        "schemaVersion": 1,
        "commandId": str(uuid.uuid4()),
        "command": "unlock",
        "issuedAt": format_ts(now),
        "expiresAt": format_ts(now + timedelta(seconds=60)),
        "params": {"displayName": "Integration"},
    }
    contracts.validate(Channel.CMD, command)
    since = len(probe.seen)
    probe.publish(f"v1/{LOCATION}/{DEVICE}/cmd", command)

    ack = probe.wait_for(
        lambda s: (
            s.device_id == DEVICE
            and s.channel == "cmd/ack"
            and s.payload.get("commandId") == command["commandId"]
        ),
        "the command ack",
        since=since,
    )
    assert ack.payload["status"] == "ok"
    ack_index = probe.seen.index(ack, since)
    probe.wait_for(lambda s: is_telemetry(s, boot), "telemetry after the ack", since=ack_index + 1)
    device_run.stop()
