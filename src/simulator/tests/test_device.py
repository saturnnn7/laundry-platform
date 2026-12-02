import itertools
import random
import uuid
from datetime import UTC, datetime, timedelta

import pytest

from laundry_sim.clock import FakeClock
from laundry_sim.contracts import Channel, ContractError, Contracts, format_ts
from laundry_sim.device import Device
from laundry_sim.machine import Kind, Machine
from laundry_sim.messages import Message

LOCATION = "5d1c1c3e-3f43-4a54-9a0e-2f1d8c0b7a11"
START = datetime(2026, 12, 2, 12, 0, 0, tzinfo=UTC)


@pytest.fixture(scope="module")
def contracts() -> Contracts:
    return Contracts.load()


class Rig:
    """A device with its clock, and helpers that check every message."""

    def __init__(self, contracts: Contracts, seed: int = 1, **kwargs) -> None:
        self.contracts = contracts
        self._ids = itertools.count(1)
        self.clock = FakeClock(START)
        self.device = Device(
            "sim-0001",
            LOCATION,
            kwargs.pop("kind", Kind.WASHER),
            self.clock,
            random.Random(seed),
            contracts,
            **kwargs,
        )

    def check(self, messages: list[Message]) -> list[Message]:
        for m in messages:
            self.contracts.validate(m.channel, m.payload)
        return messages

    def connect(self) -> list[Message]:
        return self.check(self.device.connect())

    def wait(self, seconds: float) -> list[Message]:
        self.clock.advance(seconds)
        return self.check(self.device.poll())

    def command(self, name: str, params: dict | None = None, ttl: float = 30, cid=None):
        payload = {
            "schemaVersion": 1,
            "commandId": cid or str(uuid.UUID(int=next(self._ids))),
            "command": name,
            "issuedAt": format_ts(self.clock.now()),
            "expiresAt": format_ts(self.clock.now() + timedelta(seconds=ttl)),
        }
        if params is not None:
            payload["params"] = params
        return payload

    def send(self, payload: object) -> list[Message]:
        return self.check(self.device.handle_command(payload))

    def run(self, name: str, params: dict | None = None, **kw) -> list[Message]:
        return self.send(self.command(name, params, **kw))


START_PARAMS = {"programId": "p1", "minutes": 5}


@pytest.fixture
def rig(contracts: Contracts) -> Rig:
    r = Rig(contracts)
    r.connect()
    return r


def telemetry(messages: list[Message]) -> list[Message]:
    return [m for m in messages if m.channel is Channel.TELEMETRY]


def acks(messages: list[Message]) -> list[Message]:
    return [m for m in messages if m.channel is Channel.CMD_ACK]


def phases(messages: list[Message]) -> list[str]:
    return [m.payload["metrics"]["phase"] for m in telemetry(messages)]


# Identity and connection


def test_constructor_rules(contracts: Contracts):
    clock, rng = FakeClock(), random.Random(1)
    with pytest.raises(ValueError):
        Device("sim-0001", LOCATION, Kind.WASHER, clock, rng, contracts, speed=0)
    with pytest.raises(ValueError):
        Device("sim-0001", LOCATION, Kind.WASHER, clock, rng, contracts, firmware="x" * 33)
    with pytest.raises(ContractError):
        Device("a", LOCATION, Kind.WASHER, clock, rng, contracts)
    with pytest.raises(ContractError):
        Device("sim-0001", "nope", Kind.WASHER, clock, rng, contracts)


def test_default_firmware(rig: Rig):
    assert rig.device.firmware.startswith("laundry-sim ")
    assert len(rig.device.firmware) <= 32


