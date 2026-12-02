# Laundry device simulator

A simulator of washers and dryers. It produces the same MQTT messages as a
real machine (telemetry, status, events and command acknowledgements), and
every message is validated against the JSON Schemas of the platform contract
before it is sent.

It has two modes. A dry run prints the messages to the terminal. A real run
connects to the MQTT broker with mutual TLS, one connection and one
certificate per device.

The messages are described in `docs/api/contracts`.

## Requirements

- [uv](https://docs.astral.sh/uv/). Check it with `uv --version`.

Python is not needed on the system. uv installs the Python version pinned in
`.python-version` (3.13) and keeps it apart from other Pythons.

## Install

Run from `src/simulator`:

```
uv sync
```

## Run (dry run)

A dry run prints the messages and does not need a broker. It uses a virtual
clock, so it finishes at once.

```
uv run laundry-sim list
uv run laundry-sim run wash-cycle --dry-run --seed 1
uv run laundry-sim run wash-cycle --dry-run --devices 3 --speed 60
```

`python -m laundry_sim` works the same way as `laundry-sim`.

Options of `run SCENARIO` (SCENARIO is a shipped name or a path to a `.toml`
file):

| Option | Default | Meaning |
|---|---|---|
| `--dry-run` | off | Print the messages instead of sending them. The broker options are ignored. |
| `--devices N` | 1 | Number of devices, 1 to 9999. Ids are `sim-0001`, `sim-0002`, ... |
| `--seed S` | 0 | Seed for all ids and for the noise of the readings. |
| `--speed X` | 1.0 | Device time runs X times faster than scenario time. Above 0. |
| `--kind washer\|dryer` | from the scenario | Overrides the kind set in the scenario. |
| `--location-id UUID` | made from the seed | Location used in the topics. |
| `--schema-dir PATH` | `docs/api/contracts` | Directory with the JSON Schemas. |
| `--host NAME` | `localhost` | Broker host name. Must be a name, not an IP address. |
| `--port PORT` | 8883 | Broker port, 1 to 65535. |
| `--cert-dir PATH` | `certs` in the repository root, or `LAUNDRY_SIM_CERT_DIR` | Folder with `ca.crt` and the device files. |
| `--no-scripted-commands` | off | Skip the `command` steps of the scenario. |
| `--connect-timeout SEC` | 30 | Give up if a device cannot connect in this time. Above 0. |
| `--verbose` | off | Log progress (INFO) to stderr. Warnings are always logged. |

Shipped scenarios: `idle`, `button-press`, `wash-cycle`, `fault`, `offline`.

## Output of a dry run

One line per message, a JSON object with the keys `topic` and `payload`:

```
{"payload":{...},"topic":"v1/<locationId>/sim-0001/telemetry"}
```

Keys are sorted and the text is ASCII only. stdout carries only these lines.
The summary ("emitted N messages for M devices") and all errors go to stderr.

Exit codes:

- 0: the run finished.
- 1: a message failed validation. The run stops at once and the invalid
  message is not printed.
- 2: a usage or configuration problem (bad option, unknown scenario, missing
  schema directory, bad location id).

The exit codes of a real run are in the next section.

## Repeatability

The same options give the same output, byte for byte. The virtual clock
always starts at 2026-12-02T12:00:00Z, and nothing reads the real time.

All random numbers come from one generator made from the seed. It is drawn in
a fixed order: the location id (unless given), then one value per device in
order, then one value for the scenario runner.

## Run against the broker (mTLS)

### Prerequisites

1. The broker is running. From the repository root (first-time setup is in
   `infra/compose/README.md`):

   ```
   docker compose -f infra/compose/compose.yaml up -d --wait
   ```

2. Every device has a certificate. From the repository root, with a count at
   least as large as `--devices`:

   ```
   .\tools\gen-certs.ps1 -Devices 5
   ```

   The files go to `certs` in the repository root. Use `--cert-dir` or the
   environment variable `LAUNDRY_SIM_CERT_DIR` for another folder.

3. The location id. The default (made from the seed) is fine for a run
   without the backend. To work with the backend, pass `--location-id` with the
   id of a Location it knows. The backend drops messages of other locations.

### Commands

Run from `src/simulator`. A real run takes real time (the scenario length).

```
uv run laundry-sim run button-press
uv run laundry-sim run button-press --devices 3 --seed 1
uv run laundry-sim run offline --devices 2 --verbose
uv run laundry-sim run button-press --no-scripted-commands
```

Press Ctrl-C to stop a run early. The simulator then tells the broker that the
devices go offline and disconnects cleanly. A second Ctrl-C ends it at once.

At the end it prints one summary line to stdout:

```
ended_by=scenario_end published=6 commands=0 reconnects=0 publish_errors=0 dropped=0 connect_failures=0
```

| Field | Meaning |
|---|---|
| `ended_by` | `scenario_end`, `stopped` (Ctrl-C or SIGTERM), `connect_timeout` or `subscription_refused`. |
| `published` | Messages published to the broker. |
| `commands` | Commands received from the broker (not the scripted ones of the scenario). |
| `reconnects` | Connections after the first one, summed over the devices. |
| `publish_errors` | Publishes that failed, for example because the connection was just lost. |
| `dropped` | Incoming messages ignored (wrong topic, too large or not valid JSON). |
| `connect_failures` | Connection attempts that failed (the client keeps trying). |

With `--verbose`, INFO lines go to stderr: run start, each device connected or
reconnected, each connection loss, the start of the scenario, a stop request
and the end of the run. They hold no message content.

### Exit codes of a real run

| Code | Meaning |
|---|---|
| 0 | The scenario ended, or the run was stopped. |
| 1 | A message failed validation against the schemas. The run shuts down cleanly. |
| 2 | A usage or configuration problem, or `connect_timeout`, or `subscription_refused`. A one-line reason is printed to stderr. |

### The certificate folder

| File | What it is | Read by the simulator |
|---|---|---|
| `ca.crt` | Certificate of the private CA (public) | yes, to trust the broker |
| `ca.key` | Private key of the CA (secret) | no |
| `ca.srl` | Serial counter of the CA | no |
| `mosquitto.crt`, `mosquitto.key` | Broker certificate and key | no, the broker uses them |
| `backend.crt`, `backend.key` | Backend certificate and key | no |
| `sim-NNNN.crt`, `sim-NNNN.key` | Certificate and key of one device | yes, only the pair of each of its own devices |

The folder is ignored by git. Keys and certificates are never committed.

The simulator trusts only `ca.crt`, never the system certificate store. It
always checks the broker certificate and its host name, with strict X.509
rules, and always presents the device certificate. No option switches this
off. The broker certificate has no IP address entry, so the host must be a
name such as `localhost`.

### How a device connects

1. TLS handshake with the device certificate. The broker takes the
   certificate name (CN) as the user name, and the ACL allows each device only
   its own topics.
2. The last will is set at connect: retained status `{"state":"offline"}`.
3. The device subscribes to its command topic, then publishes status
   `online` (retained, with `bootId` and `firmware`), then telemetry.

Topics are `v1/<locationId>/<deviceId>/<channel>`:

| Channel | Direction | QoS | Retained |
|---|---|---|---|
| `telemetry` | device to cloud | 1 | no |
| `event` | device to cloud | 1 | no |
| `status` | device to cloud | 1 | yes |
| `cmd` | cloud to device | 1 | no |
| `cmd/ack` | device to cloud | 1 | no |

The broker publishes the last will when a connection ends without a clean
disconnect (network loss, killed process). After a clean disconnect it does
not. So on a normal stop the simulator publishes `offline` itself, waits up to
5 seconds for the broker to confirm, and then disconnects.

### Offline and reconnect

- When the connection is lost, the machine keeps running (a cycle can finish).
  Nothing is generated or published while offline.
- The client reconnects with a delay that grows from 1 s up to 30 s, with no
  random jitter.
- After a reconnect the device subscribes again and publishes `online` and a
  fresh telemetry. It keeps its `bootId` and `seq`, so `seq` has no gaps.
- In a real run the scenario steps `connect` and `shutdown` are skipped,
  because the connection is managed by the client. The scenario clock starts
  when every device has connected once.
- The `disconnect` step drops the connection without a clean disconnect, so
  the broker sends the last will. The device comes back by its own reconnect
  delay, so the offline time is only roughly the time in the scenario.

### Troubleshooting

| Message (stderr, exit 2) | Cause | Fix |
|---|---|---|
| `certificate files are missing or unusable in <folder>: ...` | The certificates were not generated, or fewer than `--devices`. | Run `.\tools\gen-certs.ps1 -Devices N` from the repository root, or pass the right `--cert-dir`. |
| `broker host '...' is an IP address; ... use a host name such as localhost` | `--host` is an IP address. | Use a name, for example `--host localhost`. |
| `a device could not connect in 30 s; check the certificates ...` | The broker is not running, the port or host is wrong, or the certificates are from another CA (for example regenerated after the broker started). | Check `docker compose -f infra/compose/compose.yaml ps`, `--host`, `--port`; restart the broker after regenerating certificates. |
| `the broker refused a subscription to the command topic ...` | The ACL does not allow the device its command topic. | Check `infra/compose/mosquitto/acl` and that the certificate name equals the device id. |

Exit code 1 means a built message did not match the schemas. Check
`--schema-dir`, and the schemas in `docs/api/contracts`.

## Tests and lint

Run from `src/simulator`.

```
uv run pytest -q -W error -m "not integration"
uv run pytest -q -W error -m integration -rs
uv run pytest -q -W error
uv run ruff check
uv run ruff format --check
```

- The unit tests use a fake MQTT client and need no broker or network. They
  take a few seconds.
- The integration tests (marker `integration`, in `tests/integration`) run the
  real simulator against the local broker with the real certificates. They
  use `sim-0001`, `sim-0002` and `backend`. They are skipped with a reason when
  the broker or the certificates are not there, so CI skips them. With the
  broker running they take about 45 seconds. A plain `pytest` includes them;
  leave them out with `-m "not integration"`.

The unit tests, lint and format check run in CI (`.github/workflows/simulator.yml`).

## The contract

The schemas are not copied into the package. They are read at run time from
`docs/api/contracts` of the repository. To use another directory, pass
`--schema-dir PATH` or set the environment variable `LAUNDRY_SIM_SCHEMA_DIR`.
The option wins over the variable.

## Scenario files

A scenario is a TOML file. Shipped ones are in `src/laundry_sim/scenarios/`.
Times are virtual seconds, so a run takes no real time.

Top-level keys:

| Key | Required | Meaning |
|---|---|---|
| `name` | yes | Must equal the file name without `.toml`. |
| `description` | yes | One line, shown by `list`. |
| `kind` | no | `"washer"` (default) or `"dryer"`. |
| `duration` | yes | Length of the run in seconds, above 0. |
| `tick` | no | Step of the virtual clock in seconds, above 0, default 1.0. |

Then one `[[step]]` table per action. Every step has `at` (seconds from the
start, 0 or more, not after `duration`) and `do`:

| `do` | Extra keys | Effect |
|---|---|---|
| `connect` | none | Connect: status online, then telemetry. Also used to reconnect. |
| `disconnect` | none | Connection lost. The last will (status offline) is published. |
| `shutdown` | none | Clean stop: status offline. |
| `button` | none | The resident presses the button: a `buttonPressed` event. |
| `open_door` | none | A person opens the door (not possible while it is locked). |
| `close_door` | none | A person closes the door. |
| `fault` | `code` | The machine fails. `code` matches `^[A-Z0-9_]{2,16}$`. |
| `clear_fault` | none | The fault is cleared on the device. |
| `command` | `command`, `params`, `ttl` | A command from the backend. |

For `command`, `command` is one of `showCode`, `showMessage`, `unlock`,
`start`, `stop`, `lock`, `setReportInterval`. `params` is a table with the
parameters of the contract. `ttl` is how many seconds the command stays valid
(default 60). A negative `ttl` makes a command that is already expired.

A param value written as `{ in_sec = N }` becomes the timestamp of the current
virtual time plus N seconds. It is how `validUntil` is set.

Unknown keys, unknown actions, wrong types and a step after `duration` stop
the load with an error that names the file and the step number.

A small complete example, saved as `my-run.toml`:

```
name = "my-run"
description = "Connect, show a code, press the button."
duration = 30

[[step]]
at = 0
do = "connect"

[[step]]
at = 5
do = "command"
command = "showCode"
params = { code = "7K2M9X", validUntil = { in_sec = 20 } }

[[step]]
at = 10
do = "button"
```

Run it from its path:

```
uv run laundry-sim run my-run.toml --dry-run
```

## Package layout

All modules are in `src/laundry_sim/`.

- `cli.py` - command line (`list`, `run`), exit codes and signal handling.
- `contracts.py` - loads the schemas, validates messages, builds topics and timestamps.
- `machine.py` - washer and dryer state machine (pure logic).
- `profiles.py` - step shares and typical readings of the machines.
- `device.py` - wraps a machine: connection, telemetry, commands, acks, events.
- `messages.py` - the `Message` a device wants to publish.
- `clock.py` - system clock and the manual clock used for runs and tests.
- `scenarios.py` - loads and checks scenario files.
- `scenarios/` - the shipped scenario files.
- `runner.py` - plays a scenario on devices in virtual time (dry run).
- `fleet.py` - builds many devices from one seed.
- `publisher.py` - the `Publisher` interface, stdout and in-memory publishers.
- `mqtt/settings.py` - broker settings and the certificate files of a device.
- `mqtt/tls.py` - the client TLS context (always verifies, always presents a certificate).
- `mqtt/client.py` - the MQTT client interface and its settings.
- `mqtt/paho_client.py` - the client on paho-mqtt. `mqtt/fake.py` is the in-memory one for tests.
- `mqtt/factory.py` - checks the certificate files and builds one client per device.
- `mqtt/link.py` - one device on the connection: will, command topic, publish, events.
- `mqtt/realtime.py` - the real-time runner for a fleet on the broker.

## Known limits

- Command ids are compared as exact strings, so the same UUID in upper and
  lower case counts as two commands.
- Output redirected to a file on Windows has CRLF line endings. The JSON
  itself is not affected.
- The reconnect delay has no random jitter.
- One process runs the whole fleet.
- A dry run uses virtual time. A real run uses real time, so a long scenario
  takes as long as it says.
