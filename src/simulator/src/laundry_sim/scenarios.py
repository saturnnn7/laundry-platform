"""Scenarios: timed lists of device actions, stored as TOML data files.

A scenario file says what happens and when, in virtual seconds. The runner
(runner.py) plays it. Files are checked strictly so a typo fails at load time.
"""

import tomllib
from collections.abc import Mapping
from dataclasses import dataclass
from importlib import resources
from pathlib import Path
from typing import Any

from laundry_sim.machine import Kind

COMMAND_NAMES = frozenset(
    {"showCode", "showMessage", "unlock", "start", "stop", "lock", "setReportInterval"}
)
DEFAULT_TTL_SEC = 60.0
IN_SEC = "in_sec"

_NO_KEYS: frozenset[str] = frozenset()
_ACTION_KEYS: dict[str, frozenset[str]] = {
    "connect": _NO_KEYS,
    "disconnect": _NO_KEYS,
    "shutdown": _NO_KEYS,
    "button": _NO_KEYS,
    "open_door": _NO_KEYS,
    "close_door": _NO_KEYS,
    "clear_fault": _NO_KEYS,
    "fault": frozenset({"code"}),
    "command": frozenset({"command", "params", "ttl"}),
}
_TOP_KEYS = frozenset({"name", "description", "kind", "duration", "tick", "step"})


class ScenarioError(Exception):
    """A scenario file is missing or breaks the format."""


@dataclass(frozen=True, slots=True)
class Step:
    """One action at a time `at` (seconds from the start of the scenario)."""

    at: float
    do: str
    code: str | None = None
    command: str | None = None
    params: Mapping[str, Any] | None = None
    ttl: float = DEFAULT_TTL_SEC


@dataclass(frozen=True, slots=True)
class Scenario:
    name: str
    description: str
    kind: Kind
    duration: float
    tick: float
    steps: tuple[Step, ...]


def _is_number(value: object) -> bool:
    return isinstance(value, int | float) and not isinstance(value, bool)


def _parse_step(raw: object, where: str) -> Step:
    if not isinstance(raw, dict):
        raise ScenarioError(f"{where}: must be a table")
    do = raw.get("do")
    if not isinstance(do, str):
        raise ScenarioError(f"{where}: 'do' is required and must be a string")
    if do not in _ACTION_KEYS:
        raise ScenarioError(f"{where}: unknown action {do!r}")
    at = raw.get("at")
    if not _is_number(at) or at < 0:
        raise ScenarioError(f"{where}: 'at' is required and must be a number of 0 or more")
    unknown = set(raw) - {"at", "do"} - _ACTION_KEYS[do]
    if unknown:
        raise ScenarioError(f"{where}: unknown key(s) {sorted(unknown)} for action {do!r}")

    code = command = params = None
    ttl = DEFAULT_TTL_SEC
    if do == "fault":
        code = raw.get("code")
        if not isinstance(code, str) or not code:
            raise ScenarioError(f"{where}: 'code' is required and must be a string")
    elif do == "command":
        command = raw.get("command")
        if not isinstance(command, str):
            raise ScenarioError(f"{where}: 'command' is required and must be a string")
        if command not in COMMAND_NAMES:
            raise ScenarioError(f"{where}: unknown command {command!r}")
        params = raw.get("params")
        if params is not None:
            _check_params(params, where)
        if "ttl" in raw:
            ttl = raw["ttl"]
            if not _is_number(ttl):
                raise ScenarioError(f"{where}: 'ttl' must be a number")
    return Step(float(at), do, code, command, params, float(ttl))


def _check_params(params: object, where: str) -> None:
    if not isinstance(params, dict):
        raise ScenarioError(f"{where}: 'params' must be a table")
    for key, value in params.items():
        if isinstance(value, dict) and not (set(value) == {IN_SEC} and _is_number(value[IN_SEC])):
            raise ScenarioError(f"{where}: param {key!r} table must be exactly {{ in_sec = N }}")


def _parse(data: dict[str, Any], file_name: str, stem: str) -> Scenario:
    unknown = set(data) - _TOP_KEYS
    if unknown:
        raise ScenarioError(f"{file_name}: unknown key(s) {sorted(unknown)}")
    name = data.get("name")
    if name != stem:
        raise ScenarioError(f"{file_name}: name {name!r} must equal the file name {stem!r}")
    description = data.get("description")
    if not isinstance(description, str):
        raise ScenarioError(f"{file_name}: 'description' is required and must be a string")
    kind_text = data.get("kind", "washer")
    if kind_text not in ("washer", "dryer"):
        raise ScenarioError(f'{file_name}: \'kind\' must be "washer" or "dryer"')
    duration = data.get("duration")
    if not _is_number(duration) or duration <= 0:
        raise ScenarioError(f"{file_name}: 'duration' is required and must be above 0")
    tick = data.get("tick", 1.0)
    if not _is_number(tick) or tick <= 0:
        raise ScenarioError(f"{file_name}: 'tick' must be a number above 0")
    raw_steps = data.get("step", [])
    if not isinstance(raw_steps, list):
        raise ScenarioError(f"{file_name}: 'step' must be a list of tables")

    steps = []
    for number, raw in enumerate(raw_steps, start=1):
        step = _parse_step(raw, f"{file_name}: step {number}")
        if step.at > duration:
            raise ScenarioError(
                f"{file_name}: step {number}: 'at' {step.at} is after the duration {duration}"
            )
        steps.append(step)
    steps.sort(key=lambda s: s.at)  # stable: equal times keep file order
    return Scenario(name, description, Kind(kind_text), float(duration), float(tick), tuple(steps))


def _parse_text(text: str, file_name: str, stem: str) -> Scenario:
    try:
        data = tomllib.loads(text)
    except tomllib.TOMLDecodeError as exc:
        raise ScenarioError(f"{file_name}: not valid TOML: {exc}") from exc
    return _parse(data, file_name, stem)


def _packaged_dir() -> Any:
    return resources.files("laundry_sim") / "scenarios"


def list_scenarios() -> list[str]:
    """Names of the scenarios shipped with the package, sorted."""
    return sorted(
        entry.name.removesuffix(".toml")
        for entry in _packaged_dir().iterdir()
        if entry.name.endswith(".toml")
    )


def load_scenario(name_or_path: str | Path) -> Scenario:
    """Load a shipped scenario by name, or any .toml file by path."""
    if (
        isinstance(name_or_path, Path)
        or "/" in name_or_path
        or "\\" in name_or_path
        or (name_or_path.endswith(".toml"))
    ):
        path = Path(name_or_path)
        try:
            text = path.read_text(encoding="utf-8")
        except OSError as exc:
            raise ScenarioError(f"cannot read scenario file {path}: {exc}") from exc
        return _parse_text(text, path.name, path.stem)
    names = list_scenarios()
    if name_or_path not in names:
        raise ScenarioError(f"unknown scenario {name_or_path!r}; available: {', '.join(names)}")
    text = (_packaged_dir() / f"{name_or_path}.toml").read_text(encoding="utf-8")
    return _parse_text(text, f"{name_or_path}.toml", name_or_path)
