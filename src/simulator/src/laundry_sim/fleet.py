"""Builds the devices of one simulated laundry from a single seed.

Random draws come from one master Random, in this fixed order:
1. the location id, 128 bits, only when no location id is given;
2. for each device from 1 to count, 64 bits for the seed of its own Random;
3. 64 bits for the seed of the runner Random.
Changing this order changes every id, so it is part of the interface.
"""

import random
import uuid
from dataclasses import dataclass

from laundry_sim.clock import Clock
from laundry_sim.contracts import Contracts
from laundry_sim.device import Device
from laundry_sim.machine import Kind

MAX_DEVICES = 9999


@dataclass(frozen=True, slots=True)
class Fleet:
    """The devices, their shared location and the Random for the runner."""

    devices: tuple[Device, ...]
    location_id: str
    runner_rng: random.Random


def build_fleet(
    count: int,
    kind: Kind,
    seed: int,
    location_id: str | None,
    clock: Clock,
    contracts: Contracts,
    speed: float,
) -> Fleet:
    """Create `count` devices named sim-0001, sim-0002, ... all in one location."""
    if not 1 <= count <= MAX_DEVICES:
        raise ValueError(f"count must be between 1 and {MAX_DEVICES}")
    master = random.Random(seed)
    if location_id is None:
        location_id = str(uuid.UUID(int=master.getrandbits(128), version=4))
    else:
        try:
            canonical = str(uuid.UUID(location_id)) == location_id.lower()
        except ValueError:
            canonical = False
        if not canonical:
            raise ValueError(f"location id is not a UUID: {location_id!r}")
    devices = tuple(
        Device(
            f"sim-{i:04d}",
            location_id,
            kind,
            clock,
            random.Random(master.getrandbits(64)),
            contracts,
            speed=speed,
        )
        for i in range(1, count + 1)
    )
    return Fleet(devices, location_id, random.Random(master.getrandbits(64)))
