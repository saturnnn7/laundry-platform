import json
import random
from dataclasses import asdict
from datetime import UTC, datetime, timedelta
from pathlib import Path

import pytest

from laundry_sim.clock import FakeClock
from laundry_sim.contracts import Channel, Contracts, format_ts
from laundry_sim.device import Device
from laundry_sim.messages import Message
from laundry_sim.runner import run_scenario
from laundry_sim.scenarios import Scenario, load_scenario

LOCATION = "5d1c1c3e-3f43-4a54-9a0e-2f1d8c0b7a11"
START = datetime(2026, 12, 2, 12, 0, 0, tzinfo=UTC)


@pytest.fixture(scope="module")
def contracts() -> Contracts:
    return Contracts.load()


class Run:
    """The result of a scenario run: (virtual seconds, message) pairs."""

    def __init__(
        self,
        scenario: Scenario | str | Path,
        contracts: Contracts,
        seed: int = 7,
        devices: int = 1,
        speed: float = 1.0,
    ) -> None:
        self.scenario = scenario if isinstance(scenario, Scenario) else load_scenario(scenario)
        self.clock = FakeClock(START)
        rng = random.Random(seed)
        self.devices = [
            Device(
                f"sim-{i:04d}",
                LOCATION,
                self.scenario.kind,
                self.clock,
                random.Random(seed + i),
                contracts,
                speed=speed,
            )
            for i in range(1, devices + 1)
        ]
        self.events: list[tuple[float, Message]] = []

        def emit(message: Message) -> None:
            contracts.validate(message.channel, message.payload)
            self.events.append(((self.clock.now() - START).total_seconds(), message))

        self.count = run_scenario(self.scenario, self.devices, self.clock, rng, emit)

    @property
    def messages(self) -> list[Message]:
        return [m for _, m in self.events]

    def of(self, channel: Channel) -> list[tuple[float, Message]]:
        return [(t, m) for t, m in self.events if m.channel is channel]

    def phases(self) -> list[str]:
        return [m.payload["metrics"]["phase"] for _, m in self.of(Channel.TELEMETRY)]


def write(tmp_path: Path, body: str) -> Path:
    path = tmp_path / "demo.toml"
    path.write_text('name = "demo"\ndescription = "d"\n' + body, encoding="utf-8", newline="\n")
    return path


def test_run_counts_messages_and_ends_at_duration(contracts: Contracts):
    run = Run("idle", contracts)
    assert run.count == len(run.events)
    assert run.clock.now() == START + timedelta(seconds=150)


def test_steps_run_at_their_exact_time(tmp_path: Path, contracts: Contracts):
    path = write(
        tmp_path,
        'duration = 30\ntick = 4\n[[step]]\nat = 0\ndo = "connect"\n'
        '[[step]]\nat = 5.5\ndo = "button"\n[[step]]\nat = 30\ndo = "button"\n',
    )
    run = Run(path, contracts)
    times = [t for t, m in run.of(Channel.EVENT)]
    assert times == [5.5, 30.0]
    stamps = [m.payload["ts"] for _, m in run.of(Channel.EVENT)]
    assert stamps == [
        format_ts(START + timedelta(seconds=5.5)),
        format_ts(START + timedelta(seconds=30)),
    ]


def test_in_sec_is_replaced_by_a_timestamp(contracts: Contracts):
    run = Run("button-press", contracts)
    # The code is shown for 60 s from t=6: the ack is ok because validUntil is in the future.
    ((_, ack),) = run.of(Channel.CMD_ACK)
    assert ack.payload["status"] == "ok"


def test_in_sec_value_in_the_command(tmp_path: Path, contracts: Contracts):
    path = write(
        tmp_path,
        'duration = 12\n[[step]]\nat = 0\ndo = "connect"\n'
        '[[step]]\nat = 10\ndo = "command"\ncommand = "showCode"\n'
        'params = { code = "AB23CD", validUntil = { in_sec = 5 } }\n',
    )
    run = Run(path, contracts)
    device = run.devices[0]
    assert device.display == "AB23CD"  # validUntil is t=15, the run ends at t=12
    run.clock.advance(3)
    assert device.display is None


def test_negative_ttl_gives_an_expired_ack(tmp_path: Path, contracts: Contracts):
    path = write(
        tmp_path,
        'duration = 10\n[[step]]\nat = 0\ndo = "connect"\n'
        '[[step]]\nat = 5\ndo = "command"\ncommand = "stop"\nttl = -1\n',
    )
    ((_, ack),) = Run(path, contracts).of(Channel.CMD_ACK)
    assert ack.payload["status"] == "rejected"
    assert ack.payload["reason"] == "expired"


def dump(run: Run) -> str:
    return json.dumps([(t, asdict(m)) for t, m in run.events], sort_keys=True)


