import copy
import json
import uuid
from datetime import UTC, datetime, timedelta, timezone
from pathlib import Path

import pytest
from jsonschema import Draft202012Validator

from laundry_sim.contracts import (
    SCHEMA_DIR_ENV,
    Channel,
    ContractError,
    Contracts,
    format_ts,
    topic,
)

NOW = datetime(2026, 12, 2, 19, 0, 0, 123000, tzinfo=UTC)
TS = format_ts(NOW)
LATER = format_ts(NOW + timedelta(minutes=1))


def new_id() -> str:
    return str(uuid.uuid4())


def telemetry() -> dict:
    return {
        "schemaVersion": 1,
        "deviceId": "sim-0001",
        "bootId": new_id(),
        "seq": 0,
        "ts": TS,
        "kind": "washer",
        "metrics": {"phase": "idle", "doorClosed": True, "locked": False},
    }


def event() -> dict:
    return {
        "schemaVersion": 1,
        "deviceId": "sim-0001",
        "bootId": new_id(),
        "eventId": new_id(),
        "ts": TS,
        "type": "buttonPressed",
    }


def status() -> dict:
    return {
        "state": "online",
        "deviceId": "sim-0001",
        "bootId": new_id(),
        "firmware": "0.1.0",
        "ts": TS,
    }


def command(name: str = "stop", params: dict | None = None) -> dict:
    msg = {
        "schemaVersion": 1,
        "commandId": new_id(),
        "command": name,
        "issuedAt": TS,
        "expiresAt": LATER,
    }
    if params is not None:
        msg["params"] = params
    return msg


def ack() -> dict:
    return {
        "schemaVersion": 1,
        "deviceId": "sim-0001",
        "commandId": new_id(),
        "status": "ok",
        "ts": TS,
    }


@pytest.fixture(scope="module")
def contracts() -> Contracts:
    return Contracts.load()


def test_schema_files_exist_and_are_valid(contracts: Contracts):
    assert contracts.schema_dir.name == "contracts"
    for channel in Channel:
        path = contracts.schema_dir / channel.schema_file
        assert path.is_file()
        Draft202012Validator.check_schema(json.loads(path.read_text(encoding="utf-8")))


def test_schemas_are_not_copied_into_the_package():
    package_dir = Path(__file__).resolve().parents[1]
    assert not list((package_dir / "src").rglob("*.schema.json"))


@pytest.mark.parametrize(
    ("channel", "message"),
    [
        (Channel.TELEMETRY, telemetry()),
        (Channel.EVENT, event()),
        (Channel.STATUS, status()),
        (Channel.CMD, command("stop")),
        (
            Channel.CMD,
            command("showCode", {"code": "AB23CD", "validUntil": LATER}),
        ),
        (
            Channel.CMD,
            command("start", {"programId": "cotton-40", "minutes": 45}),
        ),
        (Channel.CMD_ACK, ack()),
        (Channel.STATUS, {"state": "offline"}),
    ],
)
def test_valid_messages_pass(contracts: Contracts, channel: Channel, message: dict):
    contracts.validate(channel, message)


def test_unknown_extra_field_is_accepted(contracts: Contracts):
    msg = telemetry()
    msg["somethingNew"] = {"a": 1}
    msg["metrics"]["futureMetric"] = 3
    contracts.validate(Channel.TELEMETRY, msg)


def rejects(contracts: Contracts, channel: Channel, message: dict, fragment: str = "") -> None:
    with pytest.raises(ContractError) as exc:
        contracts.validate(channel, message)
    assert channel.value in str(exc.value)
    assert fragment in str(exc.value)


def test_telemetry_missing_boot_id(contracts: Contracts):
    msg = telemetry()
    del msg["bootId"]
    rejects(contracts, Channel.TELEMETRY, msg, "bootId")


def test_telemetry_bad_uuid(contracts: Contracts):
    msg = telemetry()
    msg["bootId"] = "not-a-uuid"
    rejects(contracts, Channel.TELEMETRY, msg, "$.bootId")


def test_uuid_without_hyphens_is_rejected(contracts: Contracts):
    msg = telemetry()
    msg["bootId"] = uuid.uuid4().hex
    rejects(contracts, Channel.TELEMETRY, msg, "$.bootId")


@pytest.mark.parametrize(
    "bad",
    [
        "yesterday",
        "2026-12-02",
        "2026-12-02T19:00:00",
        "2026-12-02 19:00:00Z",
        "2026-13-02T19:00:00Z",
        "2026-12-02T25:00:00Z",
    ],
)
def test_telemetry_bad_date_time(contracts: Contracts, bad: str):
    msg = telemetry()
    msg["ts"] = bad
    rejects(contracts, Channel.TELEMETRY, msg, "$.ts")


@pytest.mark.parametrize("good", ["2026-12-02T19:00:00Z", "2026-12-02T20:00:00.5+01:00"])
def test_date_time_with_zone_is_accepted(contracts: Contracts, good: str):
    msg = telemetry()
    msg["ts"] = good
    contracts.validate(Channel.TELEMETRY, msg)


def test_telemetry_fault_without_fault_code(contracts: Contracts):
    msg = telemetry()
    msg["metrics"]["phase"] = "fault"
    rejects(contracts, Channel.TELEMETRY, msg, "faultCode")
    msg["metrics"]["faultCode"] = "E_DOOR"
    contracts.validate(Channel.TELEMETRY, msg)


