import json
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

from laundry_sim.cli import main
from laundry_sim.contracts import Channel, Contracts

CONTRACTS = Contracts.load()


def run_cli(capsys, *argv: str):
    code = main(list(argv))
    captured = capsys.readouterr()
    return code, captured.out, captured.err


def dry(capsys, scenario: str = "wash-cycle", *extra: str):
    return run_cli(capsys, "run", scenario, "--dry-run", *extra)


def parse(out: str) -> list[dict]:
    return [json.loads(line) for line in out.splitlines()]


def channel_of(topic: str) -> Channel:
    return Channel(topic.split("/", 3)[3])


def telemetry(lines: list[dict]) -> list[dict]:
    return [m["payload"] for m in lines if m["topic"].endswith("/telemetry")]


def test_list(capsys):
    code, out, err = run_cli(capsys, "list")
    assert code == 0
    names = [line.split(" - ")[0] for line in out.splitlines()]
    assert names == ["button-press", "fault", "idle", "offline", "wash-cycle"]
    assert all(" - " in line for line in out.splitlines())
    assert err == ""


def test_run_wash_cycle_dry(capsys):
    code, out, err = dry(capsys, "wash-cycle", "--seed", "1")
    assert code == 0
    lines = parse(out)
    assert err.startswith("emitted ") and "for 1 devices" in err
    for line in lines:
        assert set(line) == {"topic", "payload"}
        CONTRACTS.validate(channel_of(line["topic"]), line["payload"])
    assert lines[0]["payload"]["state"] == "online"
    phases = [p["metrics"]["phase"] for p in telemetry(lines)]
    collapsed = [p for i, p in enumerate(phases) if i == 0 or p != phases[i - 1]]
    assert collapsed == ["idle", "running", "finished", "idle"]
    start = [m["payload"] for m in lines if m["topic"].endswith("/cmd/ack")][-1]
    assert start["status"] == "ok"


def test_same_seed_same_output(capsys):
    a = dry(capsys, "wash-cycle", "--seed", "1")[1]
    b = dry(capsys, "wash-cycle", "--seed", "1")[1]
    c = dry(capsys, "wash-cycle", "--seed", "2")[1]
    assert a == b
    assert a != c


def test_three_devices(capsys):
    code, out, _ = dry(capsys, "wash-cycle", "--devices", "3")
    assert code == 0
    ids = {m["topic"].split("/")[2] for m in parse(out)}
    assert ids == {"sim-0001", "sim-0002", "sim-0003"}


def finished_ts(out: str) -> str:
    for p in telemetry(parse(out)):
        if p["metrics"]["phase"] == "finished":
            return p["ts"]
    raise AssertionError("no finished telemetry")


def test_speed_makes_finished_earlier(capsys):
    slow = finished_ts(dry(capsys, "wash-cycle")[1])
    fast = finished_ts(dry(capsys, "wash-cycle", "--speed", "60")[1])
    assert fast < slow


def test_kind_override(capsys):
    code, out, _ = dry(capsys, "wash-cycle", "--kind", "dryer")
    assert code == 0
    tele = telemetry(parse(out))
    assert {p["kind"] for p in tele} == {"dryer"}
    steps = {p["metrics"].get("step") for p in tele}
    assert {"heat", "dry", "cool"} <= steps


def test_scenario_from_path(capsys, tmp_path: Path):
    path = tmp_path / "mine.toml"
    path.write_text(
        'name = "mine"\ndescription = "d"\nduration = 5\n[[step]]\nat = 0\ndo = "connect"\n',
        encoding="utf-8",
        newline="\n",
    )
    code, out, _ = dry(capsys, str(path))
    assert code == 0
    assert len(parse(out)) == 2


def test_location_id_option(capsys):
    loc = "5d1c1c3e-3f43-4a54-9a0e-2f1d8c0b7a11"
    _, out, _ = dry(capsys, "idle", "--location-id", loc)
    assert all(m["topic"].startswith(f"v1/{loc}/") for m in parse(out))


def test_real_run_without_certificates_exits_2(capsys, tmp_path: Path):
    code, out, err = run_cli(capsys, "run", "idle", "--cert-dir", str(tmp_path / "none"))
    assert code == 2
    assert out == ""
    assert "certificate files are missing" in err
    assert "gen-certs.ps1" in err


@pytest.mark.parametrize(
    "extra",
    [
        ["--devices", "0"],
        ["--devices", "10000"],
        ["--devices", "x"],
        ["--speed", "0"],
        ["--speed", "-1"],
        ["--kind", "toaster"],
        ["--location-id", "not-a-uuid"],
    ],
)
def test_bad_options_exit_2(capsys, extra: list[str]):
    code, out, err = dry(capsys, "idle", *extra)
    assert code == 2
    assert out == ""
    assert err


def test_unknown_scenario_exits_2(capsys):
    code, out, err = dry(capsys, "nope")
    assert (code, out) == (2, "")
    assert "nope" in err


def test_no_command_exits_2(capsys):
    assert run_cli(capsys)[0] == 2


def test_missing_schema_dir_exits_2(capsys, tmp_path: Path):
    code, out, err = dry(capsys, "idle", "--schema-dir", str(tmp_path / "missing"))
    assert (code, out) == (2, "")
    assert "schema directory" in err


def test_invalid_message_exits_1_and_prints_nothing_invalid(capsys, tmp_path: Path):
    schema_dir = tmp_path / "schemas"
    shutil.copytree(CONTRACTS.schema_dir, schema_dir)
    path = schema_dir / "telemetry.schema.json"
    schema = json.loads(path.read_text(encoding="utf-8"))
    schema["required"].append("extraField")
    path.write_text(json.dumps(schema), encoding="utf-8")
    code, out, err = dry(capsys, "idle", "--schema-dir", str(schema_dir))
    assert code == 1
    assert "telemetry" in err and "extraField" in err
    for line in parse(out):
        assert not line["topic"].endswith("/telemetry")


def test_version_still_works(capsys):
    code, out, _ = run_cli(capsys, "--version")
    assert (code, out.strip()) == (0, "0.1.0")


def test_python_dash_m_list():
    result = subprocess.run(
        [sys.executable, "-m", "laundry_sim", "list"],
        capture_output=True,
        text=True,
        timeout=60,
        check=False,
    )
    assert result.returncode == 0
    assert "wash-cycle - " in result.stdout