def test_same_seed_is_byte_identical(contracts: Contracts):
    assert dump(Run("wash-cycle", contracts, seed=3)) == dump(Run("wash-cycle", contracts, seed=3))


def test_other_seed_gives_other_ids(contracts: Contracts):
    a = Run("wash-cycle", contracts, seed=3).messages
    b = Run("wash-cycle", contracts, seed=4).messages
    assert a[0].payload["bootId"] != b[0].payload["bootId"]
    ack_ids = lambda ms: [m.payload["commandId"] for m in ms if m.channel is Channel.CMD_ACK]  # noqa: E731
    assert ack_ids(a) != ack_ids(b)


@pytest.mark.parametrize("name", ["idle", "button-press", "wash-cycle", "fault", "offline"])
def test_every_shipped_scenario_runs_to_the_end_validated(name: str, contracts: Contracts):
    run = Run(name, contracts)  # Run validates every emitted message
    assert run.count > 0
    assert run.clock.now() == START + timedelta(seconds=run.scenario.duration)


def test_idle(contracts: Contracts):
    run = Run("idle", contracts)
    assert [t for t, _ in run.of(Channel.TELEMETRY)] == [0.0, 60.0, 120.0]
    assert [m.payload["seq"] for _, m in run.of(Channel.TELEMETRY)] == [0, 1, 2]


def test_button_press(contracts: Contracts):
    run = Run("button-press", contracts)
    ((t, event),) = run.of(Channel.EVENT)
    assert (t, event.payload["type"]) == (5.0, "buttonPressed")
    ((t, ack),) = run.of(Channel.CMD_ACK)
    assert (t, ack.payload["status"]) == (6.0, "ok")


def test_wash_cycle(contracts: Contracts):
    run = Run("wash-cycle", contracts)
    status = run.of(Channel.STATUS)
    assert status[0][1].payload["state"] == "online"
    phases = run.phases()
    collapsed = [p for i, p in enumerate(phases) if i == 0 or p != phases[i - 1]]
    assert collapsed == ["idle", "running", "finished", "idle"]
    acks = run.of(Channel.CMD_ACK)
    assert [(t, m.payload["status"]) for t, m in acks] == [(12.0, "ok"), (20.0, "ok"), (22.0, "ok")]
    assert phases[-1] == "idle"
    last = run.of(Channel.TELEMETRY)[-1][1].payload["metrics"]
    assert not last["doorClosed"]


def test_fault(contracts: Contracts):
    run = Run("fault", contracts)
    tele = run.of(Channel.TELEMETRY)
    faulted = [
        (t, m.payload["metrics"]) for t, m in tele if m.payload["metrics"]["phase"] == "fault"
    ]
    assert faulted
    assert {m["faultCode"] for _, m in faulted} == {"E_DRAIN"}
    assert len({m["remainingSec"] for _, m in faulted}) == 1
    assert faulted[0][0] == 60.0
    after = [(t, m.payload["metrics"]["phase"]) for t, m in tele if t >= 120]
    assert (120.0, "idle") in after
    assert "fault" not in [p for t, p in after if t > 120]


def test_offline(contracts: Contracts):
    run = Run("offline", contracts)
    will = [(t, m) for t, m in run.of(Channel.STATUS) if m.payload["state"] == "offline"]
    assert [t for t, _ in will] == [70.0]
    assert will[0][1].payload == {"state": "offline"}
    assert will[0][1].retain
    assert [e for e in run.events if 70.0 < e[0] < 130.0] == []
    tele = run.of(Channel.TELEMETRY)
    before = [m for t, m in tele if t < 70]
    after = [m for t, m in tele if t >= 130]
    assert after[0].payload["seq"] == before[-1].payload["seq"] + 1
    assert after[0].payload["bootId"] == before[-1].payload["bootId"]
    onlines = [t for t, m in run.of(Channel.STATUS) if m.payload["state"] == "online"]
    assert onlines == [0.0, 130.0]


def test_three_devices_run_wash_cycle(contracts: Contracts):
    run = Run("wash-cycle", contracts, devices=3)
    ids = ["sim-0001", "sim-0002", "sim-0003"]
    for message in run.messages:
        assert message.topic.split("/")[2] in ids
        if "deviceId" in message.payload:
            assert message.topic.split("/")[2] == message.payload["deviceId"]
    boots = {d.boot_id for d in run.devices}
    assert len(boots) == 3
    for device_id in ids:
        own = [m for m in run.messages if m.topic.split("/")[2] == device_id]
        assert {m.channel for m in own} >= {Channel.STATUS, Channel.TELEMETRY, Channel.CMD_ACK}
    command_ids = [m.payload["commandId"] for m in run.messages if m.channel is Channel.CMD_ACK]
    assert len(command_ids) == len(set(command_ids)) == 9
