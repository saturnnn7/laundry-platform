"""MqttClient on paho-mqtt 2.x (MQTT 3.1.1, clean session)."""

import logging
import ssl
import threading
import time
from collections.abc import Callable
from typing import Any

import paho.mqtt.client as mqtt

from laundry_sim.mqtt.client import ClientConfig, ClientHandlers, MqttError

LOGGER = logging.getLogger("laundry_sim.mqtt")


class PahoClient:
    """Connects with the given TLS context and reports events through the handlers.

    The TLS context is passed to paho only through tls_set_context. This class
    never calls tls_set or tls_insecure_set and never changes verification
    settings, so the checks of the context stay as they were built.
    """

    def __init__(
        self,
        client_id: str,
        ssl_context: ssl.SSLContext,
        config: ClientConfig | None = None,
    ) -> None:
        self._config = config if config is not None else ClientConfig()
        self._handlers = ClientHandlers()
        self._lock = threading.Lock()
        self._connected = False
        self._expected_disconnect = False
        self._pending_subscriptions: dict[int, str] = {}
        self._unacknowledged: list[Any] = []  # MQTTMessageInfo of publishes not yet acknowledged
        self._client = mqtt.Client(
            callback_api_version=mqtt.CallbackAPIVersion.VERSION2,
            client_id=client_id,
            clean_session=True,
            protocol=mqtt.MQTTv311,
        )
        self._client.tls_set_context(ssl_context)
        self._client.on_connect = self._on_connect
        self._client.on_connect_fail = self._on_connect_fail
        self._client.on_disconnect = self._on_disconnect
        self._client.on_message = self._on_message
        self._client.on_subscribe = self._on_subscribe

    @property
    def connected(self) -> bool:
        with self._lock:
            return self._connected

    def set_handlers(self, handlers: ClientHandlers) -> None:
        self._handlers = handlers

    def set_will(self, topic: str, payload: bytes, qos: int, retain: bool) -> None:
        self._client.will_set(topic, payload, qos, retain)

    def connect(self, host: str, port: int) -> None:
        """Start the network thread. It connects, and reconnects with backoff."""
        self._expected_disconnect = False
        self._client.reconnect_delay_set(
            self._config.reconnect_min_sec, self._config.reconnect_max_sec
        )
        self._client.connect_async(host, port, self._config.keepalive_sec)
        self._client.loop_start()

    def publish(self, topic: str, payload: bytes, qos: int, retain: bool) -> None:
        if not isinstance(payload, bytes):
            raise MqttError("payload must be bytes")
        if not self.connected:
            raise MqttError("not connected")
        info = self._client.publish(topic, payload, qos, retain)
        if info.rc != mqtt.MQTT_ERR_SUCCESS:
            raise MqttError(f"publish failed with code {info.rc}")
        with self._lock:
            self._unacknowledged = [i for i in self._unacknowledged if not i.is_published()]
            self._unacknowledged.append(info)

    def wait_for_publishes(self, timeout_sec: float) -> bool:
        """Wait until the broker has acknowledged every publish made so far."""
        deadline = time.monotonic() + timeout_sec
        with self._lock:
            pending = list(self._unacknowledged)
        done = True
        for info in pending:
            try:
                info.wait_for_publish(max(0.0, deadline - time.monotonic()))
                done = done and info.is_published()
            except (ValueError, RuntimeError):
                done = False
        with self._lock:
            self._unacknowledged = [i for i in self._unacknowledged if not i.is_published()]
        return done

    def subscribe(self, topic: str, qos: int) -> None:
        if not self.connected:
            raise MqttError("not connected")
        with self._lock:
            result, mid = self._client.subscribe(topic, qos)
            if result != mqtt.MQTT_ERR_SUCCESS:
                raise MqttError(f"subscribe failed with code {result}")
            self._pending_subscriptions[mid] = topic

    def drop(self) -> None:
        """Close the socket without DISCONNECT. The network thread keeps running and reconnects."""
        sock = self._client.socket()
        if sock is not None:
            sock.close()

    def disconnect(self) -> None:
        """Send a clean DISCONNECT, then stop the network thread."""
        self._expected_disconnect = True
        self._client.disconnect()
        self._client.loop_stop()
        with self._lock:
            self._connected = False

    # paho callbacks (VERSION2 signatures), run on the network thread

    def _on_connect(
        self, _client: Any, _userdata: Any, _flags: Any, reason_code: Any, _props: Any
    ) -> None:
        if reason_code.is_failure:
            self._call(self._handlers.on_failure, f"connection refused: {reason_code}")
            return
        with self._lock:
            self._connected = True
        self._call(self._handlers.on_connect)

    def _on_connect_fail(self, _client: Any, _userdata: Any) -> None:
        reason = "connection attempt failed (broker unreachable or TLS handshake failed)"
        LOGGER.warning(reason)
        self._call(self._handlers.on_failure, reason)

    def _on_disconnect(
        self, _client: Any, _userdata: Any, _flags: Any, _reason_code: Any, _props: Any
    ) -> None:
        with self._lock:
            self._connected = False
        self._call(self._handlers.on_disconnect, self._expected_disconnect)

    def _on_message(self, _client: Any, _userdata: Any, message: Any) -> None:
        self._call(self._handlers.on_message, message.topic, bytes(message.payload))

    def _on_subscribe(
        self, _client: Any, _userdata: Any, mid: int, reason_codes: Any, _props: Any
    ) -> None:
        with self._lock:
            topic = self._pending_subscriptions.pop(mid, None)
        if topic is None:
            LOGGER.warning("subscribe answer for an unknown message id %s", mid)
            return
        granted = not any(code.is_failure for code in reason_codes)
        self._call(self._handlers.on_subscribed, topic, granted)

    @staticmethod
    def _call(handler: Callable[..., None], *args: Any) -> None:
        """Run a handler. Its errors are logged and never reach the paho thread."""
        try:
            handler(*args)
        except Exception:
            LOGGER.exception("error in an MQTT handler")
