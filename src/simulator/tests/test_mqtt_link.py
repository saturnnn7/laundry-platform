import json
import logging
import queue
import random
from pathlib import Path

import pytest

from laundry_sim.clock import FakeClock
from laundry_sim.contracts import Channel, Contracts, format_ts
from laundry_sim.device import Device
from laundry_sim.machine import Kind
from laundry_sim.messages import Message
from laundry_sim.mqtt.client import MqttError
from laundry_sim.mqtt.fake import FakeMqttClient
from laundry_sim.mqtt.link import (
    MAX_INCOMING_BYTES,
    CommandReceived,
    Connected,
    ConnectFailed,
    Disconnected,
    LinkEvent,
    MqttDeviceLink,
    SubscriptionResult,
)
from laundry_sim.mqtt.settings import BrokerSettings

LOCATION = "5d1c1c3e-3f43-4a54-9a0e-2f1d8c0b7a11"
CONTRACTS = Contracts.load()


class SpyQueue(queue.Queue):
    """Records how many subscriptions existed whenever an event is put."""

    def __init__(self, client: FakeMqttClient) -> None:
        super().__init__()
        self.client = client
        self.subscriptions_at_put: list[int] = []

    def put(self, item, block=True, timeout=None):
        self.subscriptions_at_put.append(len(self.client.subscriptions))
        super().put(item, block, timeout)


class Rig:
    def __init__(self, tmp_path: Path, host: str = "localhost", port: int = 8883) -> None:
        self.client = FakeMqttClient()
        self.events: SpyQueue = SpyQueue(self.client)
        self.clock = FakeClock()
        self.device = Device(
            "sim-0001", LOCATION, Kind.WASHER, self.clock, random.Random(1), CONTRACTS
        )
        self.broker = BrokerSettings(host=host, port=port, cert_dir=tmp_path)
        self.link = MqttDeviceLink(
            self.client, "sim-0001", LOCATION, self.device.last_will(), self.broker, self.events
        )

    def drain(self) -> list[LinkEvent]:
        out = []
        while True:
            try:
                out.append(self.events.get_nowait())
            except queue.Empty:
                return out

    def online(self) -> None:
        self.link.start()
        self.client.simulate_connect()
        self.drain()


@pytest.fixture
def rig(tmp_path: Path) -> Rig:
    return Rig(tmp_path)


def test_will_is_registered(rig: Rig):
    rig.link.start()
    topic, payload, qos, retain = rig.client.will
    assert topic == f"v1/{LOCATION}/sim-0001/status"
    assert json.loads(payload) == {"state": "offline"}
    assert payload == b'{"state":"offline"}'
    assert (qos, retain) == (1, True)


def test_start_connects_to_the_broker_settings(tmp_path: Path):
    rig = Rig(tmp_path, host="broker.example.org", port=8884)
    rig.link.start()
    assert rig.client.connect_calls == [("broker.example.org", 8884)]


def test_properties(rig: Rig):
    assert rig.link.command_topic == f"v1/{LOCATION}/sim-0001/cmd"
    assert not rig.link.connected
    assert rig.link.dropped_messages == 0
    rig.online()
    assert rig.link.connected


def test_subscribes_before_connected_event_on_every_connect(rig: Rig):
    rig.link.start()
    rig.client.simulate_connect()
    assert rig.client.subscriptions == [(rig.link.command_topic, 1)]
    assert rig.events.subscriptions_at_put == [1]
    assert rig.drain() == [Connected("sim-0001")]
    rig.client.simulate_connection_lost()
    assert rig.drain() == [Disconnected("sim-0001", False)]
    rig.client.simulate_connect()
    assert rig.client.subscriptions == [(rig.link.command_topic, 1)] * 2
    assert rig.events.subscriptions_at_put[-1] == 2
    assert rig.drain() == [Connected("sim-0001")]


def test_publish_encodes_compact_json_with_flags(rig: Rig):
    rig.online()
    status = Message(
        Channel.STATUS, f"v1/{LOCATION}/sim-0001/status", {"state": "x", "a": "\u00e9"}, 1, True
    )
    tele = Message(Channel.TELEMETRY, f"v1/{LOCATION}/sim-0001/telemetry", {"seq": 0}, 1, False)
    rig.link.publish(status)
    rig.link.publish(tele)
    (t1, p1, q1, r1), (t2, p2, q2, r2) = rig.client.published
    assert (t1, q1, r1) == (status.topic, 1, True)
    assert p1 == b'{"a":"\\u00e9","state":"x"}'
    assert p1.isascii()
    assert (t2, p2, q2, r2) == (tele.topic, b'{"seq":0}', 1, False)


def test_publish_of_another_device_is_refused(rig: Rig):
    rig.online()
    for bad in (
        f"v1/{LOCATION}/sim-0002/telemetry",
        f"v1/{LOCATION}/sim-00011/telemetry",
        "v1/other/sim-0001/event",
    ):
        with pytest.raises(ValueError):
            rig.link.publish(Message(Channel.EVENT, bad, {}, 1, False))
    assert rig.client.published == []


