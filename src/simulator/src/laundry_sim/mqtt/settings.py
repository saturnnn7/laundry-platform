"""Broker settings and the certificate files of a device.

Devices use mutual TLS: each one has its own certificate, and the broker is
checked against the private CA. The files live in the git-ignored certs folder
at the repository root (see tools/gen-certs.ps1), or in another folder.
"""

import ipaddress
import os
import re
from dataclasses import dataclass, field
from pathlib import Path

CERT_DIR_ENV = "LAUNDRY_SIM_CERT_DIR"

_DEVICE_ID_RE = re.compile(r"^[A-Za-z0-9_-]{3,64}$")
_GEN_CERTS_HINT = r"run .\tools\gen-certs.ps1 -Devices N from the repository root"


class MqttConfigError(Exception):
    """Broker settings or certificate files are wrong or missing."""


def default_cert_dir() -> Path:
    """The certificate folder: the environment variable, else certs/ in the repository."""
    value = os.environ.get(CERT_DIR_ENV)
    if value:
        return Path(value)
    # settings.py -> mqtt -> laundry_sim -> src -> simulator -> src -> repository root
    return Path(__file__).resolve().parents[5] / "certs"


@dataclass(frozen=True, slots=True)
class BrokerSettings:
    """Where the broker is. The host must be a name, never an IP address."""

    host: str = "localhost"
    port: int = 8883
    cert_dir: Path = field(default_factory=default_cert_dir)

    def __post_init__(self) -> None:
        if not isinstance(self.host, str) or not self.host.strip():
            raise MqttConfigError("broker host must not be empty")
        try:
            ipaddress.ip_address(self.host.strip("[]"))
        except ValueError:
            pass
        else:
            raise MqttConfigError(
                f"broker host {self.host!r} is an IP address; the broker certificate has "
                "no IP address entry, so use a host name such as localhost"
            )
        if isinstance(self.port, bool) or not isinstance(self.port, int):
            raise MqttConfigError(f"broker port must be an integer, got {self.port!r}")
        if not 1 <= self.port <= 65535:
            raise MqttConfigError(f"broker port must be between 1 and 65535, got {self.port}")


@dataclass(frozen=True, slots=True)
class DeviceCerts:
    """Paths of the CA certificate and of one device certificate and key."""

    ca: Path
    cert: Path
    key: Path

    @classmethod
    def for_device(cls, cert_dir: Path, device_id: str) -> "DeviceCerts":
        """Layout: <dir>/ca.crt, <dir>/<deviceId>.crt, <dir>/<deviceId>.key."""
        if not isinstance(device_id, str) or _DEVICE_ID_RE.fullmatch(device_id) is None:
            raise MqttConfigError(
                f"device id does not match {_DEVICE_ID_RE.pattern}: {device_id!r}"
            )
        return cls(
            cert_dir / "ca.crt", cert_dir / f"{device_id}.crt", cert_dir / f"{device_id}.key"
        )

    def check(self) -> None:
        """Raise MqttConfigError naming every file that is missing or not a regular file."""
        problems: list[str] = []
        device_file_missing = False
        for label, path in (
            ("CA certificate", self.ca),
            ("certificate", self.cert),
            ("key", self.key),
        ):
            if not path.exists():
                problems.append(f"{label} not found: {path}")
                device_file_missing = device_file_missing or path is not self.ca
            elif not path.is_file():
                problems.append(f"{label} is not a regular file: {path}")
        if problems:
            hint = f"; {_GEN_CERTS_HINT}" if device_file_missing else ""
            raise MqttConfigError("; ".join(problems) + hint)
