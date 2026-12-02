"""The MQTT link of one device: will, subscription, publishing and incoming commands.

Everything that happens on the connection is reported through one event queue.
The queue is given by the caller and can be shared by many links, so one runner
can wait on a single queue for all devices.
"""

import json
import logging
import queue
import threading
from dataclasses import dataclass

from laundry_sim.contracts import Channel, topic
from laundry_sim.messages import Message
from laundry_sim.mqtt.client import ClientHandlers, MqttClient, MqttError
from laundry_sim.mqtt.settings import BrokerSettings

LOGGER = logging.getLogger("laundry_sim.mqtt")

MAX_INCOMING_BYTES = 64 * 1024
COMMAND_QOS = 1


@dataclass(frozen=True, slots=True)
class Connected:
    """Connected (also after a reconnect) and subscribed to the command topic."""

    device_id: str


@dataclass(frozen=True, slots=True)
class Disconnected:
    """The connection ended. `expected` is True after our own clean disconnect."""

    device_id: str
    expected: bool


@dataclass(frozen=True, slots=True)
class CommandReceived:
    """A message on the command topic that parsed as JSON. Any JSON type is passed on."""

    device_id: str
    payload: object


@dataclass(frozen=True, slots=True)
class SubscriptionResult:
    device_id: str
    topic: str
    granted: bool


@dataclass(frozen=True, slots=True)
class ConnectFailed:
    device_id: str
    reason: str


LinkEvent = Connected | Disconnected | CommandReceived | SubscriptionResult | ConnectFailed


def encode_payload(payload: dict) -> bytes:
    """Compact, key-sorted, ASCII-only JSON as bytes."""
    return json.dumps(payload, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode(
        "ascii"
    )


class MqttDeviceLink:
    """Connects one device to the broker and turns broker traffic into events."""

    def __init__(
        self,
        client: MqttClient,
        device_id: str,
        location_id: str,
        will: Message,
        broker: BrokerSettings,
        events: "queue.Queue[LinkEvent]",
    ) -> None:
        self._client = client
        self._device_id = device_id
        self._will = will
        self._broker = broker
        self._events = events
        self._own_prefix = f"v1/{location_id}/{device_id}/"
        self._command_topic = topic(location_id, device_id, Channel.CMD)
        self._dropped = 0
        self._lock = threading.Lock()

    @property
    def connected(self) -> bool:
        return self._client.connected

    @property
    def dropped_messages(self) -> int:
        """Incoming messages that were ignored (wrong topic, too large, not JSON)."""
        with self._lock:
            return self._dropped

    @property
    def command_topic(self) -> str:
        return self._command_topic

    def start(self) -> None:
        """Register the last will and start connecting. Does not block."""
        self._client.set_handlers(
            ClientHandlers(
                on_connect=self._on_connect,
                on_disconnect=self._on_disconnect,
                on_message=self._on_message,
                on_subscribed=self._on_subscribed,
                on_failure=self._on_failure,
            )
        )
        self._client.set_will(
            self._will.topic,
            encode_payload(self._will.payload),
            self._will.qos,
            self._will.retain,
        )
        self._client.connect(self._broker.host, self._broker.port)

    def publish(self, message: Message) -> None:
        """Publish a message of this device with the QoS and retain flag it carries."""
        if not message.topic.startswith(self._own_prefix):
            raise ValueError(f"topic is not of device {self._device_id}: {message.topic!r}")
        self._client.publish(
            message.topic, encode_payload(message.payload), message.qos, message.retain
        )

    def close(self, timeout_sec: float = 5.0) -> None:
        """Wait for outstanding publishes, then disconnect cleanly (no will is sent)."""
        try:
            delivered = self._client.wait_for_publishes(timeout_sec)
        except MqttError as exc:
            LOGGER.warning("could not wait for publishes of %s: %s", self._device_id, exc)
            delivered = True
        if not delivered:
            LOGGER.warning(
                "some messages of %s were not acknowledged within %s s",
                self._device_id,
                timeout_sec,
            )
        self._client.disconnect()

    # Handlers: called from the network thread, they never block.

    def _on_connect(self) -> None:
        # Subscribe first, so no command is missed once the runner sees Connected.
        try:
            self._client.subscribe(self._command_topic, COMMAND_QOS)
        except MqttError as exc:
            LOGGER.warning("subscribe failed for %s: %s", self._device_id, exc)
            self._events.put(ConnectFailed(self._device_id, f"subscribe failed: {exc}"))
            return
        self._events.put(Connected(self._device_id))

    def _on_disconnect(self, expected: bool) -> None:
        self._events.put(Disconnected(self._device_id, expected))

    def _on_subscribed(self, subscribed_topic: str, granted: bool) -> None:
        self._events.put(SubscriptionResult(self._device_id, subscribed_topic, granted))

    def _on_failure(self, reason: str) -> None:
        LOGGER.warning("connection of %s failed: %s", self._device_id, reason)
        self._events.put(ConnectFailed(self._device_id, reason))

    def _on_message(self, message_topic: str, payload: bytes) -> None:
        if message_topic != self._command_topic:
            self._drop("unexpected topic", payload)
            return
        if len(payload) > MAX_INCOMING_BYTES:
            self._drop("payload too large", payload)
            return
        try:
            value = json.loads(payload.decode("utf-8"))
        except UnicodeDecodeError:
            self._drop("not valid UTF-8", payload)
            return
        except (ValueError, RecursionError):
            self._drop("not valid JSON", payload)
            return
        self._events.put(CommandReceived(self._device_id, value))

    def _drop(self, reason: str, payload: bytes) -> None:
        with self._lock:
            self._dropped += 1
        LOGGER.warning(
            "dropped incoming message for %s: %s (%d bytes)", self._device_id, reason, len(payload)
        )
