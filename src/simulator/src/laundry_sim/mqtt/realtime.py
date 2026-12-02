"""Real-time runner: Devices on MQTT links, driven by one single-threaded loop.

Only the main thread touches the Devices. The links put what happens on the
connection into one shared queue, and the loop reads it, hands events to the
right Device and publishes what the Devices return. A scenario is optional.

Scenario times are wall-clock seconds from the moment every Device has
connected once, like the virtual-time runner. Connection steps (`connect`,
`shutdown`) are skipped: the links manage the connection. A `disconnect` step
drops the connection without a DISCONNECT, so the broker sends the last will;
the client then reconnects by its own backoff, so the offline time is not
exactly the number in the scenario.
"""

import logging
import queue
import random
import threading
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from datetime import datetime

from laundry_sim.clock import Clock
from laundry_sim.device import Device
from laundry_sim.messages import Message
from laundry_sim.mqtt.client import MqttClient, MqttError
from laundry_sim.mqtt.link import (
    CommandReceived,
    Connected,
    ConnectFailed,
    Disconnected,
    LinkEvent,
    MqttDeviceLink,
    SubscriptionResult,
)
from laundry_sim.mqtt.settings import BrokerSettings
from laundry_sim.runner import command_payload
from laundry_sim.scenarios import Scenario, Step

LOGGER = logging.getLogger("laundry_sim.mqtt")

MAX_TICK_SEC = 0.5
_EPSILON = 1e-9

ENDED_SCENARIO = "scenario_end"
ENDED_STOPPED = "stopped"
ENDED_CONNECT_TIMEOUT = "connect_timeout"
ENDED_SUBSCRIPTION_REFUSED = "subscription_refused"


class _Wake:
    """Marker put into the queue by request_stop to end a blocking wait."""


_WAKE = _Wake()

WaitFn = Callable[["queue.Queue[LinkEvent | _Wake]", float], "LinkEvent | _Wake | None"]


def wait_on_queue(events: "queue.Queue[LinkEvent | _Wake]", timeout_sec: float):
    """Wait for an event for at most the timeout. A queued event returns at once."""
    try:
        return events.get(timeout=max(0.0, timeout_sec))
    except queue.Empty:
        return None


@dataclass(frozen=True, slots=True)
class RunResult:
    """What happened during a run."""

    ended_by: str
    messages_published: int
    commands_received: int
    reconnects: int
    publish_errors: int
    dropped_messages: int
    connect_failures: int


