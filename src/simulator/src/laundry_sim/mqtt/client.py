"""The MQTT client interface the simulator uses, and its small value types.

The device code depends only on this interface. paho_client.py implements it
on paho-mqtt, and fake.py is an in-memory version for tests.
"""

from collections.abc import Callable
from dataclasses import dataclass, field
from typing import Protocol

from laundry_sim.mqtt.settings import MqttConfigError


class MqttError(Exception):
    """An MQTT operation failed at run time."""


@dataclass(frozen=True, slots=True)
class ClientConfig:
    """Keep-alive and reconnect timing."""

    keepalive_sec: int = 30
    reconnect_min_sec: float = 1.0
    reconnect_max_sec: float = 30.0

    def __post_init__(self) -> None:
        if isinstance(self.keepalive_sec, bool) or not 5 <= self.keepalive_sec <= 600:
            raise MqttConfigError("keepalive must be between 5 and 600 seconds")
        if not self.reconnect_min_sec > 0:
            raise MqttConfigError("reconnect minimum must be above 0")
        if self.reconnect_max_sec < self.reconnect_min_sec:
            raise MqttConfigError("reconnect maximum must not be below the minimum")


def _noop(*_args: object) -> None:
    return None


@dataclass(slots=True)
class ClientHandlers:
    """Callbacks of a client. All default to doing nothing.

    They are called from the network thread, so they must return quickly and be
    thread-safe.

    - on_connect(): the broker accepted the connection.
    - on_disconnect(expected): the connection ended; expected is True when we
      asked for it.
    - on_message(topic, payload): a message arrived on a subscribed topic.
    - on_subscribed(topic, granted): the broker answered a subscription.
    - on_failure(reason): a connection attempt failed (refused by the broker,
      or a failed TLS handshake, for example).
    """

    on_connect: Callable[[], None] = field(default=_noop)
    on_disconnect: Callable[[bool], None] = field(default=_noop)
    on_message: Callable[[str, bytes], None] = field(default=_noop)
    on_subscribed: Callable[[str, bool], None] = field(default=_noop)
    on_failure: Callable[[str], None] = field(default=_noop)


class MqttClient(Protocol):
    """What the simulator needs from an MQTT connection."""

    @property
    def connected(self) -> bool: ...

    def set_handlers(self, handlers: ClientHandlers) -> None: ...

    def set_will(self, topic: str, payload: bytes, qos: int, retain: bool) -> None:
        """Message the broker publishes if the connection drops without a clean disconnect."""
        ...

    def connect(self, host: str, port: int) -> None:
        """Start connecting without blocking. Reconnects with backoff after a loss."""
        ...

    def publish(self, topic: str, payload: bytes, qos: int, retain: bool) -> None: ...

    def subscribe(self, topic: str, qos: int) -> None: ...

    def wait_for_publishes(self, timeout_sec: float) -> bool:
        """True when every publish so far was acknowledged by the broker within the timeout."""
        ...

    def drop(self) -> None:
        """Close the connection without DISCONNECT, so the broker sends the will.

        The client then reconnects by its normal backoff.
        """
        ...

    def disconnect(self) -> None:
        """Clean DISCONNECT and stop. The broker does not send the will after it."""
        ...
