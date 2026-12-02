import uuid

import pytest

from laundry_sim.clock import FakeClock
from laundry_sim.contracts import Contracts
from laundry_sim.fleet import MAX_DEVICES, build_fleet
from laundry_sim.machine import Kind

CONTRACTS = Contracts.load()
LOCATION = "5d1c1c3e-3f43-4a54-9a0e-2f1d8c0b7a11"


def fleet(count=3, seed=1, location=None, kind=Kind.WASHER, speed=1.0):
    return build_fleet(count, kind, seed, location, FakeClock(), CONTRACTS, speed)


def test_device_ids_and_distinct_boot_ids():
    f = fleet(3)
    assert [d.device_id for d in f.devices] == ["sim-0001", "sim-0002", "sim-0003"]
    assert len({d.boot_id for d in f.devices}) == 3
    assert all(d.location_id == f.location_id for d in f.devices)
    assert all(d.kind is Kind.WASHER for d in f.devices)


def test_same_seed_same_fleet_other_seed_other_fleet():
    a, b, c = fleet(seed=5), fleet(seed=5), fleet(seed=6)
    assert a.location_id == b.location_id
    assert [d.boot_id for d in a.devices] == [d.boot_id for d in b.devices]
    assert a.runner_rng.getrandbits(64) == b.runner_rng.getrandbits(64)
    assert a.location_id != c.location_id
    assert [d.boot_id for d in a.devices] != [d.boot_id for d in c.devices]


def test_generated_location_is_a_v4_uuid():
    assert uuid.UUID(fleet().location_id).version == 4


def test_given_location_is_used_and_does_not_draw():
    given = fleet(location=LOCATION, seed=1)
    assert given.location_id == LOCATION
    assert fleet(location=LOCATION.upper(), seed=1).location_id == LOCATION.upper()
    # The location draw is skipped, so the device ids differ from a generated-location fleet.
    assert given.devices[0].boot_id != fleet(seed=1).devices[0].boot_id


@pytest.mark.parametrize("bad", ["", "nope", LOCATION.replace("-", ""), "{" + LOCATION + "}"])
def test_bad_location_raises(bad: str):
    with pytest.raises(ValueError):
        fleet(location=bad)


@pytest.mark.parametrize("count", [0, -1, MAX_DEVICES + 1])
def test_count_limits(count: int):
    with pytest.raises(ValueError):
        fleet(count)


def test_count_upper_limit_ok():
    assert len(fleet(MAX_DEVICES).devices) == MAX_DEVICES
