"""Command line: list scenarios and run them.

Only dry runs exist for now: they print the messages to stdout. Everything
about the run itself (summary, errors) goes to stderr, so stdout stays a clean
stream of JSON lines.
"""

import argparse
import sys
from collections.abc import Sequence
from pathlib import Path

from laundry_sim import __version__
from laundry_sim.clock import FakeClock
from laundry_sim.contracts import ContractError, Contracts
from laundry_sim.fleet import MAX_DEVICES, build_fleet
from laundry_sim.machine import Kind
from laundry_sim.messages import Message
from laundry_sim.publisher import StdoutPublisher
from laundry_sim.runner import run_scenario
from laundry_sim.scenarios import ScenarioError, list_scenarios, load_scenario

EXIT_OK = 0
EXIT_INVALID_MESSAGE = 1
EXIT_USAGE = 2


def _devices(text: str) -> int:
    try:
        value = int(text)
    except ValueError:
        raise argparse.ArgumentTypeError(f"not an integer: {text!r}") from None
    if not 1 <= value <= MAX_DEVICES:
        raise argparse.ArgumentTypeError(f"must be between 1 and {MAX_DEVICES}")
    return value


def _speed(text: str) -> float:
    try:
        value = float(text)
    except ValueError:
        raise argparse.ArgumentTypeError(f"not a number: {text!r}") from None
    if not value > 0:
        raise argparse.ArgumentTypeError("must be above 0")
    return value


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="laundry-sim",
        description="Device simulator for the laundry platform.",
    )
    parser.add_argument("--version", action="version", version=__version__)
    sub = parser.add_subparsers(dest="command", required=True, metavar="COMMAND")

    sub.add_parser("list", help="list the shipped scenarios")

    run = sub.add_parser("run", help="run a scenario")
    run.add_argument("scenario", metavar="SCENARIO", help="a shipped name or a .toml path")
    run.add_argument("--dry-run", action="store_true", help="print messages instead of sending")
    run.add_argument("--devices", type=_devices, default=1, metavar="N")
    run.add_argument("--seed", type=int, default=0, metavar="S")
    run.add_argument("--speed", type=_speed, default=1.0, metavar="X")
    run.add_argument("--kind", choices=[k.value for k in Kind], help="override the scenario kind")
    run.add_argument("--location-id", metavar="UUID")
    run.add_argument("--schema-dir", type=Path, metavar="PATH")
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    """Run the command line and return the exit code."""
    try:
        args = build_parser().parse_args(argv)
    except SystemExit as exc:  # argparse exits for --help, --version and usage errors
        return exc.code if isinstance(exc.code, int) else EXIT_USAGE
    if args.command == "list":
        return _list()
    return _run(args)


def _list() -> int:
    for name in list_scenarios():
        print(f"{name} - {load_scenario(name).description}")
    return EXIT_OK


def _error(message: str) -> None:
    print(f"error: {message}", file=sys.stderr)


def _run(args: argparse.Namespace) -> int:
    if not args.dry_run:
        _error("only --dry-run is available until the MQTT publisher exists")
        return EXIT_USAGE
    try:
        scenario = load_scenario(args.scenario)
        contracts = Contracts.load(args.schema_dir)
        clock = FakeClock()
        fleet = build_fleet(
            args.devices,
            Kind(args.kind or scenario.kind),
            args.seed,
            args.location_id,
            clock,
            contracts,
            args.speed,
        )
    except (ScenarioError, ContractError, ValueError) as exc:
        _error(str(exc))
        return EXIT_USAGE

    publisher = StdoutPublisher()
    emitted = 0

    def emit(message: Message) -> None:
        nonlocal emitted
        publisher.publish(message)
        emitted += 1

    try:
        run_scenario(scenario, fleet.devices, clock, fleet.runner_rng, emit)
    except ContractError as exc:
        _error(str(exc))
        return EXIT_INVALID_MESSAGE
    finally:
        publisher.close()
    print(f"emitted {emitted} messages for {len(fleet.devices)} devices", file=sys.stderr)
    return EXIT_OK
