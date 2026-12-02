from datetime import UTC, datetime, timedelta, timezone

import pytest

from laundry_sim.clock import FakeClock, SystemClock


def test_fake_clock_default_start():
    assert FakeClock().now() == datetime(2026, 12, 2, 12, 0, 0, tzinfo=UTC)


def test_fake_clock_advance():
    clock = FakeClock()
    clock.advance(1.5)
    clock.advance(0)
    assert clock.now() == datetime(2026, 12, 2, 12, 0, 1, 500000, tzinfo=UTC)


def test_fake_clock_rejects_negative_advance():
    with pytest.raises(ValueError):
        FakeClock().advance(-1)


def test_fake_clock_rejects_naive_start():
    with pytest.raises(ValueError):
        FakeClock(datetime(2026, 1, 1))


def test_fake_clock_converts_start_to_utc():
    start = datetime(2026, 1, 1, 2, 0, tzinfo=timezone(timedelta(hours=2)))
    assert FakeClock(start).now() == datetime(2026, 1, 1, 0, 0, tzinfo=UTC)
    assert FakeClock(start).now().utcoffset() == timedelta(0)


def test_system_clock_is_aware_utc_and_current():
    now = SystemClock().now()
    assert now.utcoffset() == timedelta(0)
    assert abs((datetime.now(UTC) - now).total_seconds()) < 5