def test_publish_while_offline_raises(rig: Rig):
    message = Message(Channel.EVENT, f"v1/{LOCATION}/sim-0001/event", {}, 1, False)
    with pytest.raises(MqttError):
        rig.link.publish(message)


@pytest.mark.parametrize(
    ("raw", "expected"),
    [
        (b'{"command":"stop"}', {"command": "stop"}),
        (b"[1,2]", [1, 2]),
        (b"42", 42),
        (b'"text"', "text"),
        (b"null", None),
    ],
)
def test_valid_json_becomes_a_command_event(rig: Rig, raw: bytes, expected: object):
    rig.online()
    rig.client.simulate_message(rig.link.command_topic, raw)
    assert rig.drain() == [CommandReceived("sim-0001", expected)]
    assert rig.link.dropped_messages == 0


def test_bad_incoming_messages_are_dropped_and_logged(rig: Rig, caplog):
    rig.online()
    cases = [
        (f"v1/{LOCATION}/sim-0001/telemetry", b'{"a":1}', "unexpected topic"),
        (rig.link.command_topic, b"x" * (MAX_INCOMING_BYTES + 1), "too large"),
        (rig.link.command_topic, b"\xff\xfe\x00", "UTF-8"),
        (rig.link.command_topic, b"{not json", "JSON"),
        (rig.link.command_topic, b"[" * 100000, "JSON"),
    ]
    with caplog.at_level(logging.WARNING, logger="laundry_sim.mqtt"):
        for topic, raw, _ in cases:
            rig.client.simulate_message(topic, raw)
    assert rig.drain() == []
    assert rig.link.dropped_messages == len(cases)
    for _, _, reason in cases:
        assert reason in caplog.text
    assert "{not json" not in caplog.text


def test_largest_allowed_payload_is_accepted(rig: Rig):
    rig.online()
    body = b'"' + b"a" * (MAX_INCOMING_BYTES - 2) + b'"'
    assert len(body) == MAX_INCOMING_BYTES
    rig.client.simulate_message(rig.link.command_topic, body)
    assert len(rig.drain()) == 1


def test_other_events(rig: Rig, caplog):
    rig.link.start()
    rig.client.simulate_subscribe_result(rig.link.command_topic, False)
    rig.client.simulate_connection_lost()
    with caplog.at_level(logging.WARNING, logger="laundry_sim.mqtt"):
        rig.client.simulate_failure("refused")
    assert rig.drain() == [
        SubscriptionResult("sim-0001", rig.link.command_topic, False),
        Disconnected("sim-0001", False),
        ConnectFailed("sim-0001", "refused"),
    ]
    assert "refused" in caplog.text


def test_failed_subscribe_is_reported_not_connected(rig: Rig):
    rig.link.start()
    # Connect handler runs while the client says it is not connected: subscribe raises.
    rig.link._on_connect()
    (event,) = rig.drain()
    assert isinstance(event, ConnectFailed) and "subscribe failed" in event.reason


def test_close_waits_then_disconnects_cleanly(rig: Rig):
    rig.online()
    rig.link.close(timeout_sec=2.5)
    assert rig.client.wait_calls == [2.5]
    assert rig.client.disconnected_cleanly
    assert rig.drain() == [Disconnected("sim-0001", True)]


def test_close_still_disconnects_when_publishes_are_not_acknowledged(rig: Rig, caplog):
    rig.online()
    rig.client.wait_result = False
    with caplog.at_level(logging.WARNING, logger="laundry_sim.mqtt"):
        rig.link.close()
    assert rig.client.disconnected_cleanly
    assert "not acknowledged" in caplog.text
    assert rig.client.wait_calls == [5.0]


def published_payloads(rig: Rig) -> list[tuple[str, dict]]:
    return [(t, json.loads(p)) for t, p, _, _ in rig.client.published]


def test_device_through_the_link(rig: Rig):
    rig.link.start()
    rig.client.simulate_connect()
    assert rig.drain() == [Connected("sim-0001")]

    for message in rig.device.connect():
        rig.link.publish(message)
    topics = [t.rsplit("/", 1)[1] for t, _ in published_payloads(rig)]
    assert topics == ["status", "telemetry"]
    assert [r for _, _, _, r in rig.client.published] == [True, False]

    command = {
        "schemaVersion": 1,
        "commandId": "6095865c-6f8f-44c9-9e43-2c2e3b80883c",
        "command": "unlock",
        "issuedAt": format_ts(rig.clock.now()),
        "expiresAt": format_ts(rig.clock.now().replace(year=2027)),
        "params": {"displayName": "Anna"},
    }
    rig.client.simulate_message(rig.link.command_topic, json.dumps(command).encode())
    (event,) = rig.drain()
    assert isinstance(event, CommandReceived)
    for message in rig.device.handle_command(event.payload):
        rig.link.publish(message)

    for topic, payload in published_payloads(rig):
        channel = Channel(topic.split("/", 3)[3])
        CONTRACTS.validate(channel, payload)
    ack = published_payloads(rig)[2]
    assert ack[0].endswith("/cmd/ack")
    assert ack[1]["status"] == "ok"
    assert ack[1]["commandId"] == command["commandId"]
    assert rig.device.display == "Anna"