def test_telemetry_unknown_phase(contracts: Contracts):
    msg = telemetry()
    msg["metrics"]["phase"] = "sleeping"
    rejects(contracts, Channel.TELEMETRY, msg, "$.metrics.phase")


@pytest.mark.parametrize("bad", ["ab", "x" * 65, "sim 0001", "sim.0001"])
def test_device_id_pattern(contracts: Contracts, bad: str):
    msg = telemetry()
    msg["deviceId"] = bad
    rejects(contracts, Channel.TELEMETRY, msg, "$.deviceId")


@pytest.mark.parametrize("code", ["AB20CD", "AB21CD", "ABICDE", "ABOCDE", "abcdef", "AB23C"])
def test_show_code_rejects_bad_codes(contracts: Contracts, code: str):
    msg = command("showCode", {"code": code, "validUntil": LATER})
    rejects(contracts, Channel.CMD, msg, "code")


def test_start_without_params(contracts: Contracts):
    rejects(contracts, Channel.CMD, command("start"), "params")


def test_status_online_without_boot_id(contracts: Contracts):
    msg = status()
    del msg["bootId"]
    rejects(contracts, Channel.STATUS, msg, "bootId")


def test_ack_unknown_status(contracts: Contracts):
    msg = ack()
    msg["status"] = "maybe"
    rejects(contracts, Channel.CMD_ACK, msg, "$.status")


def test_error_lists_at_most_five_violations(contracts: Contracts):
    msg = copy.deepcopy(telemetry())
    msg.update({"deviceId": "!", "bootId": "x", "seq": -1, "ts": "x", "kind": "toaster"})
    msg["metrics"] = {"phase": "nope", "doorClosed": "yes", "locked": 1}
    with pytest.raises(ContractError) as exc:
        contracts.validate(Channel.TELEMETRY, msg)
    text = str(exc.value)
    assert text.count("\n  $") == 5
    assert "more" in text


def test_schema_dir_argument_overrides_default(contracts: Contracts, tmp_path: Path):
    for channel in Channel:
        (tmp_path / channel.schema_file).write_text(
            (contracts.schema_dir / channel.schema_file).read_text(encoding="utf-8"),
            encoding="utf-8",
        )
    assert Contracts.load(tmp_path).schema_dir == tmp_path


def test_schema_dir_from_environment(
    contracts: Contracts, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    for channel in Channel:
        (tmp_path / channel.schema_file).write_text(
            (contracts.schema_dir / channel.schema_file).read_text(encoding="utf-8"),
            encoding="utf-8",
        )
    monkeypatch.setenv(SCHEMA_DIR_ENV, str(tmp_path))
    assert Contracts.load().schema_dir == tmp_path


def test_argument_wins_over_environment(
    contracts: Contracts, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
):
    monkeypatch.setenv(SCHEMA_DIR_ENV, str(tmp_path / "missing"))
    assert Contracts.load(contracts.schema_dir).schema_dir == contracts.schema_dir


def test_missing_directory_raises(tmp_path: Path):
    with pytest.raises(ContractError, match="schema directory not found"):
        Contracts.load(tmp_path / "nope")


def test_missing_file_raises(contracts: Contracts, tmp_path: Path):
    for channel in Channel:
        if channel is not Channel.EVENT:
            (tmp_path / channel.schema_file).write_text(
                (contracts.schema_dir / channel.schema_file).read_text(encoding="utf-8"),
                encoding="utf-8",
            )
    with pytest.raises(ContractError, match="event.schema.json"):
        Contracts.load(tmp_path)


def test_broken_schema_file_raises(tmp_path: Path):
    for channel in Channel:
        (tmp_path / channel.schema_file).write_text("{not json", encoding="utf-8")
    with pytest.raises(ContractError, match="cannot read schema"):
        Contracts.load(tmp_path)


def test_topic_for_each_channel():
    loc = new_id()
    assert topic(loc, "sim-0001", Channel.TELEMETRY) == f"v1/{loc}/sim-0001/telemetry"
    assert topic(loc, "sim-0001", Channel.CMD_ACK) == f"v1/{loc}/sim-0001/cmd/ack"


@pytest.mark.parametrize("bad", ["", "abc", "not-a-uuid", new_id().replace("-", "")])
def test_topic_rejects_bad_location(bad: str):
    with pytest.raises(ContractError, match="location id"):
        topic(bad, "sim-0001", Channel.EVENT)


@pytest.mark.parametrize("bad", ["", "ab", "x" * 65, "sim/0001", "sim+1", "sim 1"])
def test_topic_rejects_bad_device(bad: str):
    with pytest.raises(ContractError, match="device id"):
        topic(new_id(), bad, Channel.EVENT)


def test_format_ts_utc_milliseconds():
    assert format_ts(NOW) == "2026-12-02T19:00:00.123Z"
    assert format_ts(datetime(2026, 1, 1, tzinfo=UTC)) == "2026-01-01T00:00:00.000Z"


def test_format_ts_converts_offsets():
    plus_two = timezone(timedelta(hours=2))
    assert format_ts(datetime(2026, 12, 2, 21, 0, 0, 5000, tzinfo=plus_two)) == (
        "2026-12-02T19:00:00.005Z"
    )


def test_format_ts_rejects_naive():
    with pytest.raises(ContractError, match="timezone-aware"):
        format_ts(datetime(2026, 12, 2, 19, 0, 0))
