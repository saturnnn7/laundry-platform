# Laundry device simulator

A simulator of washers and dryers. It produces the same MQTT messages as a
real machine (telemetry, status, events and command acknowledgements), and
every message is validated against the JSON Schemas of the platform contract
before it is printed.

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

## Run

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
| `--dry-run` | off | Print the messages instead of sending them. Required for now. |
| `--devices N` | 1 | Number of devices, 1 to 9999. Ids are `sim-0001`, `sim-0002`, ... |
| `--seed S` | 0 | Seed for all ids and for the noise of the readings. |
| `--speed X` | 1.0 | Device time runs X times faster than scenario time. Above 0. |
| `--kind washer\|dryer` | from the scenario | Overrides the kind set in the scenario. |
| `--location-id UUID` | made from the seed | Location used in the topics. |
| `--schema-dir PATH` | `docs/api/contracts` | Directory with the JSON Schemas. |

Shipped scenarios: `idle`, `button-press`, `wash-cycle`, `fault`, `offline`.

## Output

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
  schema directory, bad location id, or a run without `--dry-run`).

## Repeatability

The same options give the same output, byte for byte. The virtual clock
always starts at 2026-12-02T12:00:00Z, and nothing reads the real time.

All random numbers come from one generator made from the seed. It is drawn in
a fixed order: the location id (unless given), then one value per device in
order, then one value for the scenario runner.

## Tests and lint

```
uv run pytest
uv run ruff check
uv run ruff format --check
```

The same commands run in CI (`.github/workflows/simulator.yml`).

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

- `cli.py` - command line (`list`, `run`) and exit codes.
- `contracts.py` - loads the schemas, validates messages, builds topics and timestamps.
- `machine.py` - washer and dryer state machine (pure logic).
- `profiles.py` - step shares and typical readings of the machines.
- `device.py` - wraps a machine: connection, telemetry, commands, acks, events.
- `messages.py` - the `Message` a device wants to publish.
- `clock.py` - system clock and the manual clock used for runs and tests.
- `scenarios.py` - loads and checks scenario files.
- `scenarios/` - the shipped scenario files.
- `runner.py` - plays a scenario on devices in virtual time.
- `fleet.py` - builds many devices from one seed.
- `publisher.py` - the `Publisher` interface, stdout and in-memory publishers.

## Limits of this version

- Only `--dry-run` exists: messages are printed, not sent.
- An MQTT publisher with mutual TLS (a client certificate per device) is
  planned. It will be added behind the same `Publisher` interface.
