from pathlib import Path

import pytest

from laundry_sim.mqtt.settings import (
    CERT_DIR_ENV,
    BrokerSettings,
    DeviceCerts,
    MqttConfigError,
    default_cert_dir,
)

REPO_ROOT = Path(__file__).resolve().parents[3]


def test_defaults(monkeypatch: pytest.MonkeyPatch):
    monkeypatch.delenv(CERT_DIR_ENV, raising=False)
    settings = BrokerSettings()
    assert (settings.host, settings.port) == ("localhost", 8883)
    assert settings.cert_dir == REPO_ROOT / "certs"
    assert default_cert_dir() == REPO_ROOT / "certs"


def test_cert_dir_from_environment(monkeypatch: pytest.MonkeyPatch, tmp_path: Path):
    monkeypatch.setenv(CERT_DIR_ENV, str(tmp_path))
    assert default_cert_dir() == tmp_path
    assert BrokerSettings().cert_dir == tmp_path


def test_cert_dir_argument_wins(monkeypatch: pytest.MonkeyPatch, tmp_path: Path):
    monkeypatch.setenv(CERT_DIR_ENV, str(tmp_path / "env"))
    assert BrokerSettings(cert_dir=tmp_path / "arg").cert_dir == tmp_path / "arg"


def test_host_name_and_port_accepted():
    settings = BrokerSettings(host="broker.example.org", port=1)
    assert settings.host == "broker.example.org"
    assert BrokerSettings(port=65535).port == 65535


@pytest.mark.parametrize("host", ["127.0.0.1", "10.1.2.3", "::1", "[::1]", "2001:db8::1"])
def test_ip_literals_are_rejected(host: str):
    with pytest.raises(MqttConfigError, match="host name such as localhost"):
        BrokerSettings(host=host)


@pytest.mark.parametrize("host", ["", "   "])
def test_empty_host_is_rejected(host: str):
    with pytest.raises(MqttConfigError, match="empty"):
        BrokerSettings(host=host)


@pytest.mark.parametrize("port", [0, -1, 65536, 99999, "8883", 8883.0, True])
def test_bad_ports_are_rejected(port):
    with pytest.raises(MqttConfigError):
        BrokerSettings(port=port)


def test_device_cert_paths(tmp_path: Path):
    certs = DeviceCerts.for_device(tmp_path, "sim-0001")
    assert certs.ca == tmp_path / "ca.crt"
    assert certs.cert == tmp_path / "sim-0001.crt"
    assert certs.key == tmp_path / "sim-0001.key"


@pytest.mark.parametrize("bad", ["", "ab", "x" * 65, "sim/0001", "..", "sim 1", "sim.0001"])
def test_bad_device_id(tmp_path: Path, bad: str):
    with pytest.raises(MqttConfigError):
        DeviceCerts.for_device(tmp_path, bad)


def test_check_passes_when_files_exist(tmp_path: Path):
    for name in ("ca.crt", "sim-0001.crt", "sim-0001.key"):
        (tmp_path / name).write_text("x")
    DeviceCerts.for_device(tmp_path, "sim-0001").check()


def test_check_names_every_missing_file(tmp_path: Path):
    with pytest.raises(MqttConfigError) as exc:
        DeviceCerts.for_device(tmp_path, "sim-0007").check()
    text = str(exc.value)
    for name in ("ca.crt", "sim-0007.crt", "sim-0007.key"):
        assert name in text
    assert r".\tools\gen-certs.ps1 -Devices N" in text


def test_check_reports_only_what_is_missing(tmp_path: Path):
    (tmp_path / "ca.crt").write_text("x")
    (tmp_path / "sim-0001.crt").write_text("x")
    with pytest.raises(MqttConfigError) as exc:
        DeviceCerts.for_device(tmp_path, "sim-0001").check()
    text = str(exc.value)
    assert "sim-0001.key" in text
    assert "sim-0001.crt" not in text
    assert "gen-certs.ps1" in text


def test_check_reports_a_directory_in_place_of_a_file(tmp_path: Path):
    (tmp_path / "ca.crt").write_text("x")
    (tmp_path / "sim-0001.crt").mkdir()
    (tmp_path / "sim-0001.key").write_text("x")
    with pytest.raises(MqttConfigError) as exc:
        DeviceCerts.for_device(tmp_path, "sim-0001").check()
    assert "not a regular file" in str(exc.value)
    assert "sim-0001.crt" in str(exc.value)
    assert "not found" not in str(exc.value)
