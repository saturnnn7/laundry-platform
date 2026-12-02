import json
import logging
import queue
import shutil
import signal
import ssl
from pathlib import Path

import paho.mqtt.client as mqtt
import pytest
from conftest import Pki
from test_paho_client import StubClient

from laundry_sim.cli import main, stop_on_signals
from laundry_sim.clock import FakeClock
from laundry_sim.contracts import Contracts
from laundry_sim.fleet import build_fleet
from laundry_sim.machine import Kind
from laundry_sim.mqtt.factory import check_fleet_certs, make_paho_client_factory
from laundry_sim.mqtt.fake import FakeMqttClient
from laundry_sim.mqtt.paho_client import PahoClient
from laundry_sim.mqtt.realtime import RealtimeRunner
from laundry_sim.mqtt.settings import BrokerSettings, MqttConfigError

CONTRACTS = Contracts.load()
LOCATION = "5d1c1c3e-3f43-4a54-9a0e-2f1d8c0b7a11"


# check_fleet_certs


def test_complete_folder_passes(pki: Pki):
    check_fleet_certs(BrokerSettings(cert_dir=pki.dir), ["sim-0001", "sim-0002"])


def test_missing_device_files_are_named_with_the_folder(pki: Pki):
    (pki.dir / "sim-0002.key").unlink()
    with pytest.raises(MqttConfigError) as exc:
        check_fleet_certs(BrokerSettings(cert_dir=pki.dir), ["sim-0001", "sim-0002", "sim-0003"])
    text = str(exc.value)
    assert str(pki.dir) in text
    assert "sim-0002.key (missing)" in text
    assert "sim-0003.crt (missing)" in text and "sim-0003.key (missing)" in text
    assert "sim-0001" not in text.replace(str(pki.dir), "")
    assert "-Devices 3" in text


def test_directory_in_place_of_a_file_is_reported(pki: Pki):
    (pki.dir / "sim-0001.crt").unlink()
    (pki.dir / "sim-0001.crt").mkdir()
    with pytest.raises(MqttConfigError, match="not a regular file"):
        check_fleet_certs(BrokerSettings(cert_dir=pki.dir), ["sim-0001"])


def test_long_lists_are_cut_at_ten(tmp_path: Path):
    folder = tmp_path / "certs"
    folder.mkdir()
    (folder / "ca.crt").write_text("x")
    ids = [f"sim-{i:04d}" for i in range(1, 7)]  # 6 devices, 12 missing files
    with pytest.raises(MqttConfigError) as exc:
        check_fleet_certs(BrokerSettings(cert_dir=folder), ids)
    text = str(exc.value)
    assert text.count("(missing)") == 10
    assert "and 2 more" in text


def test_missing_ca_is_listed_once(tmp_path: Path):
    with pytest.raises(MqttConfigError) as exc:
        check_fleet_certs(BrokerSettings(cert_dir=tmp_path), ["sim-0001", "sim-0002"])
    assert str(exc.value).count("ca.crt (missing)") == 1


def test_bad_device_id_is_refused(pki: Pki):
    with pytest.raises(MqttConfigError):
        check_fleet_certs(BrokerSettings(cert_dir=pki.dir), ["x"])


# The paho factory


def test_factory_builds_a_paho_client_without_a_socket(pki: Pki, monkeypatch: pytest.MonkeyPatch):
    StubClient.instances = []
    monkeypatch.setattr(mqtt, "Client", StubClient)
    factory = make_paho_client_factory(BrokerSettings(cert_dir=pki.dir))
    client = factory("sim-0001")
    assert isinstance(client, PahoClient)
    (inner,) = StubClient.instances
    assert inner.init_kwargs["client_id"] == "sim-0001"
    context = next(c[1] for c in inner.calls if c[0] == "tls_set_context")
    assert isinstance(context, ssl.SSLContext)
    assert context.verify_mode == ssl.CERT_REQUIRED and context.check_hostname
    assert [c[0] for c in inner.calls] == ["tls_set_context"]  # nothing connected


def test_factory_rejects_a_device_without_files(pki: Pki, monkeypatch: pytest.MonkeyPatch):
    monkeypatch.setattr(mqtt, "Client", StubClient)
    factory = make_paho_client_factory(BrokerSettings(cert_dir=pki.dir))
    with pytest.raises(MqttConfigError, match="sim-0009"):
        factory("sim-0009")


