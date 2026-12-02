"""Washer and dryer state machine, as pure logic.

It follows the device behavior rules of the MQTT contract. Time only moves
through advance(), in device seconds, and all randomness comes from the Random
object given by the caller, so a run can be repeated exactly.
"""

import math
import random
import re
from dataclasses import dataclass
from enum import StrEnum
from typing import Any

from laundry_sim import profiles

_FAULT_CODE_RE = re.compile(r"^[A-Z0-9_]{2,16}$")


class Kind(StrEnum):
    WASHER = "washer"
    DRYER = "dryer"


class Phase(StrEnum):
    IDLE = "idle"
    RUNNING = "running"
    FINISHED = "finished"
    FAULT = "fault"


class Step(StrEnum):
    FILL = "fill"
    WASH = "wash"
    RINSE = "rinse"
    SPIN = "spin"
    HEAT = "heat"
    DRY = "dry"
    COOL = "cool"


class Reason(StrEnum):
    """Ack reasons of the contract."""

    EXPIRED = "expired"
    BUSY = "busy"
    DOOR_OPEN = "door_open"
    FAULT = "fault"
    INVALID = "invalid"


@dataclass(frozen=True, slots=True)
class Outcome:
    """Result of a command-like call: status is "ok" or "rejected"."""

    status: str
    reason: Reason | None = None


@dataclass(frozen=True, slots=True)
class Transition:
    """A phase change that happened while time advanced."""

    old: Phase
    new: Phase


_OK = Outcome("ok")


def _rejected(reason: Reason) -> Outcome:
    return Outcome("rejected", reason)