def test_connect_sequence(contracts: Contracts):
    rig = Rig(contracts)
    assert not rig.device.connected
    status, tele = rig.connect()
    assert rig.device.connected
    assert status.channel is Channel.STATUS
    assert status.topic == f"v1/{LOCATION}/sim-0001/status"
    assert (status.qos, status.retain) == (1, True)
    assert status.payload == {
        "state": "online",
        "deviceId": "sim-0001",
        "bootId": rig.device.boot_id,
        "firmware": rig.device.firmware,
        "ts": "2026-12-02T12:00:00.000Z",
    }
    assert tele.topic == f"v1/{LOCATION}/sim-0001/telemetry"
    assert (tele.qos, tele.retain) == (1, False)
    p = tele.payload
    assert (p["schemaVersion"], p["seq"], p["kind"], p["deviceId"]) == (1, 0, "washer", "sim-0001")
    assert p["bootId"] == rig.device.boot_id
    assert p["metrics"]["phase"] == "idle"
    assert uuid.UUID(rig.device.boot_id).version == 4


def test_last_will_and_shutdown(rig: Rig):
    will = rig.device.last_will()
    rig.check([will])
    assert will.payload == {"state": "offline"}
    assert will.topic == f"v1/{LOCATION}/sim-0001/status"
    assert (will.qos, will.retain) == (1, True)
    (off,) = rig.check(rig.device.shutdown())
    assert off.payload["state"] == "offline"
    assert off.payload["deviceId"] == "sim-0001"
    assert (off.qos, off.retain) == (1, True)
    assert not rig.device.connected
    assert rig.device.shutdown() == []


def test_seq_has_no_gaps(rig: Rig):
    out = []
    out += rig.run("start", START_PARAMS)
    out += rig.wait(10)
    out += rig.wait(10)
    out += rig.run("stop")
    out += rig.wait(60)
    seqs = [m.payload["seq"] for m in telemetry(out)]
    assert seqs == list(range(1, 1 + len(seqs)))
    assert len(seqs) >= 5


def test_boot_id_and_seq_survive_reconnect(rig: Rig):
    boot = rig.device.boot_id
    rig.device.disconnect()
    assert not rig.device.connected
    status, tele = rig.connect()
    assert status.payload["bootId"] == boot
    assert tele.payload["bootId"] == boot
    assert tele.payload["seq"] == 1


def test_offline_emits_nothing_and_reconnect_shows_real_state(rig: Rig):
    rig.run("start", START_PARAMS)
    rig.device.disconnect()
    assert rig.wait(700) == []  # the cycle ends and the door opens meanwhile
    assert rig.device.handle_command(rig.command("stop")) == []
    assert rig.device.press_button() == []
    assert rig.device.open_door() == []
    status, tele = rig.connect()
    assert status.payload["state"] == "online"
    assert tele.payload["seq"] == 2  # connect 0, start 1
    assert tele.payload["metrics"]["phase"] == "idle"
    assert not tele.payload["metrics"]["doorClosed"]


# Intervals


def test_idle_interval_is_60_seconds(rig: Rig):
    assert rig.wait(59.9) == []
    assert phases(rig.wait(0.1)) == ["idle"]
    assert rig.wait(59) == []
    assert phases(rig.wait(1)) == ["idle"]
    assert rig.device.next_report_at == rig.clock.now() + timedelta(seconds=60)


def test_running_interval_is_10_seconds(rig: Rig):
    rig.run("start", START_PARAMS)
    assert rig.wait(9.9) == []
    assert phases(rig.wait(0.1)) == ["running"]


def test_set_report_interval(rig: Rig):
    out = rig.run("setReportInterval", {"idleSec": 5, "runningSec": 6})
    assert [m.channel for m in out] == [Channel.CMD_ACK, Channel.TELEMETRY]
    assert rig.device.next_report_at == rig.clock.now() + timedelta(seconds=5)
    assert rig.wait(4.9) == []
    assert len(telemetry(rig.wait(0.1))) == 1
    rig.run("start", START_PARAMS)
    assert len(telemetry(rig.wait(6))) == 1


def test_interval_telemetry_not_duplicated_after_immediate_one(rig: Rig):
    rig.wait(30)
    rig.run("stop")  # immediate telemetry at t=30
    assert rig.wait(40) == []  # the old tick at t=60 is gone
    assert len(telemetry(rig.wait(20))) == 1  # new tick at t=90


# Speed