# The CLI against fake clients


SHORT = (
    'name = "short"\ndescription = "d"\nduration = 0.05\n'
    '[[step]]\nat = 0\ndo = "connect"\n'
    '[[step]]\nat = 0.01\ndo = "command"\ncommand = "showCode"\n'
    'params = { code = "7K2M9X", validUntil = { in_sec = 60 } }\n'
)


@pytest.fixture
def short(tmp_path: Path) -> Path:
    path = tmp_path / "short.toml"
    path.write_text(SHORT, encoding="utf-8", newline="\n")
    return path


class Fakes:
    """Fake clients for the CLI and a wait hook that connects them on the first call."""

    def __init__(self, refuse_subscription: bool = False, connect: bool = True) -> None:
        self.clients: dict[str, FakeMqttClient] = {}
        self.refuse = refuse_subscription
        self.connect = connect
        self.calls = 0

    def factory(self, device_id: str) -> FakeMqttClient:
        return self.clients.setdefault(device_id, FakeMqttClient())

    def wait(self, events: queue.Queue, timeout: float):
        self.calls += 1
        if self.calls == 1 and self.connect:
            for device_id, client in self.clients.items():
                client.simulate_connect()
                if self.refuse:
                    client.simulate_subscribe_result(f"v1/{LOCATION}/{device_id}/cmd", False)
        try:
            return events.get_nowait()
        except queue.Empty:
            return None


def real(capsys, fakes: Fakes, *argv: str, hook_wait=True):
    code = main(
        ["run", *argv, "--location-id", LOCATION],
        client_factory=fakes.factory,
        wait=fakes.wait if hook_wait else None,
    )
    captured = capsys.readouterr()
    return code, captured.out, captured.err


def acks(client: FakeMqttClient) -> list[dict]:
    return [json.loads(p) for t, p, _, _ in client.published if t.endswith("/cmd/ack")]


def test_real_run_exits_0_and_prints_the_summary(capsys, short: Path):
    fakes = Fakes()
    code, out, err = real(capsys, fakes, str(short), "--devices", "2")
    assert code == 0
    lines = out.strip().splitlines()
    assert len(lines) == 1 and lines[0].startswith("ended_by=scenario_end published=")
    assert "reconnects=0" in lines[0]
    assert sorted(fakes.clients) == ["sim-0001", "sim-0002"]
    for client in fakes.clients.values():
        assert client.disconnected_cleanly
        assert [a["status"] for a in acks(client)] == ["ok"]
    assert err == ""


def test_no_scripted_commands_reaches_the_runner(capsys, short: Path):
    fakes = Fakes()
    code, _, _ = real(capsys, fakes, str(short), "--no-scripted-commands")
    assert code == 0
    assert acks(fakes.clients["sim-0001"]) == []


def test_connect_timeout_exits_2_with_a_hint(capsys, short: Path):
    fakes = Fakes(connect=False)
    code, out, err = real(capsys, fakes, str(short), "--connect-timeout", "0.05")
    assert code == 2
    assert out.startswith("ended_by=connect_timeout")
    assert "certificates" in err and "broker address" in err


def test_subscription_refused_exits_2_with_a_hint(capsys, short: Path):
    fakes = Fakes(refuse_subscription=True)
    code, out, err = real(capsys, fakes, str(short))
    assert code == 2
    assert out.startswith("ended_by=subscription_refused")
    assert "ACL" in err and "--location-id" in err


def test_invalid_message_in_a_real_run_exits_1(capsys, short: Path, tmp_path: Path):
    schemas = tmp_path / "schemas"
    shutil.copytree(CONTRACTS.schema_dir, schemas)
    path = schemas / "telemetry.schema.json"
    schema = json.loads(path.read_text(encoding="utf-8"))
    schema["required"].append("extraField")
    path.write_text(json.dumps(schema), encoding="utf-8")
    fakes = Fakes()
    code, out, err = real(capsys, fakes, str(short), "--schema-dir", str(schemas))
    assert code == 1
    assert "extraField" in err
    assert fakes.clients["sim-0001"].disconnected_cleanly


