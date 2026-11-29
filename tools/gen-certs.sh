#!/bin/sh
# Creates a private CA, a broker certificate, a backend client certificate
# and DEVICES device certificates. Runs inside the openssl container.
# Env: OUT_DIR (required), DEVICES (default 5), EXTRA_DNS (optional).
set -eu

OUT_DIR="${OUT_DIR:?OUT_DIR is not set}"
DEVICES="${DEVICES:-5}"
EXTRA_DNS="${EXTRA_DNS:-}"

CA_DAYS=3650
LEAF_DAYS=1825

case "$DEVICES" in
  ''|*[!0-9]*) echo "DEVICES must be a number from 1 to 9999" >&2; exit 1 ;;
esac
DEVICES=$(expr "$DEVICES" + 0)
if [ "$DEVICES" -lt 1 ] || [ "$DEVICES" -gt 9999 ]; then
  echo "DEVICES must be a number from 1 to 9999" >&2
  exit 1
fi
case "$EXTRA_DNS" in
  *[!A-Za-z0-9.-]*) echo "EXTRA_DNS may contain only letters, digits, dots and hyphens" >&2; exit 1 ;;
esac

mkdir -p "$OUT_DIR"
cd "$OUT_DIR"

TMP_FILES=""
cleanup() {
  # shellcheck disable=SC2086
  [ -z "$TMP_FILES" ] || rm -f $TMP_FILES
}
trap cleanup EXIT

# Names of all leaf certificates, in creation order.
LEAVES="mosquitto backend"
i=1
while [ "$i" -le "$DEVICES" ]; do
  LEAVES="$LEAVES $(printf 'sim-%04d' "$i")"
  i=$((i + 1))
done

# Expected SAN list of the broker certificate.
SAN="DNS:mosquitto, DNS:localhost"
if [ -n "$EXTRA_DNS" ]; then
  SAN="$SAN, DNS:$EXTRA_DNS"
fi

# Check the state of every file before writing anything.
if [ -e ca.crt ] && [ -e ca.key ]; then
  CA_STATE=present
elif [ ! -e ca.crt ] && [ ! -e ca.key ]; then
  CA_STATE=missing
else
  echo "ERROR: only one of ca.crt and ca.key exists in $OUT_DIR. Delete the other one or restore it." >&2
  exit 1
fi
for n in $LEAVES; do
  if { [ -e "$n.crt" ] && [ ! -e "$n.key" ]; } || { [ ! -e "$n.crt" ] && [ -e "$n.key" ]; }; then
    echo "ERROR: only one of $n.crt and $n.key exists in $OUT_DIR. Delete the other one or restore it." >&2
    exit 1
  fi
done
if [ -e mosquitto.crt ]; then
  have=$(openssl x509 -in mosquitto.crt -noout -ext subjectAltName | sed 1d | sed 's/^ *//')
  if [ "$have" != "$SAN" ]; then
    echo "ERROR: mosquitto.crt has SAN '$have' but '$SAN' was requested." >&2
    echo "To renew it, delete mosquitto.crt and mosquitto.key in $OUT_DIR and run again." >&2
    exit 1
  fi
fi

# Keys are made with mode 600. PKCS#8, not encrypted, so a device boots unattended.
new_key() {
  (umask 077; openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:prime256v1 -out "$1")
}

# Key identifiers (subjectKeyIdentifier, authorityKeyIdentifier) are required by
# strict verifiers such as Python 3.13.
if [ "$CA_STATE" = missing ]; then
  echo "Creating CA"
  TMP_FILES="$TMP_FILES ca.csr ca.ext"
  cat > ca.ext <<EXT
basicConstraints = critical, CA:TRUE, pathlen:0
keyUsage = critical, keyCertSign, cRLSign
subjectKeyIdentifier = hash
EXT
  new_key ca.key
  openssl req -new -key ca.key -subj "/CN=Laundry Platform Dev CA" -out ca.csr
  openssl x509 -req -in ca.csr -signkey ca.key -days "$CA_DAYS" -sha256 -extfile ca.ext -out ca.crt
else
  echo "CA kept"
fi

issue_leaf() {
  name=$1
  usage=$2
  san_line=$3
  echo "Creating $name"
  TMP_FILES="$TMP_FILES $name.csr $name.ext"
  {
    echo "basicConstraints = critical, CA:FALSE"
    echo "keyUsage = critical, digitalSignature"
    echo "subjectKeyIdentifier = hash"
    echo "authorityKeyIdentifier = keyid"
    echo "extendedKeyUsage = $usage"
    [ -z "$san_line" ] || echo "subjectAltName = $san_line"
  } > "$name.ext"
  new_key "$name.key"
  openssl req -new -key "$name.key" -subj "/CN=$name" -out "$name.csr"
  openssl x509 -req -in "$name.csr" -CA ca.crt -CAkey ca.key \
    -CAserial ca.srl -CAcreateserial \
    -days "$LEAF_DAYS" -sha256 -extfile "$name.ext" -out "$name.crt"
}

for n in $LEAVES; do
  if [ -e "$n.crt" ]; then
    echo "$n kept"
    continue
  fi
  case "$n" in
    mosquitto) issue_leaf "$n" serverAuth "$SAN" ;;
    *) issue_leaf "$n" clientAuth "" ;;
  esac
done

cleanup
TMP_FILES=""

# 1883 is the user mosquitto in the official image. On a Linux host your own user
# needs sudo to read this key. A copy of the certificates on another machine
# must have its owner set again there.
if ! { chown 1883:1883 mosquitto.key && chmod 600 mosquitto.key; }; then
  echo "ERROR: cannot give mosquitto.key to uid 1883. The broker cannot start without it." >&2
  exit 1
fi
echo "mosquitto.key is now owned by uid 1883, so the broker can read it."

echo "Verifying"
openssl verify -CAfile ca.crt -purpose sslserver -verify_hostname localhost mosquitto.crt
for n in $LEAVES; do
  [ "$n" = mosquitto ] && continue
  openssl verify -CAfile ca.crt -purpose sslclient "$n.crt"
done

echo "Files in $OUT_DIR:"
ls -1 | sort
echo "WARNING: ca.key and all *.key files are secrets and are never committed."
