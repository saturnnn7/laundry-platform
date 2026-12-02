"""The broker enforces identity and ACL: what a device may not do."""

import queue
import secrets
import threading
from pathlib import Path

from laundry_sim.mqtt.client import ClientHandlers
from laundry_sim.mqtt.paho_client import PahoClient
from laundry_sim.mqtt.settings import BrokerSettings, DeviceCerts
from laundry_sim.mqtt.tls import build_ssl_context

from .support import LOCATION, WAIT_SEC, DeviceRun, Probe, tls_context_without_client_cert
from .test_device_on_broker import DEVICE, is_status


class RawClient:
    """A bare device client for ACL and identity checks."""

    def __init__(
        self, settings: BrokerSettings, certs: DeviceCerts | None = None, context=None
    ) -> None:
        if context is None:
            context = build_ssl_context(certs)
        self.client = PahoClient(client_id=f"raw-{secrets.token_hex(6)}", ssl_context=context)
        self.connected = threading.Event()
        self.events: queue.Queue[str] = queue.Queue()
        self.client.set_handlers(
            ClientHandlers(
                on_connect=self.connected.set,
                on_disconnect=lambda expected: self.events.put("disconnected"),
                on_failure=lambda reason: self.events.put("failure"),
            )
        )
        self.settings = settings

    def start(self) -> "RawClient":
        self.client.connect(self.settings.host, self.settings.port)
        return self

    def close(self) -> None:
        self.client.disconnect()


def test_a_device_cannot_publish_on_another_devices_topic(broker: BrokerSettings, probe: Probe):
    raw = RawClient(broker, DeviceCerts.for_device(broker.cert_dir, "sim-0001")).start()
    try:
        assert raw.connected.wait(WAIT_SEC), "the raw client did not connect"
        marker = secrets.token_hex(8)
        other = f"v1/{LOCATION}/sim-0002/telemetry"
        raw.client.publish(other, f'{{"marker":"{marker}"}}'.encode(), 1, False)
        assert raw.client.wait_for_publishes(WAIT_SEC)
        probe.expect_nothing(
            lambda s: isinstance(s.payload, dict) and s.payload.get("marker") == marker, 3.0
        )

        # Positive control: the same client may publish on its own topic.
        own_marker = secrets.token_hex(8)
        raw.client.publish(
            f"v1/{LOCATION}/sim-0001/telemetry", f'{{"marker":"{own_marker}"}}'.encode(), 1, False
        )
        probe.wait_for(
            lambda s: isinstance(s.payload, dict) and s.payload.get("marker") == own_marker,
            "the control publish on the device's own topic",
        )
    finally:
        raw.close()


def _never_connects(raw: RawClient) -> None:
    try:
        rejected = raw.events.get(timeout=WAIT_SEC)
    except queue.Empty:
        rejected = None
    assert rejected is not None, "the broker neither accepted nor visibly rejected the client"
    assert not raw.connected.wait(2.0), "a client with a wrong identity got connected"


def test_certificate_from_another_ca_is_refused(broker: BrokerSettings, tmp_path: Path):
    from conftest import make_pki

    rogue = make_pki(tmp_path / "rogue", "Rogue CA")
    real = DeviceCerts.for_device(broker.cert_dir, "sim-0001")
    certs = DeviceCerts(real.ca, rogue.dir / "sim-0001.crt", rogue.dir / "sim-0001.key")
    raw = RawClient(broker, certs).start()
    try:
        _never_connects(raw)
    finally:
        raw.close()


def test_a_client_without_a_certificate_is_refused(broker: BrokerSettings):
    real = DeviceCerts.for_device(broker.cert_dir, "sim-0001")
    raw = RawClient(broker, context=tls_context_without_client_cert(real.ca)).start()
    try:
        _never_connects(raw)
    finally:
        raw.close()


def test_retained_offline_status_after_a_clean_run(
    broker: BrokerSettings, probe: Probe, device_run: DeviceRun
):
    device_run.start()
    boot = device_run.boot_id
    probe.wait_for(lambda s: is_status(s, "online", boot), "status online")
    since = len(probe.seen)
    device_run.stop()
    probe.wait_for(lambda s: is_status(s, "offline"), "offline status", since=since)

    late = Probe(broker).start()
    try:
        retained = late.wait_for(
            lambda s: s.device_id == DEVICE and s.channel == "status", "the retained status"
        )
        assert retained.payload["state"] == "offline"
        assert retained.payload["deviceId"] == DEVICE
    finally:
        late.close()
