import logging
import ssl
from types import SimpleNamespace
from typing import Any

import paho.mqtt.client as mqtt
import pytest

from laundry_sim.mqtt import paho_client
from laundry_sim.mqtt.client import ClientConfig, ClientHandlers, MqttError
from laundry_sim.mqtt.paho_client import PahoClient


class RC:
    """Stand-in for a paho reason code."""

    def __init__(self, failure: bool, text: str = "ok") -> None:
        self.is_failure = failure
        self._text = text

    def __str__(self) -> str:
        return self._text


class StubInfo:
    """Stand-in for paho's MQTTMessageInfo."""

    def __init__(self, rc: int, published: bool = True) -> None:
        self.rc = rc
        self.published = published
        self.waited: list[float] = []

    def is_published(self) -> bool:
        return self.published

    def wait_for_publish(self, timeout: float | None = None) -> None:
        self.waited.append(timeout)
        if self.error is not None:
            raise self.error

    error: Exception | None = None


class StubClient:
    """Replaces paho's Client: no sockets, no threads. Records every call."""

    instances: list["StubClient"] = []

    def __init__(self, **kwargs: Any) -> None:
        self.init_kwargs = kwargs
        self.calls: list[tuple] = []
        self.publish_rc = mqtt.MQTT_ERR_SUCCESS
        self.publish_published = True
        self.infos: list[StubInfo] = []
        self.sock = None
        self.subscribe_rc = mqtt.MQTT_ERR_SUCCESS
        self._mid = 0
        StubClient.instances.append(self)

    def tls_set_context(self, context):
        self.calls.append(("tls_set_context", context))

    def tls_set(self, *args, **kwargs):
        raise AssertionError("tls_set must not be called")

    def tls_insecure_set(self, *args, **kwargs):
        raise AssertionError("tls_insecure_set must not be called")

    def will_set(self, topic, payload, qos, retain):
        self.calls.append(("will_set", topic, payload, qos, retain))

    def reconnect_delay_set(self, min_delay, max_delay):
        self.calls.append(("reconnect_delay_set", min_delay, max_delay))

    def connect_async(self, host, port, keepalive):
        self.calls.append(("connect_async", host, port, keepalive))

    def loop_start(self):
        self.calls.append(("loop_start",))

    def loop_stop(self):
        self.calls.append(("loop_stop",))

    def disconnect(self):
        self.calls.append(("disconnect",))

    def publish(self, topic, payload, qos, retain):
        self.calls.append(("publish", topic, payload, qos, retain))
        info = StubInfo(self.publish_rc, self.publish_published)
        self.infos.append(info)
        return info

    def subscribe(self, topic, qos):
        self._mid += 1
        self.calls.append(("subscribe", topic, qos))
        return self.subscribe_rc, self._mid

    def socket(self):
        return self.sock

    def names(self) -> list[str]:
        return [c[0] for c in self.calls]


@pytest.fixture
def stub(monkeypatch: pytest.MonkeyPatch) -> type[StubClient]:
    StubClient.instances = []
    monkeypatch.setattr(mqtt, "Client", StubClient)
    return StubClient


@pytest.fixture
def context() -> ssl.SSLContext:
    return ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)


class Events:
    def __init__(self) -> None:
        self.items: list[tuple] = []
        self.handlers = ClientHandlers(
            on_connect=lambda: self.items.append(("connect",)),
            on_disconnect=lambda expected: self.items.append(("disconnect", expected)),
            on_message=lambda topic, payload: self.items.append(("message", topic, payload)),
            on_subscribed=lambda topic, granted: self.items.append(("subscribed", topic, granted)),
            on_failure=lambda reason: self.items.append(("failure", reason)),
        )


def make(context: ssl.SSLContext, config: ClientConfig | None = None):
    client = PahoClient("sim-0001", context, config)
    inner = StubClient.instances[-1]
    events = Events()
    client.set_handlers(events.handlers)
    return client, inner, events


def go_online(inner: StubClient) -> None:
    inner.on_connect(inner, None, {}, RC(False), None)


def test_construction(stub, context):
    _, inner, _ = make(context)
    assert inner.init_kwargs == {
        "callback_api_version": mqtt.CallbackAPIVersion.VERSION2,
        "client_id": "sim-0001",
        "clean_session": True,
        "protocol": mqtt.MQTTv311,
    }
    contexts = [c[1] for c in inner.calls if c[0] == "tls_set_context"]
    assert len(contexts) == 1 and contexts[0] is context


