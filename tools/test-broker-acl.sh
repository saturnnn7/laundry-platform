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
CHANNELS="telemetry event status cmd/ack"   # written by devices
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

# expect_only NAME TOPIC CONTROL
# The control message must arrive and nothing else may.
expect_only() {
  if [ "$PUBLISH_OK" = 1 ] && received "$2" "$3" &&
    ! grep -Fxqv -- "$2 $3" "$WORK/received"; then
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

# publish_channels IDENTITY DEVICE LABEL
# One message to each device channel of DEVICE. The payload is "RUN LABEL-channel".
publish_channels() {
  for ch in $CHANNELS; do
    publish "$1" "$(topic "$2" "$ch")" "$RUN $3-$ch"
  done
}

# subscribe_channels IDENTITY DEVICE [-t TOPIC]...
subscribe_channels() {
  identity=$1
  device=$2
  shift 2
  for ch in $CHANNELS; do
    set -- "$@" -t "$(topic "$device" "$ch")"
  done
  subscribe "$identity" "$@"
}

# 4. A device cannot publish as another device
subscribe_channels backend sim-0002
publish_channels sim-0001 sim-0002 case4-forbidden
publish_channels sim-0002 sim-0002 case4-control
collect
for ch in $CHANNELS; do
  t=$(topic sim-0002 "$ch")
  expect_blocked "4 device cannot publish another device's $ch"     "$t" "$RUN case4-control-$ch" "$t" "$RUN case4-forbidden-$ch"
done

# 5. A device cannot read the commands of another device
own=$(topic sim-0001 cmd)
other=$(topic sim-0002 cmd)
subscribe sim-0001 -t "$other" -t "$own"
publish backend "$other" "$RUN case5-forbidden"
publish backend "$own" "$RUN case5-control"
collect
expect_blocked "5 device cannot read another device's commands" \
  "$own" "$RUN case5-control" "$other" "$RUN case5-forbidden"

# 6. A device cannot send commands, neither to others nor to itself
subscribe sim-0002 -t "$other"
publish sim-0001 "$other" "$RUN case6-forbidden"
publish backend "$other" "$RUN case6-control"
collect
expect_blocked "6 device cannot send a command to another device"   "$other" "$RUN case6-control" "$other" "$RUN case6-forbidden"

subscribe sim-0001 -t "$own"
publish sim-0001 "$own" "$RUN case6-self-forbidden"
publish backend "$own" "$RUN case6-self-control"
collect
expect_blocked "6 device cannot send a command to itself"   "$own" "$RUN case6-self-control" "$own" "$RUN case6-self-forbidden"

# 7. The backend sends a command
subscribe sim-0001 -t "$own"
publish backend "$own" "$RUN case7"
collect
expect_delivered "7 backend command reaches the device" "$own" "$RUN case7"

# 8. No plain listener
expect_refused "8 plain MQTT on 1883 is refused" "refused" \
  -p 1883 -t "$(topic sim-0001 telemetry)" -m "$RUN case8"

# 9. The backend cannot publish device channels
subscribe_channels backend sim-0001
publish_channels backend sim-0001 case9-forbidden
publish_channels sim-0001 sim-0001 case9-control
collect
for ch in $CHANNELS; do
  t=$(topic sim-0001 "$ch")
  expect_blocked "9 backend cannot publish a device's $ch"     "$t" "$RUN case9-control-$ch" "$t" "$RUN case9-forbidden-$ch"
done

# 10. A device cannot read device channels, not even its own
set -- -t "$own"
for ch in $CHANNELS; do
  set -- "$@" -t "$(topic sim-0002 "$ch")"
done
subscribe_channels sim-0001 sim-0001 "$@"
publish_channels sim-0001 sim-0001 case10-own
publish_channels sim-0002 sim-0002 case10-other
publish backend "$own" "$RUN case10-control"
collect
expect_only "10 device cannot read device channels" "$own" "$RUN case10-control"

# 11. Wildcard subscriptions deliver only the device's own commands
subscribe sim-0001 -t 'v1/#' -t 'v1/+/+/cmd' -t '#' -t "$own"
publish backend "$other" "$RUN case11-forbidden"
publish backend "$own" "$RUN case11-control"
collect
expect_only "11 wildcard subscriptions do not leak" "$own" "$RUN case11-control"

# 12. Broker internals. The topic is retained, so it would arrive at once.
subscribe sim-0001 -t '$SYS/broker/version' -t "$own"
publish backend "$own" "$RUN case12-device"
collect
expect_only "12 device cannot read broker internals" "$own" "$RUN case12-device"

t=$(topic sim-0001 telemetry)
subscribe backend -t '$SYS/broker/version' -t "$t"
publish sim-0001 "$t" "$RUN case12-backend"
collect
expect_only "12 backend cannot read broker internals" "$t" "$RUN case12-backend"

# 13. The backend writes commands but cannot read them
subscribe backend -t "$own" -t "$t"
publish backend "$own" "$RUN case13-forbidden"
publish sim-0001 "$t" "$RUN case13-control"
collect
expect_blocked "13 backend cannot read commands"   "$t" "$RUN case13-control" "$own" "$RUN case13-forbidden"

echo "$PASSED passed, $FAILED failed"
[ "$FAILED" -eq 0 ]
