"""The TLS context of a device client."""

import ssl

from laundry_sim.mqtt.settings import DeviceCerts, MqttConfigError


def build_ssl_context(certs: DeviceCerts) -> ssl.SSLContext:
    """Build a client context that always verifies the broker and always shows a certificate.

    Certificates are checked strictly (X.509 strict mode). Only the private CA in
    `certs.ca` is trusted; the system certificate store is not loaded. The broker
    certificate and its host name are always checked, and the device certificate is
    always presented. There is no parameter, option or environment variable that
    switches any of this off.
    """
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.verify_mode = ssl.CERT_REQUIRED
    context.check_hostname = True
    context.verify_flags |= ssl.VERIFY_X509_STRICT
    context.minimum_version = ssl.TLSVersion.TLSv1_2
    try:
        context.load_verify_locations(cafile=str(certs.ca))
    except (ssl.SSLError, OSError) as exc:
        raise MqttConfigError(
            f"cannot load CA certificate {certs.ca.name}: {_reason(exc)}"
        ) from exc
    try:
        context.load_cert_chain(certfile=str(certs.cert), keyfile=str(certs.key))
    except (ssl.SSLError, OSError) as exc:
        raise MqttConfigError(
            f"cannot load {certs.cert.name} and {certs.key.name}: {_reason(exc)}; "
            "check that the files are valid PEM and belong together"
        ) from exc
    return context


def _reason(exc: Exception) -> str:
    """Short error text without paths or key data."""
    if isinstance(exc, ssl.SSLError):
        return exc.reason or "TLS error"
    return type(exc).__name__
