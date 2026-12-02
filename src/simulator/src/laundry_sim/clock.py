"""Clocks: real time for runs, a hand-moved clock for tests and dry runs."""

from datetime import UTC, datetime, timedelta
from typing import Protocol


class Clock(Protocol):
    """Source of the current time, always timezone-aware UTC."""

    def now(self) -> datetime: ...


class SystemClock:
    """Real wall-clock time."""

    def now(self) -> datetime:
        return datetime.now(UTC)


class FakeClock:
    """A clock that only moves when told to, so tests never sleep."""

    def __init__(self, start: datetime | None = None) -> None:
        if start is None:
            start = datetime(2026, 12, 2, 12, 0, 0, tzinfo=UTC)
        if start.tzinfo is None or start.utcoffset() is None:
            raise ValueError("start must be timezone-aware")
        self._now = start.astimezone(UTC)

    def now(self) -> datetime:
        return self._now

    def advance(self, seconds: float) -> None:
        """Move the clock forward. Time never runs backwards."""
        if seconds < 0:
            raise ValueError("seconds must not be negative")
        self._now += timedelta(seconds=seconds)
