"""Throwaway certificates for the TLS tests. They exist only in tmp_path."""

from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from pathlib import Path

import pytest
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.x509.oid import ExtendedKeyUsageOID, NameOID

DEVICE_IDS = ("sim-0001", "sim-0002")


def _name(common_name: str) -> x509.Name:
    return x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, common_name)])


def _write(directory: Path, stem: str, cert: x509.Certificate, key: ec.EllipticCurvePrivateKey):
    (directory / f"{stem}.crt").write_bytes(cert.public_bytes(serialization.Encoding.PEM))
    (directory / f"{stem}.key").write_bytes(
        key.private_bytes(
            serialization.Encoding.PEM,
            serialization.PrivateFormat.PKCS8,
            serialization.NoEncryption(),
        )
    )


@dataclass(frozen=True)
class Pki:
    """A CA with a server certificate (mosquitto) and device certificates, in one folder."""

    dir: Path

    @property
    def ca(self) -> Path:
        return self.dir / "ca.crt"


def make_pki(directory: Path, ca_name: str = "Test CA") -> Pki:
    """Create ca.crt, mosquitto.crt/.key (SAN localhost) and the device files in `directory`."""
    directory.mkdir(parents=True, exist_ok=True)
    now = datetime.now(UTC) - timedelta(hours=1)
    later = now + timedelta(days=2)

    ca_key = ec.generate_private_key(ec.SECP256R1())
    ca_name_obj = _name(ca_name)
    ca_cert = (
        x509.CertificateBuilder()
        .subject_name(ca_name_obj)
        .issuer_name(ca_name_obj)
        .public_key(ca_key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now)
        .not_valid_after(later)
        .add_extension(x509.BasicConstraints(ca=True, path_length=None), critical=True)
        .add_extension(
            x509.KeyUsage(
                digital_signature=True,
                content_commitment=False,
                key_encipherment=False,
                data_encipherment=False,
                key_agreement=False,
                key_cert_sign=True,
                crl_sign=True,
                encipher_only=False,
                decipher_only=False,
            ),
            critical=True,
        )
        .add_extension(
            x509.SubjectKeyIdentifier.from_public_key(ca_key.public_key()), critical=False
        )
        .sign(ca_key, hashes.SHA256())
    )
    (directory / "ca.crt").write_bytes(ca_cert.public_bytes(serialization.Encoding.PEM))

    def leaf(common_name: str, usage, san: list[x509.GeneralName] | None):
        key = ec.generate_private_key(ec.SECP256R1())
        builder = (
            x509.CertificateBuilder()
            .subject_name(_name(common_name))
            .issuer_name(ca_cert.subject)
            .public_key(key.public_key())
            .serial_number(x509.random_serial_number())
            .not_valid_before(now)
            .not_valid_after(later)
            .add_extension(x509.BasicConstraints(ca=False, path_length=None), critical=True)
            .add_extension(
                x509.KeyUsage(
                    digital_signature=True,
                    content_commitment=False,
                    key_encipherment=False,
                    data_encipherment=False,
                    key_agreement=True,
                    key_cert_sign=False,
                    crl_sign=False,
                    encipher_only=False,
                    decipher_only=False,
                ),
                critical=True,
            )
            .add_extension(x509.ExtendedKeyUsage([usage]), critical=False)
            .add_extension(
                x509.SubjectKeyIdentifier.from_public_key(key.public_key()), critical=False
            )
            .add_extension(
                x509.AuthorityKeyIdentifier.from_issuer_public_key(ca_key.public_key()),
                critical=False,
            )
        )
        if san:
            builder = builder.add_extension(x509.SubjectAlternativeName(san), critical=False)
        return builder.sign(ca_key, hashes.SHA256()), key

    server_cert, server_key = leaf(
        "mosquitto", ExtendedKeyUsageOID.SERVER_AUTH, [x509.DNSName("localhost")]
    )
    _write(directory, "mosquitto", server_cert, server_key)
    for device_id in DEVICE_IDS:
        cert, key = leaf(device_id, ExtendedKeyUsageOID.CLIENT_AUTH, None)
        _write(directory, device_id, cert, key)
    return Pki(directory)


@pytest.fixture
def pki(tmp_path: Path) -> Pki:
    """Certificates in the layout of certs/, made fresh for each test."""
    return make_pki(tmp_path / "certs", "Test CA")


@pytest.fixture
def other_pki(tmp_path: Path) -> Pki:
    """A second CA, unrelated to `pki`, with its own server and device certificates."""
    return make_pki(tmp_path / "other", "Other CA")
