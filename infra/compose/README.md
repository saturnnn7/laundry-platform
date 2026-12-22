# Local infrastructure

This folder holds the Docker Compose file for local development.
All commands below are for PowerShell and run from the repo root.
They need Docker with Docker Compose.

## What runs here

- `postgres`: PostgreSQL 17, the database of the backend.
- `mosquitto`: the Mosquitto MQTT broker that devices and the backend connect to over TLS.
- `mailpit`: a local mail catcher for development (see "Local mail catcher").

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

## Local mail catcher

`mailpit` (Mailpit, MIT license) accepts every email the backend sends and shows it in a web page. Nothing is delivered to a real address. It is for development only.

- SMTP: `127.0.0.1:1025` (no TLS, no login). The Development settings of the backend already point here.
- Inbox: open http://127.0.0.1:8025 in a browser.

Both ports are bound to 127.0.0.1, so only this computer can reach them. Messages are kept in memory only: they are lost when the container is removed or recreated.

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
443 must be reachable. On the VM it runs as the `caddy` service of `compose.cloud.yaml`, see "Cloud deploy" below.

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

## Cloud deploy

The VM runs `compose.cloud.yaml` from `/opt/laundry`: `postgres`, `mosquitto`, `backend` and
`caddy`. Only ports 80, 443 and 8883 are published. The image is built on your laptop and copied
to the VM, because there is no registry.

All commands run in PowerShell from the repo root, unless a step says "on the VM". Set these
variables once in the window you use. Every later command relies on them.

```powershell
# Elastic IP of the VM, read from the Terraform state
$ip = terraform -chdir=infra/terraform/vm output -raw public_ip
# Private key made for the VM
$key = "$env:USERPROFILE\.ssh\laundry-aws"
# Login on the VM
$remote = "ubuntu@$ip"
# Public DuckDNS name of the VM
$domain = "laundry-platform.duckdns.org"
# Image tag = short id of the current commit
$tag = git rev-parse --short HEAD
```

**Warning:** `docker volume prune` and `docker system prune` delete the database volume. Never run
them on the VM.

### 1. Prerequisites

- The VM from `infra/terraform/vm` is applied (see `infra/terraform/README.md`), and the first boot
  has finished (Docker and the compose plugin are installed).
- The DuckDNS name resolves to the Elastic IP. This must print the same address as `$ip`:

  ```powershell
  nslookup $domain
  ```

- Docker runs on the laptop, and `ssh` and `scp` work in PowerShell.
- `aws login` is not needed for this part: nothing here calls AWS.
- Your home IP is the one in `admin_cidr`. If not, see "When the home IP changes".

### 2. One-time VM prep

Create the folders, and add a 2 GiB swap file. The bootstrap script of the VM is not run again by
Terraform, so this is done by hand. Do it once: a second run adds a second `fstab` line.

```powershell
# Folder for the stack and for the certificate files
ssh -i $key $remote "sudo mkdir -p /opt/laundry/certs && sudo chown -R ubuntu:ubuntu /opt/laundry"
# Create, protect, format and enable the swap file, and keep it after a reboot
ssh -i $key $remote "sudo fallocate -l 2G /swapfile && sudo chmod 600 /swapfile && sudo mkswap /swapfile && sudo swapon /swapfile && echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab"
# The Swap line must show 2.0Gi
ssh -i $key $remote "free -h"
```

### 3. Certificates

The broker certificate must contain the DuckDNS name. `gen-certs` never overwrites, so if the
name list changed, delete the broker certificate first. The CA and the device certificates stay.

```powershell
# Only if the broker certificate was made without this name
Remove-Item certs\mosquitto.crt, certs\mosquitto.key
# Create what is missing; pass the same -ExtraDns on every run
.\tools\gen-certs.ps1 -ExtraDns $domain
# Copy only the five files the VM needs
scp -i $key certs/ca.crt certs/mosquitto.crt certs/mosquitto.key certs/backend.crt certs/backend.key "${remote}:/opt/laundry/certs/"
# Give each key to the user of its container and close it to everybody else
ssh -i $key $remote "cd /opt/laundry/certs && sudo chown 1883:1883 mosquitto.key && sudo chown 1654:1654 backend.key && sudo chmod 600 mosquitto.key backend.key"
# Check the owners and modes
ssh -i $key $remote "ls -ln /opt/laundry/certs"
```

