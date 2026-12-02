"""Scenario runner: plays a scenario on devices in virtual time.

Time only moves through the FakeClock, so a run takes no real time and the
same seed gives the same messages every time.
"""

import random
import uuid
from collections.abc import Callable, Sequence
from datetime import timedelta
from typing import Any

from laundry_sim.clock import Clock, FakeClock
from laundry_sim.contracts import format_ts
from laundry_sim.device import Device
from laundry_sim.messages import Message
from laundry_sim.scenarios import IN_SEC, Scenario, Step


def run_scenario(
    scenario: Scenario,
    devices: Sequence[Device],
    clock: FakeClock,
    rng: random.Random,
    emit: Callable[[Message], None],
) -> int:
    """Play the scenario on every device and pass each message to `emit`.

    The clock moves to the next tick, the next step or the end, whichever is
    first, so steps run at their exact time. At each stop every device is
    polled, then every device runs the steps that are due (devices in order,
    steps in order). Returns the number of messages emitted.
    """
    steps = scenario.steps
    count = 0

    def out(messages: list[Message]) -> None:
        nonlocal count
        for message in messages:
            emit(message)
            count += 1

    t = 0.0
    done = 0  # steps before this index have run
    while True:
        target = min(t + scenario.tick, scenario.duration)
        if done < len(steps):
            target = min(target, steps[done].at)
        target = max(target, t)
        clock.advance(target - t)
        t = target
        for device in devices:
            out(device.poll())
        due = [s for s in steps[done:] if s.at <= t]
        done += len(due)
        for device in devices:
            for step in due:
                _run_step(step, device, clock, rng, out)
        if t >= scenario.duration:
            return count


def _run_step(
    step: Step,
    device: Device,
    clock: FakeClock,
    rng: random.Random,
    out: Callable[[list[Message]], None],
) -> None:
    match step.do:
        case "connect":
            out(device.connect())
        case "disconnect":
            out(device.poll())
            device.disconnect()
            out([device.last_will()])  # the broker publishes the will when the link drops
        case "shutdown":
            out(device.shutdown())
        case "button":
            out(device.press_button())
        case "open_door":
            out(device.open_door())
        case "close_door":
            out(device.close_door())
        case "fault":
            assert step.code is not None
            out(device.inject_fault(step.code))
        case "clear_fault":
            out(device.clear_fault())
        case "command":
            out(device.handle_command(command_payload(step, clock, rng)))


def command_payload(step: Step, clock: Clock, rng: random.Random) -> dict[str, Any]:
    """Build the command a command step sends: fresh id, times from the clock, in_sec resolved."""
    now = clock.now()
    payload: dict[str, Any] = {
        "schemaVersion": 1,
        "commandId": str(uuid.UUID(int=rng.getrandbits(128), version=4)),
        "command": step.command,
        "issuedAt": format_ts(now),
        "expiresAt": format_ts(now + timedelta(seconds=step.ttl)),
    }
    if step.params is not None:
        payload["params"] = {key: _resolve(value, clock) for key, value in step.params.items()}
    return payload


def _resolve(value: Any, clock: Clock) -> Any:
    """Replace { in_sec = N } with the timestamp N seconds from now."""
    if isinstance(value, dict):
        return format_ts(clock.now() + timedelta(seconds=value[IN_SEC]))
    return value
