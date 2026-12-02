"""Fixtures for the integration tests. They skip when the broker or certificates are missing."""

import socket
from collections.abc import Iterator

import pytest

from laundry_sim.contracts import Contracts
from laundry_sim.mqtt.settings import BrokerSettings, DeviceCerts

from .support import DeviceRun, Probe


def pytest_collection_modifyitems(items: list[pytest.Item]) -> None:
    for item in items:
        if "integration" in str(item.fspath).replace("\\", "/").split("/tests/")[-1]:
            item.add_marker(pytest.mark.integration)


@pytest.fixture(scope="session")
def broker() -> BrokerSettings:
    """Broker settings, or a skip when the certificates or the broker are not there."""
    settings = BrokerSettings()
    missing = []
    for name in ("sim-0001", "sim-0002", "backend"):
        try:
            DeviceCerts.for_device(settings.cert_dir, name).check()
        except Exception as exc:  # MqttConfigError: say which folder and files
            missing.append(str(exc))
    if missing:
        pytest.skip(f"certificates not available in {settings.cert_dir} (run tools/gen-certs.ps1)")
    try:
        socket.create_connection((settings.host, settings.port), timeout=1).close()
    except OSError:
        pytest.skip(f"no broker at {settings.host}:{settings.port} (start infra/compose)")
    return settings


@pytest.fixture(scope="session")
def contracts() -> Contracts:
    return Contracts.load()


@pytest.fixture
def probe(broker: BrokerSettings) -> Iterator[Probe]:
    instance = Probe(broker).start()
    try:
        yield instance
    finally:
        instance.close()


@pytest.fixture
def device_run(broker: BrokerSettings, contracts: Contracts) -> Iterator[DeviceRun]:
    run = DeviceRun(broker, contracts)
    try:
        yield run
    finally:
        if run._thread.is_alive():  # a failed test must not leave the runner behind
            run.runner.request_stop()
            run._thread.join(15)