Why these numbers: the container runs as a fixed non-root user, and a key mounted from the host
keeps the host owner. The Mosquitto image runs the broker as uid 1883. The ASP.NET image runs the
backend as the user `app`, uid 1654. With mode 600, a key is readable only by that uid.

`ca.key` and the device keys (`sim-*.key`) never leave the laptop. The broker must not be able to
sign certificates, and the devices keep their own keys.

### 4. The .env file on the VM

`/opt/laundry/.env` holds the secrets. It is created by hand, only on the VM, with mode 600. It is
never committed, and never pasted into a message, a ticket or a log. The template is
`infra/compose/cloud.env.example`, with five variables. The two secrets are generated on the VM
and never shown.

Do this once. A second run replaces the database password, and the existing database no longer
accepts it.

```powershell
# umask 077 makes the file mode 600; the secrets are made on the VM, not typed here
ssh -i $key $remote "cd /opt/laundry && umask 077 && { echo LAUNDRY_DOMAIN=$domain; echo BACKEND_TAG=none; echo POSTGRES_PASSWORD=`$(openssl rand -hex 24); echo JWT_SIGNING_KEY=`$(openssl rand -base64 32); echo MQTT_BIND_ADDRESS=0.0.0.0; } > .env"
# Show the names of the variables only, not the values
ssh -i $key $remote "ls -l /opt/laundry/.env && cut -d= -f1 /opt/laundry/.env"
```

`BACKEND_TAG=none` is a placeholder; step 8 sets the real tag.

### 5. Build the image

```powershell
# The one build command, from the header of src/backend/Dockerfile
docker build --platform linux/amd64 --build-context laundry-contracts=docs/api/contracts -t laundry-backend:$tag src/backend
```

The build context is `src/backend`, but the JSON schemas live in `docs/api/contracts`, outside it.
The named context `laundry-contracts` hands that folder to the Dockerfile (`COPY --from=laundry-contracts`).
Without it the build fails; it does not pull an image. `--platform linux/amd64` matches the VM.

### 6. Ship the image

```powershell
# Save the image to a file
$tar = "laundry-backend-$tag.tar"
docker save -o "$env:TEMP\$tar" laundry-backend:$tag
# Copy the file to the VM
Push-Location $env:TEMP
scp -i $key $tar "${remote}:/tmp/"
Pop-Location
# Load it into Docker on the VM, then delete the file there and here
ssh -i $key $remote "docker load -i /tmp/$tar && rm /tmp/$tar"
Remove-Item "$env:TEMP\$tar"
```

Do not pipe `docker save` into `ssh`: PowerShell pipes corrupt binary data, so the image arrives
broken. Always go through a file.

### 7. Copy the stack files

```powershell
# The compose file gets the name compose.yaml, so plain docker compose commands find it
scp -i $key infra/compose/compose.cloud.yaml "${remote}:/opt/laundry/compose.yaml"
# Broker settings and access rules, the Caddyfile, and the SQL scripts
scp -i $key -r infra/compose/mosquitto infra/compose/caddy infra/compose/sql "${remote}:/opt/laundry/"
```

Do this again after any change in these files.

### 8. Start the stack

```powershell
# Write the tag into .env (the double quotes let PowerShell put in $tag)
ssh -i $key $remote "sed -i 's/^BACKEND_TAG=.*/BACKEND_TAG=$tag/' /opt/laundry/.env"
# Check the value (the tag is not secret)
ssh -i $key $remote "grep ^BACKEND_TAG= /opt/laundry/.env"
# Create and start the four services
ssh -i $key $remote "cd /opt/laundry && docker compose up -d"
# All four must be Up; postgres must be healthy
ssh -i $key $remote "cd /opt/laundry && docker compose ps"
```

The first start takes about a minute: Caddy asks for its certificate over port 80.

### 9. Checks

