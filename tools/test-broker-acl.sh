#!/bin/sh
# Checks the mTLS and ACL rules of the running broker. Runs inside a container
# made from the broker image, with the real certificates in /certs and
# certificates of another CA in /rogue. No message is retained.
# Exit code: 0 all passed, 1 a case failed, 2 the test could not run.
set -eu

HOST=mosquitto
LOC=7b0e4c1a-5d2f-4a8e-9c3b-1f6a2d9e8b40
RUN=$(cat /proc/sys/kernel/random/uuid)
LIMIT=10       # seconds before any client is killed
SUB_WAIT=6     # seconds a subscriber collects messages
PASSED=0
FAILED=0

WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# A missing file must not look like a refused connection.
for f in /certs/ca.crt \
  /certs/backend.crt /certs/backend.key \
  /certs/sim-0001.crt /certs/sim-0001.key \
  /certs/sim-0002.crt /certs/sim-0002.key \
  /rogue/sim-0001.crt /rogue/sim-0001.key; do
  if [ ! -f "$f" ] || [ ! -r "$f" ]; then
    echo "ERROR: cannot read $f" >&2
    exit 2
  fi
done

# client PROGRAM IDENTITY ARGS...
client() {
  program=$1
  identity=$2
  shift 2
  timeout "$LIMIT" "$program" -h "$HOST" -p 8883 --cafile /certs/ca.crt \
    --cert "/certs/$identity.crt" --key "/certs/$identity.key" -q 1 "$@"
}

topic() {
  echo "v1/$LOC/$1/$2"
}

# publish IDENTITY TOPIC PAYLOAD
# A failed publish is remembered: "not delivered" proves nothing if it was never sent.
publish() {
  client mosquitto_pub "$1" -t "$2" -m "$3" >>"$WORK/errors" 2>&1 || PUBLISH_OK=0
}

# subscribe IDENTITY -t TOPIC...
subscribe() {
  PUBLISH_OK=1
  : >"$WORK/errors"
  : >"$WORK/received"
  identity=$1
  shift
  client mosquitto_sub "$identity" -v -W "$SUB_WAIT" "$@" >"$WORK/received" 2>>"$WORK/errors" &
  SUB_PID=$!
  sleep 2
}

collect() {
  wait "$SUB_PID" || true
}

received() {
  grep -Fxq -- "$1 $2" "$WORK/received"
}

pass() {
  PASSED=$((PASSED + 1))
  echo "PASS  $1"
}

fail() {
  FAILED=$((FAILED + 1))
  echo "FAIL  $1"
}

show_received() {
  if [ -s "$WORK/received" ]; then
    sed 's/^/      received: /' "$WORK/received"
  else
    echo "      received: nothing"
  fi
  # "Timed out" is how every subscriber ends after SUB_WAIT, not an error.
  sed -e '/^Timed out$/d' -e 's/^/      client: /' "$WORK/errors"
}

# expect_delivered NAME TOPIC PAYLOAD [TOPIC PAYLOAD]...
expect_delivered() {
  name=$1
  shift
  ok=$PUBLISH_OK
  while [ "$#" -ge 2 ]; do
    received "$1" "$2" || ok=0
    shift 2
  done
  if [ "$ok" = 1 ]; then
    pass "$name"
  else
    fail "$name"
    show_received
  fi
}

# expect_blocked NAME CONTROL_TOPIC CONTROL FORBIDDEN_TOPIC FORBIDDEN
# The control message must arrive, otherwise the test itself is broken.
expect_blocked() {
  if [ "$PUBLISH_OK" = 1 ] && received "$2" "$3" && ! received "$4" "$5"; then
    pass "$1"
  else
    fail "$1"
    show_received
  fi
}

