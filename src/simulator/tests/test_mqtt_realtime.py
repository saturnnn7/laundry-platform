import json
import logging
import queue
from collections.abc import Callable
from datetime import timedelta
from pathlib import Path

import pytest

from laundry_sim.clock import FakeClock
from laundry_sim.contracts import Channel, Contracts, format_ts
from laundry_sim.fleet import build_fleet
from laundry_sim.machine import Kind
from laundry_sim.mqtt.client import MqttError
from laundry_sim.mqtt.fake import FakeMqttClient
from laundry_sim.mqtt.link import Connected
from laundry_sim.mqtt.realtime import RealtimeRunner
from laundry_sim.mqtt.settings import BrokerSettings
from laundry_sim.scenarios import load_scenario

CONTRACTS = Contracts.load()
LOCATION = "5d1c1c3e-3f43-4a54-9a0e-2f1d8c0b7a11"
MAX_WAIT_CALLS = 200_000


class LoggedClient(FakeMqttClient):
    """A fake client that writes publish, wait and disconnect into a shared log."""

    def __init__(self, device_id: str, log: list[tuple[str, str]]) -> None:
        super().__init__()
        self.device_id = device_id
        self.log = log
        self.fail_publishes = 0

    def publish(self, topic, payload, qos, retain):
        if self.fail_publishes > 0 and self.connected:
            self.fail_publishes -= 1
            raise MqttError("simulated publish failure")
        super().publish(topic, payload, qos, retain)
        self.log.append((self.device_id, "publish"))

    def wait_for_publishes(self, timeout_sec):
        self.log.append((self.device_id, "wait"))
        return super().wait_for_publishes(timeout_sec)

    def disconnect(self):
        self.log.append((self.device_id, "disconnect"))
        super().disconnect()


class Harness:
    """Runs the real-time runner with fake clients and a fake clock: no sleeping."""

    def __init__(
        self,
        tmp_path: Path,
        devices: int = 2,
        seed: int = 1,
        scenario=None,
        auto_connect: bool = True,
        **options,
    ) -> None:
        self.clock = FakeClock()
        self.start = self.clock.now()
        fleet = build_fleet(devices, Kind.WASHER, seed, LOCATION, self.clock, CONTRACTS, 1.0)
        self.log: list[tuple[str, str]] = []
        self.clients: dict[str, LoggedClient] = {}
        self.devices = fleet.devices
        self.scheduled: list[tuple[float, Callable[[], None]]] = []
        self.after_advance: list[tuple[Callable[[], bool], Callable[[], None]]] = []
        self.calls = 0
        self.auto_connect = auto_connect
        self.runner = RealtimeRunner(
            client_factory=self._factory,
            devices=fleet.devices,
            broker=BrokerSettings(cert_dir=tmp_path),
            clock=self.clock,
            rng=fleet.runner_rng,
            scenario=load_scenario(scenario) if isinstance(scenario, str) else scenario,
            wait=self._wait,
            **options,
        )

    def _factory(self, device_id: str) -> LoggedClient:
        client = LoggedClient(device_id, self.log)
        self.clients[device_id] = client
        return client

    def at(self, seconds: float, action: Callable[[], None]) -> None:
        self.scheduled.append((seconds, action))

    def elapsed(self) -> float:
        return (self.clock.now() - self.start).total_seconds()

    def connect_all(self) -> None:
        for client in self.clients.values():
            client.simulate_connect()

    def _wait(self, events: queue.Queue, timeout: float):
        self.calls += 1
        assert self.calls < MAX_WAIT_CALLS, "the run does not end"
        if self.calls == 1 and self.auto_connect:
            self.connect_all()
        for item in list(self.scheduled):
            if self.elapsed() >= item[0]:
                self.scheduled.remove(item)
                item[1]()
        try:
            return events.get_nowait()
        except queue.Empty:
            pass
        self.clock.advance(timeout)
        for item in list(self.after_advance):
            if item[0]():
                self.after_advance.remove(item)
                item[1]()
        try:
            return events.get_nowait()
        except queue.Empty:
            return None

    def run(self):
        return self.runner.run()

    def published(self, device_id: str) -> list[tuple[str, dict]]:
        return [(t, json.loads(p)) for t, p, _, _ in self.clients[device_id].published]

    def command(
        self, name: str, params: dict | None = None, command_id: str | None = None
    ) -> bytes:
        payload = {
            "schemaVersion": 1,
            "commandId": command_id or "6095865c-6f8f-44c9-9e43-2c2e3b80883c",
            "command": name,
            "issuedAt": format_ts(self.clock.now()),
            "expiresAt": format_ts(self.clock.now() + timedelta(seconds=60)),
        }
        if params is not None:
            payload["params"] = params
        return json.dumps(payload).encode()

    def validate_all(self) -> None:
        for client in self.clients.values():
            for topic, payload, _, _ in client.published:
                CONTRACTS.validate(Channel(topic.split("/", 3)[3]), json.loads(payload))