```powershell
# The process is alive
curl.exe -sS "https://$domain/health"
# The process can reach what it needs (database and broker)
curl.exe -sS "https://$domain/health/ready"
# The log must show the migrations and the broker connection
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color backend | grep -i -E 'migration|Connected to the broker and subscribed to 3 topics'"
```

Both URLs answer 200. The last command must print the line "Connected to the broker and subscribed
to 3 topics" and the migration lines. Swagger is at `https://$domain/swagger`; its requests must
use https.

### 10. Demo machines

The backend accepts telemetry only from machines it knows, and there are no routes to create them
yet. This script inserts `sim-0001` to `sim-0004`. It is temporary: P-BE-08 adds the machine routes
and replaces it. See `sql/README.md` for what it does.

```powershell
# Run the script in one transaction inside the postgres container; running it again changes nothing
ssh -i $key $remote "cd /opt/laundry && docker compose exec -T postgres psql -U laundry -d laundry -v ON_ERROR_STOP=1 < sql/demo-machines.sql"
# Expected: 4 rows, sim-0001 to sim-0004, kind Washer
ssh -i $key $remote "cd /opt/laundry && docker compose exec -T postgres psql -U laundry -d laundry -c 'SELECT \`"DeviceId\`", \`"Kind\`" FROM resources.machines ORDER BY \`"DeviceId\`"'"
```

### 11. Demo

Register and log in. `Read-Host` asks for the values, so no password is typed in a command line or
saved in the history. Use a password that is long enough for the backend rules.

```powershell
# Ask for the email and the password
$email = Read-Host "Email"
$pw = Read-Host "Password" -AsSecureString | ConvertFrom-SecureString -AsPlainText
# Register
$body = @{ email = $email; password = $pw } | ConvertTo-Json
Invoke-RestMethod -Method Post -Uri "https://$domain/api/v1/auth/register" -ContentType "application/json" -Body $body
# Log in and keep the access token in a variable
$token = (Invoke-RestMethod -Method Post -Uri "https://$domain/api/v1/auth/login" -ContentType "application/json" -Body $body).accessToken
$auth = @{ Authorization = "Bearer $token" }
# The location id of the demo machines (from sql/README.md)
$loc = "0f1e2d3c-4b5a-4968-8777-665544332211"
```