def test_never_uses_tls_set_or_insecure(stub, context):
    client, inner, _ = make(context)
    client.set_will("t", b"x", 1, True)
    client.connect("localhost", 8883)
    go_online(inner)
    client.publish("a", b"1", 1, False)
    client.subscribe("b", 1)
    client.disconnect()  # the stub raises AssertionError if tls_set or tls_insecure_set is called


def test_will_set(stub, context):
    client, inner, _ = make(context)
    client.set_will("v1/x/sim-0001/status", b'{"state":"offline"}', 1, True)
    assert ("will_set", "v1/x/sim-0001/status", b'{"state":"offline"}', 1, True) in inner.calls


def test_connect_order_and_arguments(stub, context):
    client, inner, _ = make(context, ClientConfig(keepalive_sec=20, reconnect_min_sec=2.0))
    client.connect("localhost", 8883)
    assert inner.calls[1:] == [
        ("reconnect_delay_set", 2.0, 30.0),
        ("connect_async", "localhost", 8883, 20),
        ("loop_start",),
    ]
    assert inner.names().index("connect_async") < inner.names().index("loop_start")


def test_connected_follows_callbacks(stub, context):
    client, inner, events = make(context)
    assert not client.connected
    go_online(inner)
    assert client.connected
    inner.on_disconnect(inner, None, None, RC(False), None)
    assert not client.connected
    assert events.items == [("connect",), ("disconnect", False)]


def test_publish_maps_to_paho(stub, context):
    client, inner, _ = make(context)
    go_online(inner)
    client.publish("a/b", b"data", 1, True)
    assert ("publish", "a/b", b"data", 1, True) in inner.calls


def test_publish_errors(stub, context):
    client, inner, _ = make(context)
    with pytest.raises(MqttError, match="not connected"):
        client.publish("a", b"x", 1, False)
    go_online(inner)
    with pytest.raises(MqttError, match="bytes"):
        client.publish("a", "text", 1, False)  # type: ignore[arg-type]
    inner.publish_rc = mqtt.MQTT_ERR_NO_CONN
    with pytest.raises(MqttError, match="code"):
        client.publish("a", b"x", 1, False)


def test_subscribe_and_suback(stub, context):
    client, inner, events = make(context)
    go_online(inner)
    client.subscribe("v1/x/sim-0001/cmd", 1)
    assert ("subscribe", "v1/x/sim-0001/cmd", 1) in inner.calls
    inner.on_subscribe(inner, None, 1, [RC(False)], None)
    assert events.items[-1] == ("subscribed", "v1/x/sim-0001/cmd", True)


def test_suback_failure_is_translated(stub, context):
    client, inner, events = make(context)
    go_online(inner)
    client.subscribe("t", 1)
    inner.on_subscribe(inner, None, 1, [RC(True, "not authorized")], None)
    assert events.items[-1] == ("subscribed", "t", False)


def test_suback_for_unknown_id_is_ignored(stub, context, caplog):
    _, inner, events = make(context)
    with caplog.at_level(logging.WARNING, logger="laundry_sim.mqtt"):
        inner.on_subscribe(inner, None, 99, [RC(False)], None)
    assert events.items == []
    assert "unknown" in caplog.text


def test_subscribe_errors(stub, context):
    client, inner, _ = make(context)
    with pytest.raises(MqttError, match="not connected"):
        client.subscribe("t", 1)
    go_online(inner)
    inner.subscribe_rc = mqtt.MQTT_ERR_NO_CONN
    with pytest.raises(MqttError, match="code"):
        client.subscribe("t", 1)
    inner.on_subscribe(inner, None, 1, [RC(False)], None)  # not remembered: ignored


def test_refused_connack_is_a_failure(stub, context):
    client, inner, events = make(context)
    inner.on_connect(inner, None, {}, RC(True, "Not authorized"), None)
    assert not client.connected
    assert events.items == [("failure", "connection refused: Not authorized")]


def test_connect_fail_is_a_failure(stub, context):
    _, inner, events = make(context)
    inner.on_connect_fail(inner, None)
    assert len(events.items) == 1 and events.items[0][0] == "failure"
    assert "TLS" in events.items[0][1]


