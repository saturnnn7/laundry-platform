"""Contract layer: schema loading, message validation, topics and timestamps.

The JSON Schemas in docs/api/contracts are the single source of truth. They are
read from disk at run time and never copied into this package.
"""

import json
import os
import re
from datetime import UTC, datetime
from enum import StrEnum
from pathlib import Path
from typing import Any

from jsonschema import Draft202012Validator, FormatChecker

SCHEMA_DIR_ENV = "LAUNDRY_SIM_SCHEMA_DIR"
MAX_REPORTED_VIOLATIONS = 5

_TOPIC_PREFIX = "v1"
_DEVICE_ID_RE = re.compile(r"^[A-Za-z0-9_-]{3,64}$")
_UUID_RE = re.compile(
    r"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$"
)
_DATE_TIME_RE = re.compile(
    r"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(\.\d+)?([Zz]|[+-]\d{2}:\d{2})$"
)


class ContractError(Exception):
    """Any contract problem: missing schema, invalid message or bad topic input."""


class Channel(StrEnum):
    """MQTT channels of the contract. The value is the topic suffix."""

    TELEMETRY = "telemetry"
    EVENT = "event"
    STATUS = "status"
    CMD = "cmd"
    CMD_ACK = "cmd/ack"

    @property
    def schema_file(self) -> str:
        """File name of the JSON Schema for this channel."""
        return _SCHEMA_FILES[self]


_SCHEMA_FILES: dict[Channel, str] = {
    Channel.TELEMETRY: "telemetry.schema.json",
    Channel.EVENT: "event.schema.json",
    Channel.STATUS: "status.schema.json",
    Channel.CMD: "command.schema.json",
    Channel.CMD_ACK: "command-ack.schema.json",
}


def _is_uuid(value: object) -> bool:
    return isinstance(value, str) and _UUID_RE.fullmatch(value) is not None


def _is_date_time(value: object) -> bool:
    """RFC 3339: date, T, time, and Z or a numeric offset are all required."""
    if not isinstance(value, str) or _DATE_TIME_RE.fullmatch(value) is None:
        return False
    try:
        datetime.fromisoformat(value.upper())
    except ValueError:
        return False
    return True


def _build_format_checker() -> FormatChecker:
    # Start empty so only the formats we define are checked, with our rules.
    checker = FormatChecker(formats=())
    checker.checks("uuid")(_is_uuid)
    checker.checks("date-time")(_is_date_time)
    return checker


_FORMAT_CHECKER = _build_format_checker()


def _default_schema_dir() -> Path:
    # contracts.py -> laundry_sim -> src -> simulator -> src -> repository root
    return Path(__file__).resolve().parents[4] / "docs" / "api" / "contracts"


class Contracts:
    """Validators for every channel, built from the schema directory."""

    def __init__(self, schema_dir: Path, validators: dict[Channel, Draft202012Validator]) -> None:
        self.schema_dir = schema_dir
        self._validators = validators

    @classmethod
    def load(cls, schema_dir: Path | None = None) -> "Contracts":
        """Load all schemas. Directory: argument, then env variable, then repo default."""
        if schema_dir is None:
            env_value = os.environ.get(SCHEMA_DIR_ENV)
            schema_dir = Path(env_value) if env_value else _default_schema_dir()
        if not schema_dir.is_dir():
            raise ContractError(f"schema directory not found: {schema_dir}")

        validators: dict[Channel, Draft202012Validator] = {}
        for channel in Channel:
            path = schema_dir / channel.schema_file
            if not path.is_file():
                raise ContractError(f"schema file not found: {path}")
            try:
                schema = json.loads(path.read_text(encoding="utf-8"))
                Draft202012Validator.check_schema(schema)
            except (OSError, ValueError) as exc:
                raise ContractError(f"cannot read schema {path}: {exc}") from exc
            except Exception as exc:  # jsonschema.SchemaError
                raise ContractError(f"invalid schema {path}: {exc}") from exc
            validators[channel] = Draft202012Validator(schema, format_checker=_FORMAT_CHECKER)
        return cls(schema_dir, validators)

    def validate(self, channel: Channel, payload: dict[str, Any]) -> None:
        """Check a message against the schema of its channel, formats included."""
        validator = self._validators[Channel(channel)]
        errors = sorted(
            validator.iter_errors(payload),
            key=lambda e: [str(p) for p in e.absolute_path],
        )
        if not errors:
            return
        lines = [
            f"  {_json_path(error.absolute_path)}: {error.message}"
            for error in errors[:MAX_REPORTED_VIOLATIONS]
        ]
        more = len(errors) - MAX_REPORTED_VIOLATIONS
        if more > 0:
            lines.append(f"  ... and {more} more")
        raise ContractError(f"invalid {Channel(channel).value} message:\n" + "\n".join(lines))


def _json_path(parts: Any) -> str:
    path = "$"
    for part in parts:
        path += f"[{part}]" if isinstance(part, int) else f".{part}"
    return path


def topic(location_id: str, device_id: str, channel: Channel) -> str:
    """Build `v1/{locationId}/{deviceId}/{channel}` after checking both ids."""
    if not _is_uuid(location_id):
        raise ContractError(f"location id is not a UUID: {location_id!r}")
    if not isinstance(device_id, str) or _DEVICE_ID_RE.fullmatch(device_id) is None:
        raise ContractError(f"device id does not match {_DEVICE_ID_RE.pattern}: {device_id!r}")
    return f"{_TOPIC_PREFIX}/{location_id}/{device_id}/{Channel(channel).value}"


def format_ts(dt: datetime) -> str:
    """UTC RFC 3339 with milliseconds and a trailing Z. Naive datetimes are refused."""
    if dt.tzinfo is None or dt.utcoffset() is None:
        raise ContractError("timestamp must be timezone-aware")
    utc = dt.astimezone(UTC)
    return utc.strftime("%Y-%m-%dT%H:%M:%S.") + f"{utc.microsecond // 1000:03d}Z"