def channel(topic: str) -> str:
    return topic.split("/", 3)[3]


def kinds(published: list[tuple[str, dict]]) -> list[str]:
    return [channel(t) for t, _ in published]


def phases(published: list[tuple[str, dict]]) -> list[str]:
    return [p["metrics"]["phase"] for t, p in published if channel(t) == "telemetry"]


def seqs(published: list[tuple[str, dict]]) -> list[int]:
    return [p["seq"] for t, p in published if channel(t) == "telemetry"]


# Start and connect


def test_each_device_gets_its_own_client_will_and_connect_call(tmp_path: Path):
    h = Harness(tmp_path, auto_connect=False, connect_timeout_sec=1.0)
    result = h.run()
    assert result.ended_by == "connect_timeout"
    assert sorted(h.clients) == ["sim-0001", "sim-0002"]
    for device_id, client in h.clients.items():
        assert client.will[0] == f"v1/{LOCATION}/{device_id}/status"
        assert client.will[1:] == (b'{"state":"offline"}', 1, True)
        assert client.connect_calls == [("localhost", 8883)]
        assert client.published == []


def test_only_the_connected_device_publishes_in_order(tmp_path: Path):
    h = Harness(tmp_path, auto_connect=False)
    h.at(
        0,
        h.clients["sim-0001"].simulate_connect
        if False
        else (lambda: h.clients["sim-0001"].simulate_connect()),
    )
    h.at(3, h.runner.request_stop)
    result = h.run()
    assert result.ended_by == "stopped"
    first = h.published("sim-0001")
    assert kinds(first) == ["status", "telemetry", "status"]
    assert first[0][1]["state"] == "online"
    assert first[2][1]["state"] == "offline"
    assert [r for _, _, _, r in h.clients["sim-0001"].published] == [True, False, True]
    assert h.published("sim-0002") == []
    h.validate_all()


def test_shutdown_publishes_offline_then_waits_then_disconnects(tmp_path: Path):
    h = Harness(tmp_path)
    h.at(5, h.runner.request_stop)
    h.run()
    for device_id, client in h.clients.items():
        mine = [what for who, what in h.log if who == device_id]
        assert mine[-3:] == ["publish", "wait", "disconnect"]
        last = h.published(device_id)[-1][1]
        assert (last["state"], last["deviceId"]) == ("offline", device_id)
        assert client.disconnected_cleanly
        assert client.wait_calls == [5.0]


def test_stop_before_the_run_still_closes_the_links(tmp_path: Path):
    h = Harness(tmp_path, auto_connect=False)
    h.runner.request_stop()
    result = h.run()
    assert result.ended_by == "stopped"
    assert all(c.disconnected_cleanly for c in h.clients.values())
    assert all(c.published == [] for c in h.clients.values())


# Commands


def test_command_reaches_only_its_device_ack_then_telemetry(tmp_path: Path):
    h = Harness(tmp_path)
    link_topic = f"v1/{LOCATION}/sim-0001/cmd"
    h.at(
        2,
        lambda: h.clients["sim-0001"].simulate_message(
            link_topic, h.command("unlock", {"displayName": "Anna"})
        ),
    )
    h.at(4, h.runner.request_stop)
    result = h.run()
    a, b = h.published("sim-0001"), h.published("sim-0002")
    assert kinds(a) == ["status", "telemetry", "cmd/ack", "telemetry", "status"]
    assert a[2][1]["status"] == "ok"
    assert kinds(b) == ["status", "telemetry", "status"]
    assert result.commands_received == 1
    h.validate_all()