class RealtimeRunner:
    """Runs a fleet of Devices against a broker until the scenario ends or a stop is requested."""

    def __init__(
        self,
        client_factory: Callable[[str], MqttClient],
        devices: Sequence[Device],
        broker: BrokerSettings,
        clock: Clock,
        rng: random.Random,
        scenario: Scenario | None = None,
        apply_scripted_commands: bool = True,
        connect_timeout_sec: float = 30.0,
        shutdown_timeout_sec: float = 5.0,
        wait: WaitFn = wait_on_queue,
    ) -> None:
        self.events: queue.Queue[LinkEvent | _Wake] = queue.Queue()
        self._devices = {device.device_id: device for device in devices}
        self._order = [device.device_id for device in devices]
        self._broker = broker
        self._clock = clock
        self._rng = rng
        self._scenario = scenario
        self._apply_commands = apply_scripted_commands
        self._connect_timeout = connect_timeout_sec
        self._shutdown_timeout = shutdown_timeout_sec
        self._wait = wait
        self._stop = threading.Event()
        self._clients: dict[str, MqttClient] = {}
        self._links: dict[str, MqttDeviceLink] = {}
        for device_id in self._order:
            client = client_factory(device_id)
            device = self._devices[device_id]
            self._clients[device_id] = client
            self._links[device_id] = MqttDeviceLink(
                client, device_id, device.location_id, device.last_will(), broker, self.events
            )
        self._connected_once: set[str] = set()
        self._scenario_start: datetime | None = None
        self._next_step = 0
        self._published = 0
        self._commands = 0
        self._reconnects = 0
        self._publish_errors = 0
        self._connect_failures = 0

    def request_stop(self) -> None:
        """Ask the run to end. Safe to call from a signal handler or another thread."""
        self._stop.set()
        self.events.put(_WAKE)

    def run(self) -> RunResult:
        """Run until the scenario ends or a stop is requested, then shut down cleanly."""
        name = self._scenario.name if self._scenario is not None else "none"
        LOGGER.info("run started: %d devices, scenario %s", len(self._devices), name)
        for link in self._links.values():
            link.start()
        try:
            ended_by = self._loop()
            if ended_by == ENDED_STOPPED:
                LOGGER.info("stop requested")
        finally:
            self._shutdown()
        LOGGER.info("run ended: %s", ended_by)
        return RunResult(
            ended_by,
            self._published,
            self._commands,
            self._reconnects,
            self._publish_errors,
            sum(link.dropped_messages for link in self._links.values()),
            self._connect_failures,
        )

    # The loop

    def _loop(self) -> str:
        started = self._clock.now()
        while True:
            if self._stop.is_set():
                return ENDED_STOPPED
            now = self._clock.now()
            if self._connect_timed_out(started, now):
                return ENDED_CONNECT_TIMEOUT
            event = self._wait(self.events, self._wait_timeout(started, now))
            ended = self._handle(event)
            if ended is not None:
                return ended
            if self._stop.is_set():
                return ENDED_STOPPED
            self._poll_devices()
            self._run_due_steps()
            if self._scenario_over():
                return ENDED_SCENARIO

    def _all_connected_once(self) -> bool:
        return len(self._connected_once) == len(self._devices)

    def _connect_timed_out(self, started: datetime, now: datetime) -> bool:
        if self._all_connected_once():
            return False
        return (now - started).total_seconds() >= self._connect_timeout

    def _scenario_time(self) -> float | None:
        if self._scenario is None or self._scenario_start is None:
            return None
        return (self._clock.now() - self._scenario_start).total_seconds()

    def _scenario_over(self) -> bool:
        t = self._scenario_time()
        return t is not None and t >= self._scenario.duration - _EPSILON

    def _wait_timeout(self, started: datetime, now: datetime) -> float:
        """Seconds until the next thing is due: a report, a step, the end, or the max tick."""
        candidates = [MAX_TICK_SEC]
        for device in self._devices.values():
            if device.connected:
                candidates.append((device.next_report_at - now).total_seconds())
        t = self._scenario_time()
        if t is not None:
            if self._next_step < len(self._scenario.steps):
                candidates.append(self._scenario.steps[self._next_step].at - t)
            candidates.append(self._scenario.duration - t)
        if not self._all_connected_once():
            candidates.append(self._connect_timeout - (now - started).total_seconds())
        return max(0.0, min(candidates))

    # Events

    def _handle(self, event: "LinkEvent | _Wake | None") -> str | None:
        if event is None or isinstance(event, _Wake):
            return None
        device = self._devices.get(event.device_id)
        if device is None:
            LOGGER.warning("event for unknown device %r ignored", event.device_id)
            return None
        match event:
            case Connected():
                self._on_connected(device)
            case Disconnected(expected=False):
                # The connection is already gone: go offline first, then catch up. An
                # offline poll moves the machine but emits nothing and uses no seq.
                device.disconnect()
                device.poll()
                LOGGER.info("%s lost the connection", device.device_id)
            case Disconnected():
                pass
            case CommandReceived(payload=payload):
                self._commands += 1
                self._publish(device, device.handle_command(payload))
            case SubscriptionResult(topic=topic, granted=False):
                LOGGER.error("subscription to %s was refused for %s", topic, device.device_id)
                return ENDED_SUBSCRIPTION_REFUSED
            case SubscriptionResult():
                pass
            case ConnectFailed(reason=reason):
                self._connect_failures += 1
                LOGGER.warning("%s could not connect: %s", device.device_id, reason)
        return None

    def _on_connected(self, device: Device) -> None:
        if device.device_id in self._connected_once:
            self._reconnects += 1
            LOGGER.info("%s reconnected (%d reconnects so far)", device.device_id, self._reconnects)
        else:
            LOGGER.info("%s connected", device.device_id)
        self._connected_once.add(device.device_id)
        self._publish(device, device.connect())
        starting = self._scenario is not None and self._scenario_start is None
        if starting and self._all_connected_once():
            self._scenario_start = self._clock.now()
            LOGGER.info("scenario %s started: all devices connected", self._scenario.name)

    # Time

    def _poll_devices(self) -> None:
        for device_id in self._order:
            device = self._devices[device_id]
            self._publish(device, device.poll())  # offline devices return nothing

    def _run_due_steps(self) -> None:
        t = self._scenario_time()
        if t is None:
            return
        steps = self._scenario.steps
        due = []
        while self._next_step < len(steps) and steps[self._next_step].at <= t + _EPSILON:
            due.append(steps[self._next_step])
            self._next_step += 1
        for device_id in self._order:
            for step in due:
                self._run_step(step, self._devices[device_id])

    def _run_step(self, step: Step, device: Device) -> None:
        match step.do:
            case "connect" | "shutdown":
                LOGGER.debug("step %r skipped: the link manages the connection", step.do)
            case "disconnect":
                self._publish(device, device.poll())
                self._clients[device.device_id].drop()
            case "button":
                self._publish(device, device.press_button())
            case "open_door":
                self._publish(device, device.open_door())
            case "close_door":
                self._publish(device, device.close_door())
            case "fault":
                assert step.code is not None
                self._publish(device, device.inject_fault(step.code))
            case "clear_fault":
                self._publish(device, device.clear_fault())
            case "command":
                if self._apply_commands:
                    payload = command_payload(step, self._clock, self._rng)
                    self._publish(device, device.handle_command(payload))

    # Output

    def _publish(self, device: Device, messages: list[Message]) -> None:
        link = self._links[device.device_id]
        for message in messages:
            try:
                link.publish(message)
            except MqttError as exc:
                self._publish_errors += 1
                LOGGER.warning("publish failed for %s: %s", device.device_id, exc)
            else:
                self._published += 1

    def _shutdown(self) -> None:
        """Tell the broker we are going, then close every link. One failure stops no other."""
        for device_id in self._order:
            device = self._devices[device_id]
            link = self._links[device_id]
            try:
                if device.connected:
                    self._publish(device, device.shutdown())
                link.close(self._shutdown_timeout)
            except Exception:
                LOGGER.exception("error while shutting down %s", device_id)