def test_keyboard_interrupt_is_a_graceful_stop(capsys, short: Path):
    fakes = Fakes()

    def wait(events, timeout):
        fakes.calls += 1
        if fakes.calls == 1:
            for client in fakes.clients.values():
                client.simulate_connect()
            return None
        raise KeyboardInterrupt

    code = main(
        ["run", str(short), "--location-id", LOCATION], client_factory=fakes.factory, wait=wait
    )
    out = capsys.readouterr().out
    assert code == 0
    assert "stopped" in out
    assert fakes.clients["sim-0001"].disconnected_cleanly


def test_missing_cert_folder_exits_2(capsys, tmp_path: Path):
    code, out, err = run_main(capsys, "run", "idle", "--cert-dir", str(tmp_path / "none"))
    assert (code, out) == (2, "")
    assert "certificate files are missing" in err


@pytest.mark.parametrize("host", ["127.0.0.1", "::1", "10.0.0.5"])
def test_ip_host_exits_2(capsys, host: str):
    code, out, err = run_main(capsys, "run", "idle", "--host", host)
    assert (code, out) == (2, "")
    assert "host name such as localhost" in err


@pytest.mark.parametrize("port", ["0", "70000", "x"])
def test_bad_port_exits_2(capsys, port: str):
    code, out, _ = run_main(capsys, "run", "idle", "--port", port)
    assert (code, out) == (2, "")


def test_bad_connect_timeout_exits_2(capsys):
    assert run_main(capsys, "run", "idle", "--connect-timeout", "0")[0] == 2


def test_dry_run_ignores_the_broker_options(capsys):
    code, out, _ = run_main(capsys, "run", "idle", "--dry-run", "--host", "broker.example.org")
    assert code == 0 and out


def test_verbose_logs_info_to_stderr(capsys):
    main(["run", "idle", "--dry-run", "--verbose"])
    logging.getLogger("laundry_sim.test").info("visible")
    assert "visible" in capsys.readouterr().err
    main(["run", "idle", "--dry-run"])
    logging.getLogger("laundry_sim.test").info("hidden")
    logging.getLogger("laundry_sim.test").warning("shown")
    err = capsys.readouterr().err
    assert "hidden" not in err and "shown" in err


def run_main(capsys, *argv: str):
    code = main(list(argv))
    captured = capsys.readouterr()
    return code, captured.out, captured.err


# Signals


class StopRecorder:
    def __init__(self) -> None:
        self.stops = 0

    def request_stop(self) -> None:
        self.stops += 1


def test_signal_requests_a_stop_and_restores_handlers():
    before = {n: signal.getsignal(n) for n in (signal.SIGINT, signal.SIGTERM)}
    recorder = StopRecorder()
    with stop_on_signals(recorder):  # type: ignore[arg-type]
        assert signal.getsignal(signal.SIGINT) is not before[signal.SIGINT]
        signal.raise_signal(signal.SIGINT)
        assert recorder.stops == 1
        # The handler is gone after the first signal: a second Ctrl-C is a normal interrupt.
        assert signal.getsignal(signal.SIGINT) == before[signal.SIGINT]
    assert {n: signal.getsignal(n) for n in before} == before


def test_sigterm_also_stops():
    recorder = StopRecorder()
    with stop_on_signals(recorder):  # type: ignore[arg-type]
        signal.raise_signal(signal.SIGTERM)
    assert recorder.stops == 1


def test_signal_stops_a_running_runner_gracefully(tmp_path: Path):
    clock = FakeClock()
    fleet = build_fleet(1, Kind.WASHER, 1, LOCATION, clock, CONTRACTS, 1.0)
    clients: dict[str, FakeMqttClient] = {}
    calls = 0

    def wait(events, timeout):
        nonlocal calls
        calls += 1
        if calls == 1:
            clients["sim-0001"].simulate_connect()
        if calls == 4:
            signal.raise_signal(signal.SIGINT)
        try:
            return events.get_nowait()
        except queue.Empty:
            clock.advance(timeout)
            return None

    runner = RealtimeRunner(
        client_factory=lambda device_id: clients.setdefault(device_id, FakeMqttClient()),
        devices=fleet.devices,
        broker=BrokerSettings(cert_dir=tmp_path),
        clock=clock,
        rng=fleet.runner_rng,
        wait=wait,
    )
    with stop_on_signals(runner):
        result = runner.run()
    assert result.ended_by == "stopped"
    client = clients["sim-0001"]
    assert client.disconnected_cleanly
    assert json.loads(client.published[-1][1])["state"] == "offline"