def test_message_translation(stub, context):
    _, inner, events = make(context)
    inner.on_message(inner, None, SimpleNamespace(topic="a/b", payload=bytearray(b"hi")))
    assert events.items == [("message", "a/b", b"hi")]
    assert type(events.items[0][2]) is bytes


def test_disconnect_order_and_expected(stub, context):
    client, inner, events = make(context)
    client.connect("localhost", 8883)
    go_online(inner)
    client.disconnect()
    assert inner.names()[-2:] == ["disconnect", "loop_stop"]
    inner.on_disconnect(inner, None, None, RC(False), None)
    assert events.items[-1] == ("disconnect", True)
    assert not client.connected


def test_loss_is_unexpected_and_connect_resets_expectation(stub, context):
    client, inner, events = make(context)
    client.connect("localhost", 8883)
    go_online(inner)
    client.disconnect()
    client.connect("localhost", 8883)
    go_online(inner)
    inner.on_disconnect(inner, None, None, RC(True, "lost"), None)
    assert events.items[-1] == ("disconnect", False)


def test_handler_exceptions_are_logged_not_raised(stub, context, caplog):
    client, inner, _ = make(context)

    def boom(*_args):
        raise RuntimeError("handler bug")

    client.set_handlers(
        ClientHandlers(
            on_connect=boom,
            on_disconnect=boom,
            on_message=boom,
            on_subscribed=boom,
            on_failure=boom,
        )
    )
    with caplog.at_level(logging.ERROR, logger="laundry_sim.mqtt"):
        go_online(inner)
        client.subscribe("t", 1)
        inner.on_subscribe(inner, None, 1, [RC(False)], None)
        inner.on_message(inner, None, SimpleNamespace(topic="t", payload=b"x"))
        inner.on_connect_fail(inner, None)
        inner.on_connect(inner, None, {}, RC(True, "no"), None)
        inner.on_disconnect(inner, None, None, RC(False), None)
    assert caplog.text.count("error in an MQTT handler") == 6
    assert client.connected is False


def test_logger_name():
    assert paho_client.LOGGER.name == "laundry_sim.mqtt"


def test_wait_for_publishes_true_when_all_acknowledged(stub, context):
    client, inner, _ = make(context)
    go_online(inner)
    assert client.wait_for_publishes(1.0) is True  # nothing pending
    inner.publish_published = False
    client.publish("a", b"1", 1, False)
    client.publish("a", b"2", 1, False)
    for info in inner.infos:
        info.published = True  # the broker acknowledges both
    assert client.wait_for_publishes(1.0) is True
    assert all(len(i.waited) == 1 and 0 <= i.waited[0] <= 1.0 for i in inner.infos)


def test_wait_for_publishes_false_on_timeout(stub, context):
    client, inner, _ = make(context)
    go_online(inner)
    inner.publish_published = False
    client.publish("a", b"1", 1, False)
    assert client.wait_for_publishes(0.0) is False
    inner.infos[0].published = True
    assert client.wait_for_publishes(0.0) is True


def test_wait_for_publishes_false_when_paho_cannot_wait(stub, context):
    client, inner, _ = make(context)
    go_online(inner)
    client.publish("a", b"1", 1, False)
    inner.infos[0].error = ValueError("not queued")
    assert client.wait_for_publishes(1.0) is False


def test_acknowledged_publishes_are_dropped_from_the_list(stub, context):
    client, inner, _ = make(context)
    go_online(inner)
    for _ in range(5):
        client.publish("a", b"x", 1, False)
    assert len(client._unacknowledged) <= 1
    client.wait_for_publishes(1.0)
    assert client._unacknowledged == []


class StubSocket:
    def __init__(self) -> None:
        self.closed = 0

    def close(self) -> None:
        self.closed += 1


def test_drop_closes_the_socket_without_disconnect(stub, context):
    client, inner, _ = make(context)
    inner.sock = StubSocket()
    client.drop()
    assert inner.sock.closed == 1
    assert "disconnect" not in inner.names()
    assert "loop_stop" not in inner.names()


def test_drop_without_a_socket_does_nothing(stub, context):
    client, inner, _ = make(context)
    client.drop()
    assert "disconnect" not in inner.names()