def test_speed_covers_a_cycle_in_one_poll(contracts: Contracts):
    rig = Rig(contracts, speed=1000)
    rig.connect()
    out = rig.run("start", START_PARAMS)  # 300 device s = 0.3 s wall
    assert phases(out) == ["running"]
    out = rig.wait(0.5)
    assert phases(out) == ["finished", "idle"]
    assert [m.payload["seq"] for m in telemetry(out)] == [2, 3]


def test_speed_keeps_report_intervals_in_wall_time(contracts: Contracts):
    rig = Rig(contracts, speed=1000)
    rig.connect()
    rig.run("start", {"programId": "p1", "minutes": 240})  # 14.4 s wall
    assert rig.wait(9.9) == []
    out = rig.wait(0.1)
    assert phases(out) == ["running"]
    remaining = out[0].payload["metrics"]["remainingSec"]
    assert remaining < 240 * 60 - 9000


def test_phase_change_sends_its_own_telemetry(rig: Rig):
    rig.run("start", START_PARAMS)
    out = rig.wait(331)  # finished at 300, door opens at 330
    assert phases(out) == ["finished", "idle"]


# Commands


@pytest.mark.parametrize(
    ("name", "params"),
    [
        ("unlock", {"displayName": "Anna"}),
        ("lock", None),
        ("start", START_PARAMS),
        ("stop", None),
        ("setReportInterval", {"idleSec": 30, "runningSec": 5}),
        ("showCode", None),
        ("showMessage", {"text": "Hello", "seconds": 5}),
    ],
)
def test_every_command_is_acked_ok_with_telemetry(rig: Rig, name: str, params):
    if name == "showCode":
        params = {
            "code": "AB23CD",
            "validUntil": format_ts(rig.clock.now() + timedelta(seconds=60)),
        }
    cmd = rig.command(name, params)
    out = rig.send(cmd)
    assert [m.channel for m in out] == [Channel.CMD_ACK, Channel.TELEMETRY]
    ack = out[0]
    assert ack.topic == f"v1/{LOCATION}/sim-0001/cmd/ack"
    assert (ack.qos, ack.retain) == (1, False)
    assert ack.payload["status"] == "ok"
    assert "reason" not in ack.payload
    assert ack.payload["commandId"] == cmd["commandId"]
    assert ack.payload["deviceId"] == "sim-0001"


def test_start_runs_the_machine(rig: Rig):
    out = rig.run("start", START_PARAMS)
    m = telemetry(out)[0].payload["metrics"]
    assert (m["phase"], m["programId"], m["locked"], m["step"]) == ("running", "p1", True, "fill")


def reason(out: list[Message]) -> tuple[str, str | None]:
    (ack,) = acks(out)
    return ack.payload["status"], ack.payload.get("reason")


def test_rejected_busy(rig: Rig):
    rig.run("start", START_PARAMS)
    out = rig.run("start", START_PARAMS)
    assert reason(out) == ("rejected", "busy")
    assert telemetry(out) == []
    assert reason(rig.run("unlock", {"displayName": "x"})) == ("rejected", "busy")


def test_rejected_door_open(rig: Rig):
    rig.device.open_door()
    assert reason(rig.run("start", START_PARAMS)) == ("rejected", "door_open")
    assert reason(rig.run("lock")) == ("rejected", "door_open")


def test_rejected_fault(rig: Rig):
    rig.device.inject_fault("E_TEST")
    assert reason(rig.run("start", START_PARAMS)) == ("rejected", "fault")
    assert reason(rig.run("stop")) == ("rejected", "fault")


def test_expired_command(rig: Rig):
    out = rig.run("start", START_PARAMS, ttl=0)
    assert reason(out) == ("rejected", "expired")
    assert telemetry(out) == []
    assert reason(rig.run("start", START_PARAMS, ttl=-5)) == ("rejected", "expired")
    assert rig.device._machine.phase.value == "idle"


def test_expiry_is_checked_against_the_clock(rig: Rig):
    cmd = rig.command("stop", ttl=10)
    rig.clock.advance(10)
    assert reason(rig.send(cmd)) == ("rejected", "expired")


