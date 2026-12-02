"""An in-memory MqttClient for tests. It plays both sides: client and broker."""

from laundry_sim.mqtt.client import ClientHandlers, MqttError


class FakeMqttClient:
    """Records every call and lets a test play what the broker does."""

    def __init__(self) -> None:
        self._connected = False
        self._handlers = ClientHandlers()
        self.will: tuple[str, bytes, int, bool] | None = None
        self.connect_calls: list[tuple[str, int]] = []
        self.published: list[tuple[str, bytes, int, bool]] = []
        self.subscriptions: list[tuple[str, int]] = []
        self.disconnected_cleanly = False
        self.wait_result = True  # what wait_for_publishes returns
        self.wait_calls: list[float] = []
        self.drop_calls = 0

    @property
    def connected(self) -> bool:
        return self._connected

    def set_handlers(self, handlers: ClientHandlers) -> None:
        self._handlers = handlers

    def set_will(self, topic: str, payload: bytes, qos: int, retain: bool) -> None:
        self.will = (topic, payload, qos, retain)

    def connect(self, host: str, port: int) -> None:
        self.connect_calls.append((host, port))

    def publish(self, topic: str, payload: bytes, qos: int, retain: bool) -> None:
        if not isinstance(payload, bytes):
            raise MqttError("payload must be bytes")
        if not self._connected:
            raise MqttError("not connected")
        self.published.append((topic, payload, qos, retain))

    def subscribe(self, topic: str, qos: int) -> None:
        if not self._connected:
            raise MqttError("not connected")
        self.subscriptions.append((topic, qos))

    def wait_for_publishes(self, timeout_sec: float) -> bool:
        self.wait_calls.append(timeout_sec)
        return self.wait_result

    def drop(self) -> None:
        self.drop_calls += 1
        self.simulate_connection_lost()

    def disconnect(self) -> None:
        was_connected = self._connected
        self._connected = False
        self.disconnected_cleanly = True
        if was_connected:
            self._handlers.on_disconnect(True)

    # The broker side

    def simulate_connect(self) -> None:
        self._connected = True
        self._handlers.on_connect()

    def simulate_message(self, topic: str, payload: bytes) -> None:
        self._handlers.on_message(topic, payload)

    def simulate_connection_lost(self) -> None:
        self._connected = False
        self._handlers.on_disconnect(False)

    def simulate_subscribe_result(self, topic: str, granted: bool) -> None:
        self._handlers.on_subscribed(topic, granted)

    def simulate_failure(self, reason: str) -> None:
        self._handlers.on_failure(reason)
