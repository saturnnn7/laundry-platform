from pathlib import Path

import pytest

from laundry_sim.machine import Kind
from laundry_sim.scenarios import (
    Scenario,
    ScenarioError,
    list_scenarios,
    load_scenario,
)

SHIPPED = ["button-press", "fault", "idle", "offline", "wash-cycle"]
SCENARIO_DIR = Path(__file__).resolve().parents[1] / "src" / "laundry_sim" / "scenarios"


def write(tmp_path: Path, body: str, stem: str = "demo") -> Path:
    path = tmp_path / f"{stem}.toml"
    path.write_text(body, encoding="utf-8", newline="\n")
    return path


HEAD = 'name = "demo"\ndescription = "d"\nduration = 100\n'


def test_list_scenarios():
    assert list_scenarios() == SHIPPED


@pytest.mark.parametrize("name", SHIPPED)
def test_shipped_scenarios_load(name: str):
    scenario = load_scenario(name)
    assert isinstance(scenario, Scenario)
    assert scenario.name == name
    assert scenario.steps[0].do == "connect"
    assert scenario.steps[0].at == 0
    assert scenario.kind is Kind.WASHER
    assert scenario.tick == 1.0


@pytest.mark.parametrize("name", SHIPPED)
def test_shipped_files_are_ascii_with_a_comment_header(name: str):
    raw = (SCENARIO_DIR / f"{name}.toml").read_bytes()
    raw.decode("ascii")
    assert b"\r" not in raw
    assert raw.startswith(b"# ")


def test_load_by_path(tmp_path: Path):
    path = write(
        tmp_path,
        HEAD + 'kind = "dryer"\ntick = 0.5\n\n[[step]]\nat = 3\ndo = "button"\n'
        '\n[[step]]\nat = 1\ndo = "connect"\n',
    )
    scenario = load_scenario(path)
    assert scenario.kind is Kind.DRYER
    assert scenario.tick == 0.5
    assert [s.do for s in scenario.steps] == ["connect", "button"]  # sorted by at
    assert load_scenario(str(path)).name == "demo"


def test_equal_times_keep_file_order(tmp_path: Path):
    body = HEAD + '[[step]]\nat = 5\ndo = "button"\n[[step]]\nat = 5\ndo = "connect"\n'
    steps = load_scenario(write(tmp_path, body)).steps
    assert [s.do for s in steps] == ["button", "connect"]


def test_command_defaults_and_values(tmp_path: Path):
    body = HEAD + (
        '[[step]]\nat = 1\ndo = "command"\ncommand = "unlock"\n'
        'params = { displayName = "A" }\nttl = -5\n'
        '[[step]]\nat = 2\ndo = "command"\ncommand = "stop"\n'
    )
    first, second = load_scenario(write(tmp_path, body)).steps
    assert first.ttl == -5
    assert first.params == {"displayName": "A"}
    assert second.ttl == 60
    assert second.params is None


def error_for(tmp_path: Path, body: str, stem: str = "demo") -> str:
    with pytest.raises(ScenarioError) as exc:
        load_scenario(write(tmp_path, body, stem))
    return str(exc.value)


def test_unknown_top_level_key(tmp_path: Path):
    assert "demo.toml" in error_for(tmp_path, HEAD + "color = 1\n")


def test_unknown_step_key(tmp_path: Path):
    msg = error_for(
        tmp_path,
        HEAD + '[[step]]\nat = 0\ndo = "connect"\n[[step]]\nat = 1\ndo = "button"\nx = 1\n',
    )
    assert "demo.toml" in msg and "step 2" in msg and "x" in msg


def test_key_of_another_action_is_unknown(tmp_path: Path):
    msg = error_for(tmp_path, HEAD + '[[step]]\nat = 0\ndo = "connect"\ncode = "E_X"\n')
    assert "step 1" in msg


def test_unknown_action(tmp_path: Path):
    msg = error_for(tmp_path, HEAD + '[[step]]\nat = 0\ndo = "dance"\n')
    assert "demo.toml" in msg and "step 1" in msg and "dance" in msg


@pytest.mark.parametrize(
    "step",
    [
        'at = "5"\ndo = "connect"',
        'at = true\ndo = "connect"',
        "at = 1\ndo = 7",
        'at = -1\ndo = "connect"',
    ],
)
def test_wrong_types(tmp_path: Path, step: str):
    msg = error_for(tmp_path, HEAD + f"[[step]]\n{step}\n")
    assert "demo.toml" in msg and "step 1" in msg


def test_wrong_type_ttl_and_params(tmp_path: Path):
    base = HEAD + '[[step]]\nat = 1\ndo = "command"\ncommand = "stop"\n'
    assert "step 1" in error_for(tmp_path, base + 'ttl = "x"\n')
    assert "step 1" in error_for(tmp_path, base + 'params = "x"\n')
    assert "step 1" in error_for(tmp_path, base + "params = { a = { b = 1 } }\n")


def test_at_after_duration(tmp_path: Path):
    msg = error_for(
        tmp_path, HEAD + '[[step]]\nat = 100\ndo = "connect"\n[[step]]\nat = 100.5\ndo = "button"\n'
    )
    assert "demo.toml" in msg and "step 2" in msg


def test_fault_without_code(tmp_path: Path):
    msg = error_for(tmp_path, HEAD + '[[step]]\nat = 1\ndo = "fault"\n')
    assert "step 1" in msg and "code" in msg


def test_command_without_command(tmp_path: Path):
    msg = error_for(tmp_path, HEAD + '[[step]]\nat = 1\ndo = "command"\n')
    assert "step 1" in msg and "command" in msg


def test_unknown_command_name(tmp_path: Path):
    msg = error_for(tmp_path, HEAD + '[[step]]\nat = 1\ndo = "command"\ncommand = "explode"\n')
    assert "explode" in msg


def test_name_must_equal_file_stem(tmp_path: Path):
    msg = error_for(tmp_path, 'name = "other"\ndescription = "d"\nduration = 1\n')
    assert "demo.toml" in msg and "other" in msg


@pytest.mark.parametrize(
    "head",
    [
        'name = "demo"\nduration = 1\n',
        'name = "demo"\ndescription = "d"\n',
        'name = "demo"\ndescription = "d"\nduration = 0\n',
        'name = "demo"\ndescription = "d"\nduration = 5\ntick = 0\n',
        'name = "demo"\ndescription = "d"\nduration = 5\nkind = "toaster"\n',
        'name = "demo"\ndescription = "d"\nduration = "5"\n',
    ],
)
def test_bad_top_level_values(tmp_path: Path, head: str):
    assert "demo.toml" in error_for(tmp_path, head)


def test_invalid_toml(tmp_path: Path):
    assert "demo.toml" in error_for(tmp_path, "name = = 1")


def test_unknown_name_and_missing_file(tmp_path: Path):
    with pytest.raises(ScenarioError, match="available"):
        load_scenario("nope")
    with pytest.raises(ScenarioError, match="cannot read"):
        load_scenario(tmp_path / "missing.toml")