class Machine:
    """One washer or dryer. Starts idle, door closed, unlocked."""

    def __init__(
        self, kind: Kind, rng: random.Random, finished_door_open_sec: float = 30.0
    ) -> None:
        self.kind = Kind(kind)
        self._rng = rng
        self._door_open_sec = finished_door_open_sec
        self._phase = Phase.IDLE
        self._door_closed = True
        self._locked = False
        self._program_id: str | None = None
        self._total_sec = 0.0
        self._elapsed_sec = 0.0
        self._finished_sec = 0.0
        self._fault_code: str | None = None
        # Context frozen when a fault starts: (step, program_id, remaining_sec).
        self._frozen: tuple[Step | None, str, int] | None = None
        self._noise = (0.0, 0.0, 0.0)
        self._resample()

    @property
    def phase(self) -> Phase:
        return self._phase

    @property
    def door_closed(self) -> bool:
        return self._door_closed

    @property
    def locked(self) -> bool:
        return self._locked

    # Commands

    def unlock(self) -> Outcome:
        """Unlock the door. Not allowed while a cycle runs."""
        if self._phase is Phase.RUNNING:
            return _rejected(Reason.BUSY)
        self._locked = False
        self._resample()
        return _OK

    def lock(self) -> Outcome:
        """Lock the door. Needs a closed door."""
        if not self._door_closed:
            return _rejected(Reason.DOOR_OPEN)
        self._locked = True
        self._resample()
        return _OK

    def start(self, program_id: str, minutes: int) -> Outcome:
        """Start a cycle. Checks fault, then busy, then door."""
        if minutes < 1:
            raise ValueError("minutes must be at least 1")
        if self._phase is Phase.FAULT:
            return _rejected(Reason.FAULT)
        if self._phase is Phase.RUNNING or (self._phase is Phase.FINISHED and self._door_closed):
            return _rejected(Reason.BUSY)
        if not self._door_closed:
            return _rejected(Reason.DOOR_OPEN)
        self._phase = Phase.RUNNING
        self._program_id = program_id
        self._total_sec = minutes * 60.0
        self._elapsed_sec = 0.0
        self._locked = True
        self._resample()
        return _OK

    def stop(self) -> Outcome:
        """End a running or finished cycle and go idle."""
        if self._phase is Phase.FAULT:
            return _rejected(Reason.FAULT)
        if self._phase is not Phase.IDLE:
            self._to_idle()
            self._locked = False
            self._resample()
        return _OK

    # Physical inputs

    def open_door(self) -> bool:
        """A person opens the door. Not possible while locked."""
        if self._locked or not self._door_closed:
            return False
        self._door_closed = False
        if self._phase is Phase.FINISHED:
            self._to_idle()
        self._resample()
        return True

    def close_door(self) -> bool:
        """A person closes the door. True if it was open."""
        if self._door_closed:
            return False
        self._door_closed = True
        self._resample()
        return True

    def inject_fault(self, code: str) -> bool:
        """Put the machine into a fault. False if it is already in one."""
        if not _FAULT_CODE_RE.fullmatch(code):
            raise ValueError(f"bad fault code: {code!r}")
        if self._phase is Phase.FAULT:
            return False
        if self._phase is Phase.RUNNING:
            self._frozen = (self._current_step(), self._program_id or "", self._remaining_sec())
        elif self._phase is Phase.FINISHED:
            self._frozen = (None, self._program_id or "", 0)
        else:
            self._frozen = None
        self._phase = Phase.FAULT
        self._fault_code = code
        self._resample()
        return True

    def clear_fault(self) -> bool:
        """Clear the fault: back to idle, program dropped, door unlocked."""
        if self._phase is not Phase.FAULT:
            return False
        self._to_idle()
        self._locked = False
        self._resample()
        return True

    # Time

    def advance(self, dt_sec: float) -> list[Transition]:
        """Move device time forward and return the phase changes, in order."""
        if dt_sec < 0:
            raise ValueError("dt_sec must not be negative")
        if self._phase is Phase.FAULT:
            return []
        transitions: list[Transition] = []
        left = dt_sec
        while left > 0:
            if self._phase is Phase.RUNNING:
                to_end = self._total_sec - self._elapsed_sec
                if left < to_end:
                    self._elapsed_sec += left
                    left = 0
                else:
                    left -= to_end
                    self._elapsed_sec = self._total_sec
                    self._phase = Phase.FINISHED
                    self._locked = False
                    self._finished_sec = 0.0
                    transitions.append(Transition(Phase.RUNNING, Phase.FINISHED))
            elif self._phase is Phase.FINISHED:
                to_open = self._door_open_sec - self._finished_sec
                if left < to_open:
                    self._finished_sec += left
                    left = 0
                else:
                    left -= to_open
                    self._door_closed = False
                    self._to_idle()
                    transitions.append(Transition(Phase.FINISHED, Phase.IDLE))
            else:
                left = 0  # idle: unused time is dropped
        self._resample()
        return transitions

    # Reading

    def metrics(self) -> dict[str, Any]:
        """The telemetry `metrics` object. Draws no random numbers."""
        vibration, current, temperature = self._noise
        result: dict[str, Any] = {
            "phase": self._phase.value,
            "doorClosed": self._door_closed,
            "locked": self._locked,
        }
        if self._phase is Phase.RUNNING:
            result["step"] = self._current_step().value
            result["programId"] = self._program_id
            result["remainingSec"] = self._remaining_sec()
        elif self._phase is Phase.FINISHED:
            result["programId"] = self._program_id
            result["remainingSec"] = 0
        elif self._phase is Phase.FAULT:
            result["faultCode"] = self._fault_code
            if self._frozen is not None:
                step, program_id, remaining = self._frozen
                if step is not None:
                    result["step"] = step.value
                result["programId"] = program_id
                result["remainingSec"] = remaining
        result["vibration"] = round(vibration, 2)
        result["currentA"] = round(current, 2)
        result["temperatureC"] = round(temperature, 2)
        return result

    # Internals

    def _to_idle(self) -> None:
        self._phase = Phase.IDLE
        self._program_id = None
        self._total_sec = 0.0
        self._elapsed_sec = 0.0
        self._finished_sec = 0.0
        self._fault_code = None
        self._frozen = None

    def _remaining_sec(self) -> int:
        return max(1, math.ceil(self._total_sec - self._elapsed_sec))

    def _current_step(self) -> Step:
        shares = profiles.STEP_SHARES[self.kind]
        bound = 0.0
        for name, share in shares[:-1]:
            bound += share * self._total_sec
            if self._elapsed_sec < bound:
                return Step(name)
        return Step(shares[-1][0])

    def _means(self) -> tuple[float, float, float]:
        if self._phase is Phase.RUNNING:
            return profiles.STEP_MEANS[self._current_step()]
        if self._phase is Phase.FINISHED:
            return profiles.FINISHED_MEANS
        if self._phase is Phase.FAULT:
            return profiles.FAULT_MEANS
        return profiles.IDLE_MEANS

    def _resample(self) -> None:
        """Draw new noise for the current state. Always three draws."""
        sigma = profiles.NOISE_SIGMA_FRACTION
        vibration, current, temperature = (
            max(0.0, self._rng.gauss(mean, mean * sigma)) for mean in self._means()
        )
        self._noise = (vibration, current, temperature)
