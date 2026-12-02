"""Builds the real MQTT clients of a fleet from the certificate folder."""

import os
from collections.abc import Callable, Sequence

from laundry_sim.mqtt.client import ClientConfig, MqttClient
from laundry_sim.mqtt.paho_client import PahoClient
from laundry_sim.mqtt.settings import BrokerSettings, DeviceCerts, MqttConfigError
from laundry_sim.mqtt.tls import build_ssl_context

MAX_LISTED_FILES = 10


def check_fleet_certs(settings: BrokerSettings, device_ids: Sequence[str]) -> None:
    """Check the certificate files of every device before anything connects.

    Raises one MqttConfigError that lists every missing or unusable file (the
    first 10, then a count), so a whole fleet is fixed in one go.
    """
    problems: list[str] = []
    seen: set = set()
    for device_id in device_ids:
        certs = DeviceCerts.for_device(settings.cert_dir, device_id)
        for path in (certs.ca, certs.cert, certs.key):
            if path in seen:
                continue
            seen.add(path)
            if not path.exists():
                problems.append(f"{path.name} (missing)")
            elif not path.is_file():
                problems.append(f"{path.name} (not a regular file)")
            elif not os.access(path, os.R_OK):
                problems.append(f"{path.name} (not readable)")
    if not problems:
        return
    shown = ", ".join(problems[:MAX_LISTED_FILES])
    more = len(problems) - MAX_LISTED_FILES
    if more > 0:
        shown += f" and {more} more"
    raise MqttConfigError(
        f"certificate files are missing or unusable in {settings.cert_dir}: {shown}; "
        rf"run .\tools\gen-certs.ps1 -Devices {len(device_ids)} from the repository root"
    )


def make_paho_client_factory(settings: BrokerSettings) -> Callable[[str], MqttClient]:
    """Return a function that makes the mTLS client of one device. It opens no socket."""

    def factory(device_id: str) -> MqttClient:
        certs = DeviceCerts.for_device(settings.cert_dir, device_id)
        certs.check()
        context = build_ssl_context(certs)
        return PahoClient(client_id=device_id, ssl_context=context, config=ClientConfig())

    return factory
