"""Helpers for the integration tests: a probe client and a device run in a thread."""

import contextlib
import json
import queue
import random
import secrets
import ssl
import threading
import time
from collections.abc import Callable
from dataclasses import dataclass

from laundry_sim.clock import SystemClock
from laundry_sim.contracts import Channel, Contracts
from laundry_sim.fleet import build_fleet
from laundry_sim.machine import Kind
from laundry_sim.mqtt.client import ClientHandlers, MqttClient
from laundry_sim.mqtt.paho_client import PahoClient
from laundry_sim.mqtt.realtime import RealtimeRunner, RunResult
from laundry_sim.mqtt.settings import BrokerSettings, DeviceCerts
from laundry_sim.mqtt.tls import build_ssl_context

LOCATION = "0f1e2d3c-4b5a-4968-8777-665544332211"
WAIT_SEC = 10.0


@dataclass(frozen=True)
class Seen:
    """A message the probe received."""

    topic: str
    payload: object

    @property
    def channel(self) -> str:
        return self.topic.split("/", 3)[3]

    @property
    def device_id(self) -> str:
        return self.topic.split("/")[2]


class Probe:
    """A client with the backend certificate that records what the devices publish."""

    def __init__(self, settings: BrokerSettings) -> None:
        certs = DeviceCerts.for_device(settings.cert_dir, "backend")
        # A unique client id: the real backend uses the name "backend" and must not be kicked.
        self.client: MqttClient = PahoClient(
            client_id=f"probe-{secrets.token_hex(6)}",
            ssl_context=build_ssl_context(certs),
        )
        self.seen: list[Seen] = []
        self._inbox: queue.Queue[Seen] = queue.Queue()
        self._events: queue.Queue[tuple[str, object]] = queue.Queue()
        self._topics = [f"v1/{LOCATION}/+/{c}" for c in ("telemetry", "event", "status", "cmd/ack")]
        self.client.set_handlers(
            ClientHandlers(
                on_connect=self._on_connect,
                on_message=self._on_message,
                on_subscribed=lambda topic, granted: self._events.put(("subscribed", granted)),
            )
        )
        self._settings = settings

    def _on_connect(self) -> None:
        for topic in self._topics:
            self.client.subscribe(topic, 1)

    def _on_message(self, topic: str, payload: bytes) -> None:
        try:
            value: object = json.loads(payload)
        except ValueError:
            value = None
        self._inbox.put(Seen(topic, value))

    def start(self) -> "Probe":
        self.client.connect(self._settings.host, self._settings.port)
        for _ in self._topics:
            kind, granted = self._next_event("probe subscription")
            assert kind == "subscribed" and granted, "the broker refused a probe subscription"
        return self

    def _next_event(self, what: str) -> tuple[str, object]:
        try:
            return self._events.get(timeout=WAIT_SEC)
        except queue.Empty:
            raise AssertionError(f"timed out waiting for {what}") from None

    def wait_for(
        self,
        predicate: Callable[[Seen], bool],
        what: str,
        since: int = 0,
        timeout: float = WAIT_SEC,
    ) -> Seen:
        """Wait for a message (received at index `since` or later) that matches."""
        deadline = time.monotonic() + timeout
        while True:
            self._drain()
            for item in self.seen[since:]:
                if predicate(item):
                    return item
            left = deadline - time.monotonic()
            if left <= 0:
                topics = [f"{s.device_id}/{s.channel}" for s in self.seen[since:]][-8:]
                raise AssertionError(
                    f"timed out after {timeout:g} s waiting for {what}; last: {topics}"
                )
            with contextlib.suppress(queue.Empty):
                self.seen.append(self._inbox.get(timeout=min(left, 0.2)))

    def expect_nothing(self, predicate: Callable[[Seen], bool], seconds: float) -> None:
        """Assert that no message matching the predicate arrives within the time."""
        end = time.monotonic() + seconds
        start = len(self.seen)
        while time.monotonic() < end:
            self._drain()
            time.sleep(0.05)
        self._drain()
        matched = [s for s in self.seen[start:] if predicate(s)]
        assert not matched, f"unexpected messages: {[s.topic for s in matched]}"

    def _drain(self) -> None:
        while True:
            try:
                self.seen.append(self._inbox.get_nowait())
            except queue.Empty:
                return

    def publish(self, topic: str, payload: dict) -> None:
        self.client.publish(topic, json.dumps(payload).encode(), 1, False)
        assert self.client.wait_for_publishes(WAIT_SEC), "probe publish was not acknowledged"

    def close(self) -> None:
        self.client.disconnect()


class DeviceRun:
    """One simulated device run by the real-time runner in a background thread."""

    def __init__(self, settings: BrokerSettings, contracts: Contracts) -> None:
        clock = SystemClock()
        # A fresh seed per run, so every run has its own bootId.
        seed = random.SystemRandom().getrandbits(32)
        fleet = build_fleet(1, Kind.WASHER, seed, LOCATION, clock, contracts, 1.0)
        self.device = fleet.devices[0]
        self.clients: dict[str, PahoClient] = {}

        def factory(device_id: str) -> MqttClient:
            certs = DeviceCerts.for_device(settings.cert_dir, device_id)
            client = PahoClient(device_id, build_ssl_context(certs))
            self.clients[device_id] = client
            return client

        self.runner = RealtimeRunner(
            client_factory=factory,
            devices=fleet.devices,
            broker=settings,
            clock=clock,
            rng=fleet.runner_rng,
            connect_timeout_sec=WAIT_SEC,
            shutdown_timeout_sec=5.0,
        )
        self.result: RunResult | None = None
        self.error: BaseException | None = None
        self._thread = threading.Thread(target=self._target, daemon=True)

    @property
    def boot_id(self) -> str:
        return self.device.boot_id

    def _target(self) -> None:
        try:
            self.result = self.runner.run()
        except BaseException as exc:  # reported to the test, never lost in the thread
            self.error = exc

    def start(self) -> "DeviceRun":
        self._thread.start()
        return self

    def stop(self) -> RunResult:
        self.runner.request_stop()
        self._thread.join(WAIT_SEC + 5)
        assert not self._thread.is_alive(), "the runner did not stop"
        assert self.error is None, f"the runner failed: {self.error!r}"
        assert self.result is not None
        return self.result


def tls_context_without_client_cert(ca_path) -> ssl.SSLContext:
    """A verifying context that presents no certificate."""
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.verify_mode = ssl.CERT_REQUIRED
    context.check_hostname = True
    context.minimum_version = ssl.TLSVersion.TLSv1_2
    context.load_verify_locations(cafile=str(ca_path))
    return context


def validate_seen(contracts: Contracts, items: list[Seen]) -> None:
    """Every device message of the current run must match its schema."""
    for item in items:
        if item.channel in {c.value for c in Channel} and isinstance(item.payload, dict):
            contracts.validate(Channel(item.channel), item.payload)
