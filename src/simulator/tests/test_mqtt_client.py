import pytest

from laundry_sim.mqtt.client import ClientConfig, ClientHandlers, MqttError
from laundry_sim.mqtt.fake import FakeMqttClient
from laundry_sim.mqtt.settings import MqttConfigError


def test_config_defaults():
    config = ClientConfig()
    assert (config.keepalive_sec, config.reconnect_min_sec, config.reconnect_max_sec) == (
        30,
        1.0,
        30.0,
    )


@pytest.mark.parametrize("keepalive", [4, 601, 0, -1, True])
def test_bad_keepalive(keepalive):
    with pytest.raises(MqttConfigError):
        ClientConfig(keepalive_sec=keepalive)


@pytest.mark.parametrize("keepalive", [5, 600])
def test_keepalive_limits_are_accepted(keepalive: int):
    assert ClientConfig(keepalive_sec=keepalive).keepalive_sec == keepalive


@pytest.mark.parametrize(("low", "high"), [(0, 5), (-1, 5), (5, 4)])
def test_bad_reconnect_range(low: float, high: float):
    with pytest.raises(MqttConfigError):
        ClientConfig(reconnect_min_sec=low, reconnect_max_sec=high)


def test_equal_reconnect_range_is_accepted():
    ClientConfig(reconnect_min_sec=2, reconnect_max_sec=2)


def test_default_handlers_do_nothing():
    handlers = ClientHandlers()
    handlers.on_connect()
    handlers.on_disconnect(True)
    handlers.on_message("t", b"x")
    handlers.on_subscribed("t", True)
    handlers.on_failure("why")


class Recorder:
    def __init__(self) -> None:
        self.events: list[tuple] = []
        self.handlers = ClientHandlers(
            on_connect=lambda: self.events.append(("connect",)),
            on_disconnect=lambda expected: self.events.append(("disconnect", expected)),
            on_message=lambda topic, payload: self.events.append(("message", topic, payload)),
            on_subscribed=lambda topic, granted: self.events.append(("subscribed", topic, granted)),
            on_failure=lambda reason: self.events.append(("failure", reason)),
        )


def make() -> tuple[FakeMqttClient, Recorder]:
    client, recorder = FakeMqttClient(), Recorder()
    client.set_handlers(recorder.handlers)
    return client, recorder


def test_fake_records_will_and_connect():
    client, _ = make()
    client.set_will("t", b"w", 1, True)
    client.connect("localhost", 8883)
    assert client.will == ("t", b"w", 1, True)
    assert client.connect_calls == [("localhost", 8883)]
    assert not client.connected


def test_fake_connect_and_traffic():
    client, rec = make()
    client.simulate_connect()
    assert client.connected
    client.publish("a", b"1", 1, False)
    client.subscribe("b", 1)
    client.simulate_subscribe_result("b", True)
    client.simulate_message("b", b"hello")
    assert client.published == [("a", b"1", 1, False)]
    assert client.subscriptions == [("b", 1)]
    assert rec.events == [("connect",), ("subscribed", "b", True), ("message", "b", b"hello")]


def test_fake_publish_and_subscribe_need_a_connection():
    client, _ = make()
    with pytest.raises(MqttError):
        client.publish("a", b"1", 1, False)
    with pytest.raises(MqttError):
        client.subscribe("b", 1)
    client.simulate_connect()
    with pytest.raises(MqttError):
        client.publish("a", "text", 1, False)  # type: ignore[arg-type]


def test_fake_connection_lost_and_failure():
    client, rec = make()
    client.simulate_connect()
    client.simulate_connection_lost()
    assert not client.connected
    client.simulate_failure("refused")
    assert rec.events[1:] == [("disconnect", False), ("failure", "refused")]
    with pytest.raises(MqttError):
        client.publish("a", b"1", 1, False)


def test_fake_clean_disconnect():
    client, rec = make()
    client.simulate_connect()
    client.disconnect()
    assert client.disconnected_cleanly
    assert not client.connected
    assert rec.events[-1] == ("disconnect", True)


def test_fake_wait_for_publishes():
    client, _ = make()
    assert client.wait_for_publishes(1.5) is True
    client.wait_result = False
    assert client.wait_for_publishes(2.0) is False
    assert client.wait_calls == [1.5, 2.0]


def test_fake_drop_acts_like_a_lost_connection():
    client, rec = make()
    client.simulate_connect()
    client.drop()
    assert client.drop_calls == 1
    assert not client.connected
    assert not client.disconnected_cleanly
    assert rec.events[-1] == ("disconnect", False)
