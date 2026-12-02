"""A simulated device: a Machine plus the contract messages around it.

The Device turns time, physical inputs and commands into valid messages and
returns them. It does not send anything. Time comes from the injected clock
and randomness from the injected Random, so a run can be repeated exactly.
"""

import random
import re
import uuid
from collections import OrderedDict
from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import Any

from laundry_sim import __version__
from laundry_sim.clock import Clock
from laundry_sim.contracts import Channel, ContractError, Contracts, format_ts, topic
from laundry_sim.machine import Kind, Machine, Outcome, Phase, Reason
from laundry_sim.messages import DELIVERY, Message

DEDUPE_SIZE = 50
MAX_SUBSTEP_SEC = 1.0
_UUID_RE = re.compile(
    r"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$"
)


@dataclass(frozen=True, slots=True)
class _Display:
    text: str
    until: datetime | None  # None: stays until a start, stop or lock
    cleared_by_action: bool


def _parse_ts(value: str) -> datetime:
    return datetime.fromisoformat(value.upper())


class Device:
    """One simulated washer or dryer as seen from the broker."""

    def __init__(
        self,
        device_id: str,
        location_id: str,
        kind: Kind,
        clock: Clock,
        rng: random.Random,
        contracts: Contracts,
        speed: float = 1.0,
        firmware: str | None = None,
        idle_report_sec: float = 60,
        running_report_sec: float = 10,
        finished_door_open_sec: float = 30.0,
    ) -> None:
        if speed <= 0:
            raise ValueError("speed must be greater than 0")
        if idle_report_sec <= 0 or running_report_sec <= 0:
            raise ValueError("report intervals must be greater than 0")
        topic(location_id, device_id, Channel.STATUS)  # fail early on bad ids
        if firmware is None:
            firmware = f"laundry-sim {__version__}"
        if len(firmware) > 32:
            raise ValueError("firmware must be at most 32 characters")

        self.device_id = device_id
        self.location_id = location_id
        self.kind = Kind(kind)
        self.firmware = firmware
        self.speed = speed
        self.dropped_commands = 0
        self._clock = clock
        self._rng = rng
        self._contracts = contracts
        self.boot_id = str(uuid.UUID(int=rng.getrandbits(128), version=4))
        self._machine = Machine(
            self.kind, random.Random(rng.getrandbits(64)), finished_door_open_sec
        )
        self._idle_sec = idle_report_sec
        self._running_sec = running_report_sec
        self._seq = 0
        self._connected = False
        self._last_poll = clock.now()
        self._next_report_at = self._last_poll + timedelta(seconds=idle_report_sec)
        self._display: _Display | None = None
        self._acked: OrderedDict[str, tuple[str, Reason | None]] = OrderedDict()

    # State

    @property
    def connected(self) -> bool:
        return self._connected

    @property
    def next_report_at(self) -> datetime:
        """When the next interval telemetry is due (wall-clock)."""
        return self._next_report_at

    @property
    def display(self) -> str | None:
        """What the device screen shows right now, if anything."""
        shown = self._display
        if shown is None:
            return None
        if shown.until is not None and self._clock.now() >= shown.until:
            return None
        return shown.text

    # Connection

    def connect(self) -> list[Message]:
        """First connection or reconnect: status online, then telemetry at once."""
        out = self._catch_up()
        status = {
            "state": "online",
            "deviceId": self.device_id,
            "bootId": self.boot_id,
            "firmware": self.firmware,
        }
        out.append(self._message(Channel.STATUS, status))
        out.append(self._telemetry())
        self._connected = True
        return out

    def disconnect(self) -> None:
        """The connection was lost. Emits nothing.

        Call poll() first if time since the last poll should still count as online.
        """
        self._connected = False

    def shutdown(self) -> list[Message]:
        """Clean stop: status offline, then disconnected."""
        if not self._connected:
            return []
        out = self._catch_up()
        out.append(self._message(Channel.STATUS, {"state": "offline", "deviceId": self.device_id}))
        self._connected = False
        return out

    def last_will(self) -> Message:
        """The retained offline status the broker publishes if the link drops."""
        return self._message(Channel.STATUS, {"state": "offline"}, stamp=False)

    # Time

    def poll(self) -> list[Message]:
        """Catch up with the clock: advance the machine and send what is due."""
        return self._catch_up()

    # Commands

    def handle_command(self, payload: object) -> list[Message]:
        """Process a command payload: ack it, run it, and report the new state."""
        out = self._catch_up()
        if not self._connected:
            return out
        command_id = self._command_id(payload)
        if command_id is None:
            self.dropped_commands += 1
            return out

        cached = self._acked.get(command_id)
        if cached is not None:
            out.append(self._ack(command_id, *cached))
            return out

        assert isinstance(payload, dict)
        outcome = self._decide(payload)
        out.append(self._ack(command_id, outcome.status, outcome.reason))
        self._acked[command_id] = (outcome.status, outcome.reason)
        while len(self._acked) > DEDUPE_SIZE:
            self._acked.popitem(last=False)
        if outcome.status == "ok":
            out.append(self._telemetry())
        return out

    # Physical inputs

    def press_button(self) -> list[Message]:
        """The resident presses the button on the machine."""
        out = self._catch_up()
        if not self._connected:
            return out
        event_id = str(uuid.UUID(int=self._rng.getrandbits(128), version=4))
        payload = {
            "schemaVersion": 1,
            "deviceId": self.device_id,
            "bootId": self.boot_id,
            "eventId": event_id,
            "type": "buttonPressed",
        }
        out.append(self._message(Channel.EVENT, payload))
        return out

    def open_door(self) -> list[Message]:
        out = self._catch_up()
        old = self._machine.phase
        self._machine.open_door()
        return out + self._after_input(old)

    def close_door(self) -> list[Message]:
        out = self._catch_up()
        old = self._machine.phase
        self._machine.close_door()
        return out + self._after_input(old)

    def inject_fault(self, code: str) -> list[Message]:
        out = self._catch_up()
        old = self._machine.phase
        self._machine.inject_fault(code)
        return out + self._after_input(old)

    def clear_fault(self) -> list[Message]:
        out = self._catch_up()
        old = self._machine.phase
        self._machine.clear_fault()
        return out + self._after_input(old)

    # Internals: messages

    def _message(self, channel: Channel, payload: dict[str, Any], *, stamp: bool = True) -> Message:
        """The one place that builds, stamps and validates every outgoing message."""
        if stamp:
            payload["ts"] = format_ts(self._clock.now())
        self._contracts.validate(channel, payload)
        qos, retain = DELIVERY[channel]
        return Message(
            channel, topic(self.location_id, self.device_id, channel), payload, qos, retain
        )

    def _telemetry(self) -> Message:
        payload = {
            "schemaVersion": 1,
            "deviceId": self.device_id,
            "bootId": self.boot_id,
            "seq": self._seq,
            "kind": self.kind.value,
            "metrics": self._machine.metrics(),
        }
        message = self._message(Channel.TELEMETRY, payload)
        self._seq += 1
        interval = self._running_sec if self._machine.phase is Phase.RUNNING else self._idle_sec
        self._next_report_at = self._clock.now() + timedelta(seconds=interval)
        return message

    def _ack(self, command_id: str, status: str, reason: Reason | None) -> Message:
        payload: dict[str, Any] = {
            "schemaVersion": 1,
            "deviceId": self.device_id,
            "commandId": command_id,
            "status": status,
        }
        if reason is not None:
            payload["reason"] = reason.value
        return self._message(Channel.CMD_ACK, payload)

    def _after_input(self, old_phase: Phase) -> list[Message]:
        """Immediate telemetry when a physical input changed the phase."""
        if self._connected and self._machine.phase is not old_phase:
            return [self._telemetry()]
        return []

    # Internals: time

    def _catch_up(self) -> list[Message]:
        """Advance the machine by the wall time since the last call, times speed."""
        now = self._clock.now()
        wall = max(0.0, (now - self._last_poll).total_seconds())
        self._last_poll = now
        out: list[Message] = []
        left = wall * self.speed
        while left > 1e-9:
            if self._machine.phase in (Phase.IDLE, Phase.FAULT):
                self._machine.advance(left)  # no phase change is possible
                break
            step = min(MAX_SUBSTEP_SEC, left)
            left -= step
            if self._machine.advance(step) and self._connected:
                out.append(self._telemetry())
        if self._connected and now >= self._next_report_at:
            out.append(self._telemetry())
        return out

    # Internals: commands

    @staticmethod
    def _command_id(payload: object) -> str | None:
        if not isinstance(payload, dict):
            return None
        value = payload.get("commandId")
        if isinstance(value, str) and _UUID_RE.fullmatch(value):
            return value
        return None

    def _decide(self, payload: dict[str, Any]) -> Outcome:
        try:
            self._contracts.validate(Channel.CMD, payload)
        except ContractError:
            return Outcome("rejected", Reason.INVALID)
        if _parse_ts(payload["expiresAt"]) <= self._clock.now():
            return Outcome("rejected", Reason.EXPIRED)
        return self._execute(payload["command"], payload.get("params", {}))

    def _execute(self, command: str, params: dict[str, Any]) -> Outcome:
        now = self._clock.now()
        outcome = Outcome("ok")
        match command:
            case "unlock":
                outcome = self._machine.unlock()
                if outcome.status == "ok":
                    self._display = _Display(params["displayName"], None, True)
            case "lock":
                outcome = self._machine.lock()
                self._clear_action_display(outcome)
            case "start":
                outcome = self._machine.start(params["programId"], params["minutes"])
                self._clear_action_display(outcome)
            case "stop":
                outcome = self._machine.stop()
                self._clear_action_display(outcome)
            case "setReportInterval":
                self._idle_sec = params["idleSec"]
                self._running_sec = params["runningSec"]
            case "showCode":
                until = _parse_ts(params["validUntil"])
                if until > now:
                    self._display = _Display(params["code"], until, False)
            case "showMessage":
                until = now + timedelta(seconds=params["seconds"])
                self._display = _Display(params["text"], until, False)
        return outcome

    def _clear_action_display(self, outcome: Outcome) -> None:
        if outcome.status == "ok" and self._display is not None and self._display.cleared_by_action:
            self._display = None
