# Local infrastructure

This folder holds the Docker Compose file for local development.
All commands below are for PowerShell and run from the repo root.
They need Docker with Docker Compose.

## What runs here

- `postgres`: PostgreSQL 17, the database of the backend.
- `mosquitto`: the Mosquitto MQTT broker that devices and the backend connect to over TLS.

## First start

1. Create the settings file. Do this once: the command replaces an existing `.env`.

   ```powershell
   Copy-Item infra\compose\.env.example infra\compose\.env
   ```

2. Open `infra\compose\.env` and set `POSTGRES_PASSWORD`. The file is git-ignored.

3. Create the certificates. Do this BEFORE the first start.

   ```powershell
   .\tools\gen-certs.ps1
   ```

   The broker mounts certificate files from `certs\`. If a file is missing, Docker creates an
   empty directory with its name and the broker does not start. If that happened, stop the stack,
   delete the `certs` folder and run the script again.

4. Start both services and wait until they are healthy.

   ```powershell
   docker compose -f infra/compose/compose.yaml up -d --wait
   ```

5. Check the state.

   ```powershell
   docker compose -f infra/compose/compose.yaml ps
   ```

6. Stop.

   ```powershell
   docker compose -f infra/compose/compose.yaml down
   ```

`down` keeps the data. `down -v` deletes the volumes and all data in them: the database
(`postgres-data`) and the broker state (`mosquitto-data`).

PostgreSQL listens on 127.0.0.1 only, port 5432 by default (set `POSTGRES_PORT` in `.env` to change it).

## Certificates

`tools\gen-certs.ps1` runs openssl in a throwaway container and writes to `certs\` in the repo root.
It creates a private certificate authority (CA) and certificates signed by it. The CA is valid for
10 years, the other certificates for 5 years.

| File | What it holds | Secret or public | Who uses it |
|---|---|---|---|
| `ca.crt` | CA certificate | public | broker and every client, to check the other side |
| `ca.key` | CA private key | secret, the most sensitive file | only the certificate script |
| `ca.srl` | last serial number the CA used | public | only the certificate script |
| `mosquitto.crt` | broker certificate | public | broker |
| `mosquitto.key` | broker private key | secret | broker |
| `backend.crt` | backend client certificate | public | backend and the broker test |
| `backend.key` | backend private key | secret | backend and the broker test |
| `sim-0001.crt`, `sim-0002.crt`, ... | device client certificates | public | one device each; the broker test uses the first two |
| `sim-0001.key`, `sim-0002.key`, ... | device private keys | secret | the same device |

`ca.key` is the most sensitive file: whoever holds it can create a valid certificate for any name,
including `backend`. The broker container is given only `ca.crt`, `mosquitto.crt` and `mosquitto.key`.

**Nothing in `certs\` is ever committed. This repository is public.** Git ignores these files through
the `.gitignore` rules `/certs/`, `*.key`, `*.crt`, `*.srl`, `*.csr` and `*.pem`. If you write
certificates to another folder inside the repo, check it with care. Read the output of `git status`
before every `git add -A`.

### Options

A run never overwrites an existing certificate or key. It creates what is missing and reports the
rest as kept. If only one file of a certificate and key pair exists, it stops with an error.

- `-Devices N` makes sure that devices `sim-0001` to number N exist (default 5, at most 9999).
  It adds the missing ones only and removes none.

  ```powershell
  .\tools\gen-certs.ps1 -Devices 7
  ```

- `-ExtraDns name` adds one more DNS name to the broker certificate. An existing broker certificate
  is not changed, so delete it first, then restart the broker.

  ```powershell
  Remove-Item certs\mosquitto.crt, certs\mosquitto.key
  .\tools\gen-certs.ps1 -ExtraDns broker.example.org
  docker compose -f infra/compose/compose.yaml restart mosquitto
  ```

  From then on, pass the same `-ExtraDns` on every run. A run that asks for a different list of
  names than the certificate has stops with an error.

- `-OutDir folder` writes to another folder. A relative path starts at the repo root. The broker
  always reads from `certs\`.

### Wipe and regenerate everything

This creates a new CA, so every old certificate stops working. Every device must then get its new
certificate and key and the new `ca.crt`, and so must the backend.

```powershell
docker compose -f infra/compose/compose.yaml down
Remove-Item -Recurse -Force certs
.\tools\gen-certs.ps1
docker compose -f infra/compose/compose.yaml up -d --wait
```

Add `-Devices` and `-ExtraDns` to the script call if you used them before.

## The broker

- One listener on port 8883 with mutual TLS (TLS 1.2 or newer). There is no plain port.
- A client must present a certificate signed by the CA. Its user name is the certificate CN.
  For a device the CN is the device id.
- Anonymous clients are refused.
- Settings are in `mosquitto/mosquitto.conf`, access rules in `mosquitto/acl`.

### Access rules

Topics have the form `v1/{locationId}/{deviceId}/{channel}`, see the
[message contract](../../docs/api/contracts/README.md). `%u` is the user name of the client.

| Client | May write | May read |
|---|---|---|
| Device (user = device id) | `v1/+/%u/telemetry`, `v1/+/%u/event`, `v1/+/%u/status`, `v1/+/%u/cmd/ack` | `v1/+/%u/cmd` |
| Backend (user = `backend`) | `v1/+/+/cmd` | `v1/+/+/telemetry`, `v1/+/+/event`, `v1/+/+/status`, `v1/+/+/cmd/ack` |

**After every edit of the `acl` file, restart the broker and wait until it is healthy.** Mosquitto
reads the file only at start. This also applies when you undo an edit.

```powershell
docker compose -f infra/compose/compose.yaml restart mosquitto
docker compose -f infra/compose/compose.yaml up -d --wait
```

### Connecting a client

| Setting | Value |
|---|---|
| Host | `localhost` |
| Port | `8883` |
| CA file (`--cafile`) | `certs/ca.crt` |
| Client certificate (`--cert`) | the client's own `.crt`, for example `certs/sim-0001.crt` |
| Client key (`--key`) | the client's own `.key`, for example `certs/sim-0001.key` |

A client inside the compose network uses the host name `mosquitto`.

Two settings in `.env` control where the broker is published on the host:

- `MQTT_BIND_ADDRESS`, default `127.0.0.1`, so only this computer can connect.
- `MQTT_PORT`, default `8883`.

The broker log:

```powershell
docker compose -f infra/compose/compose.yaml logs mosquitto
```

## Caddy (cloud)

`caddy/Caddyfile` is the HTTPS front of the backend on the cloud VM. It is not used locally.
It reads two variables: `LAUNDRY_DOMAIN` (the DuckDNS name, set in `.env`) and `BACKEND_UPSTREAM`
(optional, default `backend:8080`). Caddy gets and renews the certificate itself, so ports 80 and
443 must be reachable. The compose service for Caddy and the backend is added in a later Part.

## Testing

With the stack running:

```powershell
.\tools\test-broker-acl.ps1
```

It proves that the broker accepts only clients with a certificate from our CA and that each client
can read and write only what the access rules allow. For a forbidden message, a subscriber starts
first, then the forbidden message is sent, then an allowed control message. The case passes only if
the control message arrives and the forbidden one does not, so a broken test cannot pass by
receiving nothing. It also creates a second, rogue CA in a temporary folder outside the repo and
checks that its certificate is refused.

All cases pass in about 75 seconds. The test needs the certificates of at least two devices.

| Exit code | Meaning |
|---|---|
| 0 | all cases passed |
| 1 | at least one case failed |
| 2 | the test could not run, the message says why |

To see it fail, loosen one rule. For example, in `infra/compose/mosquitto/acl` change
`pattern write v1/+/%u/telemetry` to `pattern write v1/+/+/telemetry`. Then restart and test:

```powershell
docker compose -f infra/compose/compose.yaml restart mosquitto
docker compose -f infra/compose/compose.yaml up -d --wait
.\tools\test-broker-acl.ps1
```

Two telemetry cases fail. Undo the edit and restart. `git restore` also drops any other change you
have not committed in that file.

```powershell
git restore infra/compose/mosquitto/acl
docker compose -f infra/compose/compose.yaml restart mosquitto
docker compose -f infra/compose/compose.yaml up -d --wait
```

## Known limits

- The Mosquitto image is pinned to 2.0.23. It prints warnings at start: the read-only mounts cannot
  be chown-ed, and the owner and mode of the ACL file are not what it expects. Version 2.0.23 still
  loads the file, but the warning says that future versions will refuse it. Check this before you
  change the image tag.
- `mosquitto.key` is owned by uid 1883 (the broker user) on purpose. On a Linux host, reading it
  needs sudo. The other keys are owned by root with mode 600 and need sudo too.
- Certificates copied to another machine need `chown 1883:1883 mosquitto.key` there (as root).
- The test runs only through the PowerShell wrapper.