def test_unreadable_commands_do_not_crash_the_run(tmp_path: Path):
    h = Harness(tmp_path, devices=1)
    topic = f"v1/{LOCATION}/sim-0001/cmd"
    client = lambda: h.clients["sim-0001"]  # noqa: E731
    h.at(1, lambda: client().simulate_message(topic, b'{"command":"stop"}'))
    h.at(1, lambda: client().simulate_message(topic, b'{"commandId":"nope"}'))
    h.at(1, lambda: client().simulate_message(topic, b"[1,2]"))
    h.at(2, lambda: client().simulate_message(topic, b"not json"))
    h.at(3, h.runner.request_stop)
    result = h.run()
    assert result.ended_by == "stopped"
    assert result.commands_received == 3
    assert result.dropped_messages == 1
    assert h.devices[0].dropped_commands == 3
    assert "cmd/ack" not in kinds(h.published("sim-0001"))


def test_event_for_an_unknown_device_is_ignored(tmp_path: Path, caplog):
    h = Harness(tmp_path, devices=1)
    h.at(1, lambda: h.runner.events.put(Connected("ghost")))
    h.at(2, h.runner.request_stop)
    with caplog.at_level(logging.WARNING, logger="laundry_sim.mqtt"):
        result = h.run()
    assert result.ended_by == "stopped"
    assert "unknown device" in caplog.text


# Time, offline and reconnect


def test_telemetry_follows_the_report_interval(tmp_path: Path):
    h = Harness(tmp_path, devices=1)
    h.at(130, h.runner.request_stop)
    h.run()
    published = h.published("sim-0001")
    assert seqs(published) == [0, 1, 2]
    stamps = [p["ts"] for t, p in published if channel(t) == "telemetry"]
    assert stamps[1] == format_ts(h.start + timedelta(seconds=60))
    assert stamps[2] == format_ts(h.start + timedelta(seconds=120))


def test_offline_publishes_nothing_but_the_machine_runs_and_reconnect_continues(tmp_path: Path):
    h = Harness(tmp_path, devices=1)
    client = lambda: h.clients["sim-0001"]  # noqa: E731
    topic = f"v1/{LOCATION}/sim-0001/cmd"
    h.at(
        1,
        lambda: client().simulate_message(
            topic, h.command("start", {"programId": "p", "minutes": 5})
        ),
    )
    h.at(10, lambda: client().simulate_connection_lost())
    h.at(400, lambda: client().simulate_connect())
    h.at(402, h.runner.request_stop)
    count_before_loss = []
    h.at(11, lambda: count_before_loss.append(len(client().published)))
    count_before_reconnect = []
    h.at(399, lambda: count_before_reconnect.append(len(client().published)))
    result = h.run()
    assert count_before_loss == count_before_reconnect  # nothing while offline
    assert result.reconnects == 1
    published = h.published("sim-0001")
    onlines = [p for t, p in published if channel(t) == "status" and p["state"] == "online"]
    assert len(onlines) == 2
    assert onlines[0]["bootId"] == onlines[1]["bootId"]
    assert seqs(published) == list(range(len(seqs(published))))
    after = [p for t, p in published[count_before_reconnect[0] :] if channel(t) == "telemetry"]
    assert after[0]["metrics"]["phase"] == "idle"  # the cycle ended while offline
    assert after[0]["metrics"]["doorClosed"] is False
    h.validate_all()


