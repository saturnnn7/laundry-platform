"""Command line: list scenarios and run them.

`run --dry-run` prints the messages to stdout as JSON lines. Without it the
scenario runs against the MQTT broker with one mutual-TLS client per device.
Everything about the run itself (errors, hints) goes to stderr.

There is no option that turns off certificate or host name verification.
"""

import argparse
import logging
import signal
import sys
from collections.abc import Callable, Iterator, Sequence
from contextlib import contextmanager
from pathlib import Path

from laundry_sim import __version__
from laundry_sim.clock import FakeClock, SystemClock
from laundry_sim.contracts import ContractError, Contracts
from laundry_sim.fleet import MAX_DEVICES, build_fleet
from laundry_sim.machine import Kind
from laundry_sim.messages import Message
from laundry_sim.mqtt.client import MqttClient
from laundry_sim.mqtt.factory import check_fleet_certs, make_paho_client_factory
from laundry_sim.mqtt.realtime import RealtimeRunner, RunResult, WaitFn, wait_on_queue
from laundry_sim.mqtt.settings import BrokerSettings, MqttConfigError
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


def _positive_seconds(text: str) -> float:
    return _speed(text)


def _port(text: str) -> int:
    try:
        value = int(text)
    except ValueError:
        raise argparse.ArgumentTypeError(f"not an integer: {text!r}") from None
    if not 1 <= value <= 65535:
        raise argparse.ArgumentTypeError("must be between 1 and 65535")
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
    run.add_argument(
        "--host", metavar="NAME", help="broker host name, not an IP (default localhost)"
    )
    run.add_argument("--port", type=_port, metavar="PORT", help="broker port (default 8883)")
    run.add_argument(
        "--cert-dir", type=Path, metavar="PATH", help="folder with ca.crt and device files"
    )
    run.add_argument(
        "--no-scripted-commands", action="store_true", help="skip the command steps of the scenario"
    )
    run.add_argument(
        "--connect-timeout",
        type=_positive_seconds,
        default=30.0,
        metavar="SEC",
        help="give up if a device cannot connect in this time (default 30)",
    )
    run.add_argument("--verbose", action="store_true", help="log at INFO level to stderr")
    return parser


def main(
    argv: Sequence[str] | None = None,
    *,
    client_factory: Callable[[str], MqttClient] | None = None,
    wait: WaitFn | None = None,
) -> int:
    """Run the command line and return the exit code.

    `client_factory` and `wait` are hooks for tests, so they never touch the network.
    """
    try:
        args = build_parser().parse_args(argv)
    except SystemExit as exc:  # argparse exits for --help, --version and usage errors
        return exc.code if isinstance(exc.code, int) else EXIT_USAGE
    if args.command == "list":
        return _list()
    _configure_logging(args.verbose)
    if args.dry_run:
        return _run_dry(args)
    return _run_real(args, client_factory, wait)


def _list() -> int:
    for name in list_scenarios():
        print(f"{name} - {load_scenario(name).description}")
    return EXIT_OK


def _error(message: str) -> None:
    print(f"error: {message}", file=sys.stderr)


_HANDLER_MARK = "_laundry_sim_cli"


def _configure_logging(verbose: bool) -> None:
    """Send laundry_sim log records to stderr: WARNING and above, or INFO with --verbose."""
    logger = logging.getLogger("laundry_sim")
    for handler in list(logger.handlers):
        if getattr(handler, _HANDLER_MARK, False):
            logger.removeHandler(handler)
    handler = logging.StreamHandler(sys.stderr)
    setattr(handler, _HANDLER_MARK, True)
    handler.setFormatter(logging.Formatter("%(levelname)s %(name)s: %(message)s"))
    logger.addHandler(handler)
    logger.setLevel(logging.INFO if verbose else logging.WARNING)


@contextmanager
def stop_on_signals(runner: RealtimeRunner) -> Iterator[None]:
    """Turn the first SIGINT or SIGTERM into a graceful stop of the runner.

    The previous handlers come back at once after the first signal, so a second
    Ctrl-C raises KeyboardInterrupt as usual, and again when the block ends.
    """
    names = [name for name in ("SIGINT", "SIGTERM") if hasattr(signal, name)]
    previous: dict[int, object] = {}

    def restore() -> None:
        for number, handler in previous.items():
            signal.signal(number, handler)
        previous.clear()

    def on_signal(_number: int, _frame: object) -> None:
        restore()
        runner.request_stop()

    try:
        for name in names:
            number = getattr(signal, name)
            previous[number] = signal.signal(number, on_signal)
    except ValueError:  # not the main thread: no handlers can be installed
        restore()
    try:
        yield
    finally:
        restore()


def _run_dry(args: argparse.Namespace) -> int:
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


def _run_real(
    args: argparse.Namespace,
    client_factory: Callable[[str], MqttClient] | None,
    wait: WaitFn | None,
) -> int:
    try:
        scenario = load_scenario(args.scenario)
        contracts = Contracts.load(args.schema_dir)
        settings_args: dict = {}
        if args.host is not None:
            settings_args["host"] = args.host
        if args.port is not None:
            settings_args["port"] = args.port
        if args.cert_dir is not None:
            settings_args["cert_dir"] = args.cert_dir
        settings = BrokerSettings(**settings_args)
        clock = SystemClock()
        fleet = build_fleet(
            args.devices,
            Kind(args.kind or scenario.kind),
            args.seed,
            args.location_id,
            clock,
            contracts,
            args.speed,
        )
        factory = client_factory
        if factory is None:
            check_fleet_certs(settings, [d.device_id for d in fleet.devices])
            factory = make_paho_client_factory(settings)
        runner = RealtimeRunner(
            client_factory=factory,
            devices=fleet.devices,
            broker=settings,
            clock=clock,
            rng=fleet.runner_rng,
            scenario=scenario,
            apply_scripted_commands=not args.no_scripted_commands,
            connect_timeout_sec=args.connect_timeout,
            wait=wait if wait is not None else wait_on_queue,
        )
    except (ScenarioError, ContractError, MqttConfigError, ValueError) as exc:
        _error(str(exc))
        return EXIT_USAGE

    try:
        with stop_on_signals(runner):
            result = runner.run()
    except KeyboardInterrupt:
        # The runner has already shut down cleanly on its way out.
        print("ended_by=stopped (interrupted)")
        return EXIT_OK
    except ContractError as exc:
        _error(str(exc))
        return EXIT_INVALID_MESSAGE
    return _finish(result, args)


_ENDED_HINTS = {
    "connect_timeout": (
        "a device could not connect in {timeout:g} s; check the certificates (--cert-dir), "
        "the broker address (--host, --port) and that the broker is running"
    ),
    "subscription_refused": (
        "the broker refused a subscription to the command topic; check the broker ACL "
        "and that --location-id is the location the backend knows"
    ),
}


def _finish(result: RunResult, args: argparse.Namespace) -> int:
    print(
        f"ended_by={result.ended_by} published={result.messages_published} "
        f"commands={result.commands_received} reconnects={result.reconnects} "
        f"publish_errors={result.publish_errors} dropped={result.dropped_messages} "
        f"connect_failures={result.connect_failures}"
    )
    hint = _ENDED_HINTS.get(result.ended_by)
    if hint is None:
        return EXIT_OK
    _error(hint.format(timeout=args.connect_timeout))
    return EXIT_USAGE