def test_invalid_command_with_readable_id(rig: Rig):
    cmd = rig.command("start")  # no params
    out = rig.send(cmd)
    assert reason(out) == ("rejected", "invalid")
    assert acks(out)[0].payload["commandId"] == cmd["commandId"]
    assert telemetry(out) == []
    bad = rig.command("start", {"programId": "p", "minutes": 1})
    assert reason(rig.send(bad)) == ("rejected", "invalid")
    bad = rig.command("stop")
    bad["schemaVersion"] = 2
    assert reason(rig.send(bad)) == ("rejected", "invalid")


@pytest.mark.parametrize(
    "payload",
    [
        {},
        {"command": "stop"},
        {"commandId": "not-a-uuid", "command": "stop"},
        {"commandId": 5},
        {"commandId": None},
        "stop",
        ["stop"],
        None,
        42,
    ],
)
def test_unreadable_commands_are_dropped(rig: Rig, payload: object):
    assert rig.send(payload) == []
    assert rig.device.dropped_commands == 1


def test_repeated_ok_command_is_acked_again_not_run_again(rig: Rig):
    cmd = rig.command("start", START_PARAMS)
    rig.send(cmd)
    rig.wait(100)
    before = rig.device._machine.metrics()
    out = rig.send(cmd)
    assert reason(out) == ("ok", None)
    assert telemetry(out) == []
    assert acks(out)[0].payload["ts"] == format_ts(rig.clock.now())
    assert rig.device._machine.metrics()["remainingSec"] == before["remainingSec"]


def test_repeated_rejected_command_stays_rejected(rig: Rig):
    rig.run("start", START_PARAMS)
    cmd = rig.command("start", START_PARAMS)
    assert reason(rig.send(cmd)) == ("rejected", "busy")
    rig.run("stop")
    assert reason(rig.send(cmd)) == ("rejected", "busy")  # not run again


def test_repeated_expired_and_invalid_stay_so(rig: Rig):
    expired = rig.command("stop", ttl=0)
    invalid = rig.command("start")
    assert reason(rig.send(expired)) == ("rejected", "expired")
    assert reason(rig.send(invalid)) == ("rejected", "invalid")
    assert reason(rig.send(expired)) == ("rejected", "expired")
    assert reason(rig.send(invalid)) == ("rejected", "invalid")


def test_dedupe_cache_keeps_the_last_50(rig: Rig):
    first = rig.command("start", START_PARAMS)
    rig.send(first)
    for _ in range(49):
        rig.run("setReportInterval", {"idleSec": 60, "runningSec": 10})
    assert reason(rig.send(first)) == ("ok", None)  # still cached (50 ids)
    rig.run("setReportInterval", {"idleSec": 60, "runningSec": 10})  # 51st
    assert reason(rig.send(first)) == ("rejected", "busy")  # evicted, run again


def test_no_telemetry_after_dropped_command(rig: Rig):
    assert rig.send({"command": "stop"}) == []


# Display


def test_show_code_until_valid_until(rig: Rig):
    until = format_ts(rig.clock.now() + timedelta(seconds=60))
    rig.run("showCode", {"code": "AB23CD", "validUntil": until})
    assert rig.device.display == "AB23CD"
    rig.clock.advance(59.9)
    assert rig.device.display == "AB23CD"
    rig.clock.advance(0.1)
    assert rig.device.display is None


def test_show_code_in_the_past_is_ok_and_shows_nothing(rig: Rig):
    past = format_ts(rig.clock.now() - timedelta(seconds=1))
    out = rig.run("showCode", {"code": "AB23CD", "validUntil": past})
    assert reason(out) == ("ok", None)
    assert rig.device.display is None


def test_show_message_for_seconds(rig: Rig):
    rig.run("showMessage", {"text": "Door open", "seconds": 5})
    assert rig.device.display == "Door open"
    rig.clock.advance(4.9)
    assert rig.device.display == "Door open"
    rig.clock.advance(0.1)
    assert rig.device.display is None


@pytest.mark.parametrize(
    ("name", "params"), [("start", START_PARAMS), ("stop", None), ("lock", None)]
)
def test_unlock_name_stays_until_start_stop_or_lock(rig: Rig, name: str, params):
    rig.run("unlock", {"displayName": "Anna"})
    rig.wait(500)
    assert rig.device.display == "Anna"
    rig.run(name, params)
    assert rig.device.display is None