def test_loss_when_a_report_is_due_leaves_no_seq_gap(tmp_path: Path):
    h = Harness(tmp_path, devices=1)
    client = h.clients["sim-0001"]
    topic = f"v1/{LOCATION}/sim-0001/cmd"
    h.at(
        1,
        lambda: client.simulate_message(
            topic, h.command("start", {"programId": "p", "minutes": 5})
        ),
    )
    # The connection drops at the very moment a report becomes due.
    device = h.devices[0]
    due = lambda: h.elapsed() > 30 and h.clock.now() >= device.next_report_at  # noqa: E731
    h.after_advance.append((due, client.simulate_connection_lost))
    h.at(100, client.simulate_connect)
    h.at(102, h.runner.request_stop)
    published_at_loss: list[int] = []
    h.at(61, lambda: published_at_loss.append(len(client.published)))
    result = h.run()
    assert result.publish_errors == 0
    published = h.published("sim-0001")
    telemetry = [p for t, p in published if channel(t) == "telemetry"]
    last_before = [p for p in telemetry if p["ts"] < format_ts(h.start + timedelta(seconds=100))][
        -1
    ]
    after = [p for p in telemetry if p["ts"] >= format_ts(h.start + timedelta(seconds=100))]
    assert after[0]["seq"] == last_before["seq"] + 1
    assert after[0]["bootId"] == last_before["bootId"]
    assert seqs(published) == list(range(len(seqs(published))))
    assert after[0]["metrics"]["phase"] == "running"
    assert after[0]["metrics"]["remainingSec"] <= 300 - 98  # the machine advanced offline


def test_publish_error_is_counted_and_the_loop_goes_on(tmp_path: Path):
    h = Harness(tmp_path, devices=1)
    h.clients["sim-0001"].fail_publishes = 0

    def break_first_publish():
        h.clients["sim-0001"].fail_publishes = 1

    h.at(0, break_first_publish)
    h.at(70, h.runner.request_stop)
    # The first publish after connect (the online status) fails.
    result = h.run()
    assert result.publish_errors == 1
    assert result.ended_by == "stopped"
    assert phases(h.published("sim-0001"))  # later telemetry still got through


# Failures that end the run


def test_connect_timeout(tmp_path: Path):
    h = Harness(tmp_path, devices=1, auto_connect=False, connect_timeout_sec=5.0)
    result = h.run()
    assert result.ended_by == "connect_timeout"
    assert 5.0 <= h.elapsed() < 6.0
    assert h.clients["sim-0001"].disconnected_cleanly


def test_connect_timeout_when_only_some_devices_connect(tmp_path: Path):
    h = Harness(tmp_path, auto_connect=False, connect_timeout_sec=5.0)
    h.at(0, lambda: h.clients["sim-0001"].simulate_connect())
    result = h.run()
    assert result.ended_by == "connect_timeout"
    assert kinds(h.published("sim-0001"))[-1] == "status"  # went offline cleanly


def test_connect_failure_is_counted(tmp_path: Path):
    h = Harness(tmp_path, devices=1, auto_connect=False, connect_timeout_sec=3.0)
    h.at(0, lambda: h.clients["sim-0001"].simulate_failure("refused"))
    result = h.run()
    assert result.connect_failures == 1
    assert result.ended_by == "connect_timeout"


def test_refused_subscription_ends_the_run(tmp_path: Path):
    h = Harness(tmp_path, devices=1)
    topic = f"v1/{LOCATION}/sim-0001/cmd"
    h.at(1, lambda: h.clients["sim-0001"].simulate_subscribe_result(topic, False))
    result = h.run()
    assert result.ended_by == "subscription_refused"
    assert h.clients["sim-0001"].disconnected_cleanly


# Scenarios


def test_shipped_scenario_runs_to_its_end(tmp_path: Path):
    h = Harness(tmp_path, scenario="wash-cycle")
    result = h.run()
    assert result.ended_by == "scenario_end"
    for device_id, client in h.clients.items():
        published = h.published(device_id)
        assert kinds(published)[0] == "status"
        assert published[-1][1]["state"] == "offline"
        collapsed = []
        for phase in phases(published):
            if not collapsed or collapsed[-1] != phase:
                collapsed.append(phase)
        assert collapsed == ["idle", "running", "finished", "idle"]
        acks = [p for t, p in published if channel(t) == "cmd/ack"]
        assert [a["status"] for a in acks] == ["ok", "ok", "ok"]
        onlines = [p for t, p in published if channel(t) == "status" and p["state"] == "online"]
        assert len(onlines) == 1  # the connect step is skipped
        assert client.disconnected_cleanly
        assert client.wait_calls == [5.0]
    assert h.elapsed() == pytest.approx(400.0, abs=1.0)
    h.validate_all()


