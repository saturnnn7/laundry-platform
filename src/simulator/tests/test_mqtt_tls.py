import socket
import ssl
import threading
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path

import pytest
from conftest import Pki

from laundry_sim.mqtt.settings import DeviceCerts, MqttConfigError
from laundry_sim.mqtt.tls import build_ssl_context

TIMEOUT = 5.0


def certs_for(pki: Pki, device_id: str = "sim-0001") -> DeviceCerts:
    return DeviceCerts.for_device(pki.dir, device_id)


# Context settings


def test_context_always_verifies(pki: Pki):
    context = build_ssl_context(certs_for(pki))
    assert context.verify_mode == ssl.CERT_REQUIRED
    assert context.check_hostname is True
    assert context.minimum_version == ssl.TLSVersion.TLSv1_2
    default = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT).verify_flags
    assert context.verify_flags & ssl.VERIFY_X509_STRICT
    assert context.verify_flags & default == default  # nothing of the default is removed


def test_only_our_ca_is_trusted(pki: Pki):
    stats = build_ssl_context(certs_for(pki)).cert_store_stats()
    assert stats == {"x509": 1, "x509_ca": 1, "crl": 0}


def test_mismatching_key_is_refused(pki: Pki):
    certs = DeviceCerts(pki.ca, pki.dir / "sim-0001.crt", pki.dir / "sim-0002.key")
    with pytest.raises(MqttConfigError, match=r"sim-0001\.crt and sim-0002\.key"):
        build_ssl_context(certs)


def test_malformed_files_are_refused(pki: Pki, tmp_path: Path):
    junk = tmp_path / "junk.pem"
    junk.write_text("not a certificate")
    with pytest.raises(MqttConfigError, match="CA certificate"):
        build_ssl_context(DeviceCerts(junk, pki.dir / "sim-0001.crt", pki.dir / "sim-0001.key"))
    with pytest.raises(MqttConfigError, match="junk.pem"):
        build_ssl_context(DeviceCerts(pki.ca, junk, pki.dir / "sim-0001.key"))


def test_unreadable_files_are_refused(pki: Pki, tmp_path: Path):
    missing = tmp_path / "missing.crt"
    with pytest.raises(MqttConfigError):
        build_ssl_context(DeviceCerts(missing, pki.dir / "sim-0001.crt", pki.dir / "sim-0001.key"))
    with pytest.raises(MqttConfigError):
        build_ssl_context(DeviceCerts(pki.ca, missing, pki.dir / "sim-0001.key"))


def test_error_message_has_no_key_material(pki: Pki):
    certs = DeviceCerts(pki.ca, pki.dir / "sim-0001.crt", pki.dir / "sim-0002.key")
    with pytest.raises(MqttConfigError) as exc:
        build_ssl_context(certs)
    assert "PRIVATE KEY" not in str(exc.value)


# Loopback handshakes


class LoopbackServer:
    """A one-connection TLS server on 127.0.0.1 that requires a client certificate."""

    def __init__(self, server_pki: Pki, client_ca: Path) -> None:
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.minimum_version = ssl.TLSVersion.TLSv1_2
        context.load_cert_chain(server_pki.dir / "mosquitto.crt", server_pki.dir / "mosquitto.key")
        context.verify_mode = ssl.CERT_REQUIRED
        context.load_verify_locations(cafile=str(client_ca))
        self._context = context
        self.client_cn: str | None = None
        self.error: BaseException | None = None
        self._listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self._listener.settimeout(TIMEOUT)
        self._listener.bind(("127.0.0.1", 0))
        self._listener.listen(1)
        self.port: int = self._listener.getsockname()[1]
        self._thread = threading.Thread(target=self._serve, daemon=True)
        self._thread.start()

    def _serve(self) -> None:
        try:
            conn, _ = self._listener.accept()
        except OSError:
            return
        try:
            conn.settimeout(TIMEOUT)
            with self._context.wrap_socket(conn, server_side=True) as tls:
                cert = tls.getpeercert()
                for rdn in cert["subject"]:
                    for key, value in rdn:
                        if key == "commonName":
                            self.client_cn = value
                tls.sendall(b"ok")
                tls.recv(1)  # wait until the client closes
        except (OSError, ssl.SSLError) as exc:
            self.error = exc
        finally:
            conn.close()

    def close(self) -> None:
        self._listener.close()
        self._thread.join(TIMEOUT * 2)
        assert not self._thread.is_alive(), "server thread did not stop"


@contextmanager
def loopback(server_pki: Pki, client_ca: Path) -> Iterator[LoopbackServer]:
    server = LoopbackServer(server_pki, client_ca)
    try:
        yield server
    finally:
        server.close()


def client_read(context: ssl.SSLContext, port: int, server_hostname: str) -> bytes:
    """Connect, finish the handshake and read the greeting. Always closes the socket."""
    raw = socket.create_connection(("127.0.0.1", port), timeout=TIMEOUT)
    try:
        with context.wrap_socket(raw, server_hostname=server_hostname) as tls:
            return tls.recv(2)
    finally:
        raw.close()


def test_handshake_succeeds_and_server_sees_the_device(pki: Pki):
    context = build_ssl_context(certs_for(pki))
    with loopback(pki, pki.ca) as server:
        assert client_read(context, server.port, "localhost") == b"ok"
    assert server.error is None
    assert server.client_cn == "sim-0001"


def test_second_device_has_its_own_identity(pki: Pki):
    context = build_ssl_context(certs_for(pki, "sim-0002"))
    with loopback(pki, pki.ca) as server:
        assert client_read(context, server.port, "localhost") == b"ok"
    assert server.client_cn == "sim-0002"


def test_server_certificate_from_another_ca_is_refused(pki: Pki, other_pki: Pki):
    context = build_ssl_context(certs_for(pki))
    with loopback(other_pki, pki.ca) as server, pytest.raises(ssl.SSLCertVerificationError):
        client_read(context, server.port, "localhost")


def test_host_name_not_in_the_certificate_is_refused(pki: Pki):
    context = build_ssl_context(certs_for(pki))
    with loopback(pki, pki.ca) as server, pytest.raises(ssl.SSLCertVerificationError):
        client_read(context, server.port, "other.example")


def test_client_certificate_from_another_ca_is_refused_by_the_server(pki: Pki, other_pki: Pki):
    certs = DeviceCerts(pki.ca, other_pki.dir / "sim-0001.crt", other_pki.dir / "sim-0001.key")
    context = build_ssl_context(certs)
    with loopback(pki, pki.ca) as server:
        try:
            received = client_read(context, server.port, "localhost")
        except (ssl.SSLError, OSError):
            received = b""
    assert received != b"ok"
    assert isinstance(server.error, ssl.SSLError)
    assert server.client_cn is None