Start the simulator in a second PowerShell window from the repo root. A fresh `--seed` gives a
new run. The simulator needs `uv` (see `src/simulator/README.md`) and the device certificates from
step 3 in `certs\`. The host must be the DuckDNS name, which is in the broker certificate.

```powershell
$domain = "laundry-platform.duckdns.org"
$loc = "0f1e2d3c-4b5a-4968-8777-665544332211"
$seed = Get-Random -Maximum 100000
Set-Location src/simulator
uv run laundry-sim run wash-cycle --devices 4 --seed $seed --host $domain --location-id $loc --cert-dir ../../certs
```

In the first window, read the machines every 5 seconds. Stop the loop with Ctrl+C.

```powershell
while ($true) { Invoke-RestMethod -Uri "https://$domain/api/v1/locations/$loc/machines" -Headers $auth | ConvertTo-Json -Depth 5; Start-Sleep -Seconds 5 }
```

The four machines show the state the simulator reports. Now stop the simulator with Ctrl+C in the
second window. After about 40 seconds without messages the machines go offline.

If the machines route answers 403 or 404, check the response body: the account may need its email
confirmed, or the route may need another role. Report it; do not change the stack on the VM.

## Update

Data stays: the volumes are not touched, only the backend container is replaced.

```powershell
# New tag from the new commit, then build and ship as in steps 5 and 6
$tag = git rev-parse --short HEAD
docker build --platform linux/amd64 --build-context laundry-contracts=docs/api/contracts -t laundry-backend:$tag src/backend
$tar = "laundry-backend-$tag.tar"
docker save -o "$env:TEMP\$tar" laundry-backend:$tag
Push-Location $env:TEMP
scp -i $key $tar "${remote}:/tmp/"
Pop-Location
ssh -i $key $remote "docker load -i /tmp/$tar && rm /tmp/$tar"
Remove-Item "$env:TEMP\$tar"
# Point .env at the new tag and recreate the services that changed
ssh -i $key $remote "sed -i 's/^BACKEND_TAG=.*/BACKEND_TAG=$tag/' /opt/laundry/.env"
ssh -i $key $remote "cd /opt/laundry && docker compose up -d && docker compose ps"
```

Then repeat the checks of step 9. If a compose, Caddy or broker file changed, copy it first (step 7).

## Rollback

Old images stay on the VM until someone removes them by hand, so the previous version is still
there.

```powershell
# List the tags on the VM
ssh -i $key $remote "docker images laundry-backend"
# Pick one from the TAG column
$old = Read-Host "Tag to go back to"
ssh -i $key $remote "sed -i 's/^BACKEND_TAG=.*/BACKEND_TAG=$old/' /opt/laundry/.env"
ssh -i $key $remote "cd /opt/laundry && docker compose up -d && docker compose ps"
```

The database is not rolled back. If the newer version changed the schema, the older one may not
start. Remove old images only on purpose, with `docker rmi laundry-backend:TAG` for one tag.

## Logs

```powershell
# The last 100 lines of one service from the last 5 minutes (postgres, mosquitto, backend, caddy)
ssh -i $key $remote "cd /opt/laundry && docker compose logs --tail 100 --since 5m backend"
# Search a log
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color --since 1h backend | grep -i -E 'error|fail|warn'"
# Who connects to the broker
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color --since 10m mosquitto | grep -i -E 'connected|refused|error'"
# Caddy: certificate and request problems
ssh -i $key $remote "cd /opt/laundry && docker compose logs --tail 50 caddy"
```

Logs rotate at 10 MB, 3 files per service.

## Firewall check

On the VM, list what listens. Expect 80, 443, 8883, 22 and the local DNS resolver only. There must
be no 1883 and no 5432.

```powershell
ssh -i $key $remote "sudo ss -ltnp"
```

From outside, from the laptop:

```powershell
foreach ($port in 80, 443, 8883, 1883, 5432) { $r = Test-NetConnection $domain -Port $port -WarningAction SilentlyContinue; "$port $($r.TcpTestSucceeded)" }
```

Expected: 80, 443 and 8883 print True. 1883 and 5432 print False after a timeout, because AWS
drops the packets and gives no answer.

## Restart check

`down` removes the containers and keeps the volumes, so the data stays.

```powershell
# Stop and start again
ssh -i $key $remote "cd /opt/laundry && docker compose down && docker compose up -d && docker compose ps"
# Reboot the VM; every service has restart: unless-stopped
ssh -i $key $remote "sudo reboot"
# After about a minute: all four services are Up again, without any command from you
ssh -i $key $remote "cd /opt/laundry && docker compose ps"
curl.exe -sS "https://$domain/health/ready"
```

After the restart, the demo accounts and machines must still be there: log in again as in step 11.
Never add `-v` to `down`: it deletes the database.

## When the home IP changes

SSH is open from one address only (`admin_cidr`, a /32). When your IP changes, SSH times out. Set
the new address in `infra/terraform/vm/terraform.tfvars` (`admin_cidr = "x.x.x.x/32"`), then plan
first and read the plan: only the security group rule for port 22 may change.

```powershell
terraform -chdir=infra/terraform/vm plan
terraform -chdir=infra/terraform/vm apply
```

Run `aws login` first if the session has expired. Ports 80, 443 and 8883 are open to everyone and
do not depend on this.

## Cost and stop

About 0.70 USD per day while the VM runs. These are list prices and are confirmed later in the
cost document. To pause, stop the VM in the AWS console: the compute cost stops, but the root
volume and the Elastic IP still cost a little. To remove everything the VM folder created:

```powershell
terraform -chdir=infra/terraform/vm destroy
```

The budget alarm is a separate folder and stays, on purpose. Destroying the VM deletes the
database volume with it.

## Known log noise

None of these is an error to fix.

- Data Protection info lines: the keys are stored in the `dataprotection` volume and are not
  encrypted at rest.
- One `libgssapi_krb5` line from the database driver at the first connection.
- A failed command on `__EFMigrationsHistory` during the first migration: the table does not exist
  yet, and the migration creates it.
- Requests from internet scanners to unknown paths, answered with 404.