def test_steps_run_at_their_time(tmp_path: Path):
    h = Harness(tmp_path, devices=1, scenario="button-press")
    h.run()
    events = [p for t, p in h.published("sim-0001") if channel(t) == "event"]
    assert [e["ts"] for e in events] == [format_ts(h.start + timedelta(seconds=5))]


def test_disconnect_step_drops_each_client_without_a_clean_disconnect(tmp_path: Path):
    h = Harness(tmp_path, devices=2, scenario="offline")
    h.at(130, h.connect_all)
    result = h.run()
    assert result.ended_by == "scenario_end"
    assert result.reconnects == 2
    for client in h.clients.values():
        assert client.drop_calls == 1
    # No traffic between the drop (70 s) and the reconnect (130 s).
    for device_id in h.clients:
        published = h.published(device_id)
        stamps = [p["ts"] for _, p in published if "ts" in p]
        gap = [
            s
            for s in stamps
            if format_ts(h.start + timedelta(seconds=70.5))
            < s
            < format_ts(h.start + timedelta(seconds=129.5))
        ]
        assert gap == []
    h.validate_all()


def test_scripted_commands_can_be_turned_off(tmp_path: Path):
    on = Harness(tmp_path, devices=1, scenario="button-press")
    on.run()
    off = Harness(tmp_path, devices=1, scenario="button-press", apply_scripted_commands=False)
    off.run()
    assert "cmd/ack" in kinds(on.published("sim-0001"))
    assert "cmd/ack" not in kinds(off.published("sim-0001"))
    assert "event" in kinds(off.published("sim-0001"))


def test_same_seed_gives_the_same_messages(tmp_path: Path):
    def once(seed: int):
        h = Harness(tmp_path, seed=seed, scenario="wash-cycle")
        h.run()
        return {d: h.published(d) for d in sorted(h.clients)}

    assert once(3) == once(3)
    assert once(3) != once(4)


def _log_run(tmp_path: Path, level: int, caplog) -> tuple[Harness, list[logging.LogRecord]]:
    h = Harness(tmp_path, devices=1, scenario="idle")
    client = h.clients["sim-0001"]
    h.at(10, client.simulate_connection_lost)
    h.at(20, client.simulate_connect)
    h.at(30, h.runner.request_stop)
    with caplog.at_level(level, logger="laundry_sim.mqtt"):
        h.run()
    return h, [r for r in caplog.records if r.name == "laundry_sim.mqtt"]


def test_progress_is_logged_at_info(tmp_path: Path, caplog):
    h, records = _log_run(tmp_path, logging.INFO, caplog)
    messages = [r.getMessage() for r in records if r.levelno == logging.INFO]
    assert any("run started: 1 devices, scenario idle" in m for m in messages)
    assert "sim-0001 connected" in messages
    assert any("scenario idle started" in m for m in messages)
    assert "sim-0001 lost the connection" in messages
    assert any(m.startswith("sim-0001 reconnected (1 reconnects") for m in messages)
    assert "stop requested" in messages
    assert "run ended: stopped" in messages
    # Order: connected, lost, reconnected, stop, end.
    order = [messages.index(m) for m in ("sim-0001 connected", "sim-0001 lost the connection")]
    assert order == sorted(order)
    assert messages.index("stop requested") < messages.index("run ended: stopped")


def test_log_lines_hold_no_payload_values_or_key_paths(tmp_path: Path, caplog):
    h, records = _log_run(tmp_path, logging.INFO, caplog)
    boot_id = h.devices[0].boot_id
    for record in records:
        text = record.getMessage()
        assert boot_id not in text
        assert LOCATION not in text
        for forbidden in (".key", ".crt", "PRIVATE", str(tmp_path)):
            assert forbidden not in text


def test_nothing_is_logged_at_info_when_the_level_is_warning(tmp_path: Path, caplog):
    _, records = _log_run(tmp_path, logging.WARNING, caplog)
    assert [r for r in records if r.levelno < logging.WARNING] == []