def test_rejected_command_does_not_change_display(rig: Rig):
    rig.run("unlock", {"displayName": "Anna"})
    rig.device.open_door()
    assert reason(rig.run("start", START_PARAMS)) == ("rejected", "door_open")
    assert rig.device.display == "Anna"
    rig.device.close_door()
    rig.run("start", START_PARAMS)
    assert reason(rig.run("unlock", {"displayName": "Bob"})) == ("rejected", "busy")
    assert rig.device.display is None


# Events and physical inputs


def test_button_press_event(rig: Rig):
    (a,) = rig.check(rig.device.press_button())
    (b,) = rig.check(rig.device.press_button())
    assert a.channel is Channel.EVENT
    assert a.topic == f"v1/{LOCATION}/sim-0001/event"
    assert (a.qos, a.retain) == (1, False)
    assert a.payload["type"] == "buttonPressed"
    assert a.payload["bootId"] == rig.device.boot_id
    assert a.payload["eventId"] != b.payload["eventId"]


def test_button_press_offline_returns_nothing(contracts: Contracts):
    rig = Rig(contracts)
    assert rig.device.press_button() == []


def test_door_inputs(rig: Rig):
    assert rig.device.open_door() == []  # no phase change
    assert rig.device.close_door() == []
    assert rig.device.open_door() == []


def test_open_door_when_finished_sends_telemetry(rig: Rig):
    rig.run("start", START_PARAMS)
    rig.wait(300)
    assert rig.device._machine.phase.value == "finished"
    assert phases(rig.check(rig.device.open_door())) == ["idle"]


def test_fault_inputs(rig: Rig):
    out = rig.check(rig.device.inject_fault("E_MOTOR"))
    assert phases(out) == ["fault"]
    assert out[0].payload["metrics"]["faultCode"] == "E_MOTOR"
    assert rig.device.inject_fault("E_OTHER") == []
    assert phases(rig.check(rig.device.clear_fault())) == ["idle"]
    assert rig.device.clear_fault() == []


def test_inputs_catch_up_time_first(rig: Rig):
    rig.run("start", START_PARAMS)
    rig.clock.advance(100)
    out = rig.check(rig.device.inject_fault("E_TEST"))
    assert phases(out) == ["running", "fault"]  # the due tick, then the fault
    assert out[0].payload["metrics"]["remainingSec"] == 200


def test_inputs_offline_change_state_without_messages(contracts: Contracts):
    rig = Rig(contracts)
    assert rig.device.inject_fault("E_TEST") == []
    assert rig.device._machine.phase.value == "fault"
    rig.connect()
    assert rig.device.next_report_at > rig.clock.now()


# Validation and determinism


def test_invalid_metrics_reach_the_caller(contracts: Contracts, monkeypatch: pytest.MonkeyPatch):
    rig = Rig(contracts)
    monkeypatch.setattr(Machine, "metrics", lambda self: {"phase": "bogus"})
    with pytest.raises(ContractError):
        rig.device.connect()
    assert not rig.device.connected


def run_script(contracts: Contracts, seed: int) -> list[Message]:
    rig = Rig(contracts, seed=seed, speed=50)
    out = list(rig.device.connect())
    out += rig.device.press_button()
    out += rig.run("start", START_PARAMS)
    out += rig.wait(7)
    out += rig.device.press_button()
    out += rig.wait(5)
    out += rig.device.inject_fault("E_TEST")
    out += rig.device.clear_fault()
    return out


def test_same_seed_gives_identical_messages(contracts: Contracts):
    a = run_script(contracts, 3)
    b = run_script(contracts, 3)
    assert a == b
    assert len(a) > 8


def test_other_seed_gives_other_ids(contracts: Contracts):
    a = run_script(contracts, 3)
    b = run_script(contracts, 4)
    assert a[0].payload["bootId"] != b[0].payload["bootId"]
    ids = lambda ms: [m.payload["eventId"] for m in ms if m.channel is Channel.EVENT]  # noqa: E731
    assert ids(a) != ids(b)