# expect_refused NAME REQUIRED_TEXT MOSQUITTO_PUB_ARGS...
expect_refused() {
  name=$1
  text=$2
  shift 2
  rc=0
  out=$(timeout "$LIMIT" mosquitto_pub -h "$HOST" -q 1 "$@" 2>&1) || rc=$?
  case "$rc" in
    0) fail "$name"; echo "      the client was accepted" ;;
    124|137|143) fail "$name"; echo "      timed out instead of being refused" ;;
    *)
      if printf '%s\n' "$out" | grep -qi -- "$text"; then
        pass "$name"
      else
        fail "$name"
        echo "      unexpected error"
      fi
      ;;
  esac
  printf '%s\n' "$out" | head -n 1 | sed 's/^/      client: /'
}

# 0. Sanity
if ! out=$(client mosquitto_pub backend -t "$(topic sim-0001 cmd)" -m "$RUN case0" 2>&1); then
  echo "ERROR: the backend cannot publish. The broker is not ready or the certificates are missing." >&2
  printf '%s\n' "$out" >&2
  exit 2
fi
pass "0 backend connects and publishes"

# 1 and 2. Connections that must be refused
expect_refused "1 no client certificate is refused" "error" \
  -p 8883 --cafile /certs/ca.crt -t "$(topic sim-0001 telemetry)" -m "$RUN case1"

expect_refused "2 certificate of another CA is refused" "error" \
  -p 8883 --cafile /certs/ca.crt --cert /rogue/sim-0001.crt --key /rogue/sim-0001.key \
  -t "$(topic sim-0001 telemetry)" -m "$RUN case2"

# 3. A device publishes to its own channels
t1=$(topic sim-0001 telemetry)
t2=$(topic sim-0001 event)
t3=$(topic sim-0001 status)
t4=$(topic sim-0001 cmd/ack)
subscribe backend -t "$t1" -t "$t2" -t "$t3" -t "$t4"
publish sim-0001 "$t1" "$RUN case3-telemetry"
publish sim-0001 "$t2" "$RUN case3-event"
publish sim-0001 "$t3" "$RUN case3-status"
publish sim-0001 "$t4" "$RUN case3-ack"
collect
expect_delivered "3 device publishes to its own four channels" \
  "$t1" "$RUN case3-telemetry" "$t2" "$RUN case3-event" \
  "$t3" "$RUN case3-status" "$t4" "$RUN case3-ack"

# 4. A device cannot publish as another device
other=$(topic sim-0002 telemetry)
subscribe backend -t "$other"
publish sim-0001 "$other" "$RUN case4-forbidden"
publish sim-0002 "$other" "$RUN case4-control"
collect
expect_blocked "4 device cannot publish another device's telemetry" \
  "$other" "$RUN case4-control" "$other" "$RUN case4-forbidden"

# 5. A device cannot read the commands of another device
own=$(topic sim-0001 cmd)
other=$(topic sim-0002 cmd)
subscribe sim-0001 -t "$other" -t "$own"
publish backend "$other" "$RUN case5-forbidden"
publish backend "$own" "$RUN case5-control"
collect
expect_blocked "5 device cannot read another device's commands" \
  "$own" "$RUN case5-control" "$other" "$RUN case5-forbidden"

# 6. A device cannot send commands
subscribe sim-0002 -t "$other"
publish sim-0001 "$other" "$RUN case6-forbidden"
publish backend "$other" "$RUN case6-control"
collect
expect_blocked "6 device cannot send a command to another device" \
  "$other" "$RUN case6-control" "$other" "$RUN case6-forbidden"

# 7. The backend sends a command
subscribe sim-0001 -t "$own"
publish backend "$own" "$RUN case7"
collect
expect_delivered "7 backend command reaches the device" "$own" "$RUN case7"

# 8. No plain listener
expect_refused "8 plain MQTT on 1883 is refused" "refused" \
  -p 1883 -t "$(topic sim-0001 telemetry)" -m "$RUN case8"

echo "$PASSED passed, $FAILED failed"
[ "$FAILED" -eq 0 ]
