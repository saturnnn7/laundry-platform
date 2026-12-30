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

The VM runs `compose.cloud.yaml` from `/opt/laundry`: five services, `postgres`, `mosquitto`,
`mailpit`, `backend` and `caddy`. Only ports 80, 443 and 8883 are published. The image is built on
your laptop and copied to the VM, because there is no registry.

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

These variables live only in the PowerShell window where you set them. A new window, or a second
window for the mail tunnel, starts empty and every command that uses them fails or does the wrong
thing. Print them before you rely on them (no secret is in them):

```powershell
"ip=$ip key=$key remote=$remote domain=$domain tag=$tag"
```

**Warning:** `docker volume prune` and `docker system prune` delete the database volume. Never run
them on the VM.

### Network and settings

`compose.cloud.yaml` fixes the subnet of the compose network instead of letting Docker pick one:

| What | Value |
|---|---|
| Subnet of the `default` network | `172.30.0.0/24`, gateway `172.30.0.1` |
| Addresses given out automatically | `172.30.0.128/25` (`ip_range`), so the low half stays free |
| `mailpit` | `172.30.0.10`, fixed |

The VM network (the AWS VPC) uses `172.31.0.0/16`, so the two do not overlap. Check once that the
VM has no other route that starts with 172.30. The command must print nothing:

```powershell
ssh -i $key $remote "ip route | grep 172.30"
```

The backend gets these settings from `compose.cloud.yaml`. They are written in the compose file, not
in `.env`, so `.env` has no new variable. The meaning of each is in `src/backend/README.md`
("Account settings" and "Proxy trust").

| Variable | Value |
|---|---|
| `ForwardedHeaders__TrustedNetworks__0` | `172.30.0.0/24` |
| `Email__Smtp__Host` | `mailpit` |
| `Email__Smtp__Port` | `1025` |
| `Email__Smtp__From` | `no-reply@` and `LAUNDRY_DOMAIN` |
| `Email__PublicBaseUrl` | `https://` and `LAUNDRY_DOMAIN` |
| `Database__MigrateOnStartup` | `true` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` (the backend code limits who is trusted) |

Why the trusted network must equal the subnet: Caddy reaches the backend from inside the compose
network and adds the real client address to `X-Forwarded-For`. The backend reads that header only
from a trusted network. If the value is not the subnet, the rate limiter sees only the address of
Caddy and every user shares one limit. If it is wider than the subnet, a stranger could pick their own
address. When you change the subnet in the compose file, change this value in the same edit.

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
# Broker settings and access rules, and the Caddyfile
scp -i $key -r infra/compose/mosquitto infra/compose/caddy "${remote}:/opt/laundry/"
```

Do this again after any change in these files.

### 8. Start the stack

```powershell
# Write the tag into .env (the double quotes let PowerShell put in $tag)
ssh -i $key $remote "sed -i 's/^BACKEND_TAG=.*/BACKEND_TAG=$tag/' /opt/laundry/.env"
# Check the value (the tag is not secret)
ssh -i $key $remote "grep ^BACKEND_TAG= /opt/laundry/.env"
# Create and start the five services
ssh -i $key $remote "cd /opt/laundry && docker compose up -d"
# All five must be Up; postgres and mailpit must be healthy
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

### 10. Demo laundry (run once)

The demo is built through the API: an account, a laundry, four machines and two programs. The
backend accepts telemetry only from machines it knows, so the machines must exist before the
simulator starts. Run this step once.

You need `$domain` (see the variables above) and the open mail tunnel from "Mail", because the
account must confirm its email before it can create a laundry. Every call below uses this base
address:

```powershell
$api = "https://$domain/api/v1"
```

#### a. The demo account

`Read-Host` asks for the values, so no password is typed in a command line or saved in the
history. The password needs 10 to 128 characters. The email can be any address that looks right, for
example `demo@example.test`: nothing is delivered, the mail goes to the catcher. Run each `Read-Host` line on its own: a pasted block can feed its next line into the prompt.

```powershell
# Ask for the email and the password
$email = Read-Host "Email of the demo account"
$sec = Read-Host "Password" -AsSecureString
# Works in Windows PowerShell 5.1 and in PowerShell 7 (-AsPlainText exists only in 7)
$pw = [System.Net.NetworkCredential]::new("", $sec).Password
$cred = @{ email = $email; password = $pw } | ConvertTo-Json
# Register: 201, the answer shows emailConfirmed False
Invoke-RestMethod -Method Post -Uri "$api/auth/register" -ContentType "application/json" -Body $cred
# Open the inbox, open the newest mail and click the link in it
Start-Process "http://localhost:18025"
# Wait until the link was clicked; the browser shows emailConfirmed true
Read-Host "Press Enter after you clicked the link"
# Log in and keep the access token in a variable (it is valid for 60 minutes)
$token = (Invoke-RestMethod -Method Post -Uri "$api/auth/login" -ContentType "application/json" -Body $cred).accessToken
$auth = @{ Authorization = "Bearer $token" }
# Forget the password; the check must print True
$pw = $null
$cred = $null
(Invoke-RestMethod -Uri "$api/me" -Headers $auth).emailConfirmed
```

If the last line prints `False`, the link was not opened yet. If the laundry call below answers 403
`email-not-confirmed`, the same is true: click the link, then send the call again. The token
works at once, with no new login.

#### b. The laundry

```powershell
# Create the laundry; the account becomes its Admin (201)
$body = @{ name = "Demo Laundry"; city = "Poznan"; timeZone = "Europe/Warsaw"; currency = "PLN"; opensAt = "06:00"; closesAt = "23:00"; visibility = "public" } | ConvertTo-Json
$laundry = Invoke-RestMethod -Method Post -Uri "$api/laundries" -Headers $auth -ContentType "application/json" -Body $body
# Keep its id; the next steps and the simulator use it
$loc = $laundry.id
"laundry id: $loc"
```

#### c. The machines

Every machine has a name. An older image cannot read a machine without one (see "Rollback").

```powershell
# sim-0001 to sim-0004, kind washer, named Washer 1 to Washer 4 (201 each)
foreach ($n in 1..4) {
    $body = @{ deviceId = ("sim-{0:D4}" -f $n); kind = "washer"; name = "Washer $n" } | ConvertTo-Json
    $m = Invoke-RestMethod -Method Post -Uri "$api/laundries/$loc/machines" -Headers $auth -ContentType "application/json" -Body $body
    "$($m.deviceId) $($m.name)"
}
```

#### d. The programs

```powershell
# Two washer programs (201 each): key, name and minutes of the cycle
$programs = @(
    @{ key = "cotton-40"; kind = "washer"; name = "Cotton 40"; minutes = 95 },
    @{ key = "quick-30"; kind = "washer"; name = "Quick 30"; minutes = 30 }
)
foreach ($p in $programs) {
    $r = Invoke-RestMethod -Method Post -Uri "$api/laundries/$loc/programs" -Headers $auth -ContentType "application/json" -Body ($p | ConvertTo-Json)
    "$($r.key) $($r.name) $($r.minutes)"
}
```

#### e. Check

```powershell
# Expected: 4 machines, all online False and cycleState unknown until the simulator runs
(Invoke-RestMethod -Uri "$api/locations/$loc/machines" -Headers $auth).items | Format-Table deviceId, name, kind, online, cycleState
# Expected: 2 programs
(Invoke-RestMethod -Uri "$api/laundries/$loc/programs" -Headers $auth).items | Format-Table key, kind, name, minutes
```

A second run of this step creates a second laundry named "Demo Laundry" (a laundry name is not
unique), and every machine call is refused with 409 `device-id-taken`, because a device id belongs
to one machine on the whole platform. The demo below picks the laundry that has machines.

### 11. Demo

Repeatable any time. It needs the stack from steps 1 to 10, the device certificates from step 3 in
`certs\`, and `uv` (see `src/simulator/README.md`). Nothing here uses `ssh`, so the mail tunnel is
not needed.

#### a. Log in and find the laundry

Use the first window, with the variables set (a new window starts empty). The laundry id is not
fixed: it is read from the laundries of the account by the name "Demo Laundry".

```powershell
$api = "https://$domain/api/v1"
# Ask for the email and the password of the demo account
$email = Read-Host "Email of the demo account"
$sec = Read-Host "Password" -AsSecureString
$pw = [System.Net.NetworkCredential]::new("", $sec).Password
$cred = @{ email = $email; password = $pw } | ConvertTo-Json
# Log in and keep the access token in a variable (it is valid for 60 minutes)
$token = (Invoke-RestMethod -Method Post -Uri "$api/auth/login" -ContentType "application/json" -Body $cred).accessToken
$auth = @{ Authorization = "Bearer $token" }
$pw = $null
$cred = $null
# The laundries of this account called "Demo Laundry"; the one with machines is the demo
$mine = @((Invoke-RestMethod -Uri "$api/laundries/mine?limit=100" -Headers $auth).items | Where-Object { $_.name -eq "Demo Laundry" })
$loc = $null
foreach ($l in $mine) {
    if (@((Invoke-RestMethod -Uri "$api/locations/$($l.id)/machines" -Headers $auth).items).Count -gt 0) { $loc = $l.id; break }
}
if (-not $loc) { throw "No Demo Laundry with machines. Run step 10 first." }
"laundry id: $loc"
```

#### b. The simulator

Open a second PowerShell window at the repo root and start the simulator. Paste the laundry id
printed in the first window when it asks. A fresh `--seed` gives a new run. The host must be the
DuckDNS name, which is in the broker certificate. The machines are washers, so the kind is
`washer`; with `--kind dryer` the backend drops the messages. At most 4 devices: `sim-0005` and up
are unknown.

```powershell
$domain = "laundry-platform.duckdns.org"
$loc = Read-Host "Laundry id from the first window"
$seed = Get-Random -Maximum 100000
Set-Location src/simulator
uv run laundry-sim run wash-cycle --devices 4 --kind washer --speed 5 --seed $seed --host $domain --port 8883 --location-id $loc --cert-dir ../../certs
```

#### c. Watch the machines

In the first window, read the machines every 5 seconds. Stop the loop with Ctrl+C.

```powershell
while ($true) { Get-Date -Format "HH:mm:ss"; (Invoke-RestMethod -Uri "$api/locations/$loc/machines" -Headers $auth).items | Format-Table deviceId, name, online, cycleState; Start-Sleep -Seconds 5 }
```

After a few seconds the four machines show `online` True and the state the simulator reports.
If the loop answers 401, the token has expired: repeat step a.

#### d. Visibility check

A second account sees the laundry only while it is public. The account gets a generated email and a
generated password. They are never printed and the email is never confirmed: reading a public
laundry does not need a confirmed email. Each run leaves one more unconfirmed account in the
database. Only status codes and counts are printed. Run it in the first window, with the simulator
running or not.

```powershell
# Generated email and password (32 characters without look-alike letters, 24 chosen)
$chars = 'abcdefghijkmnpqrstuvwxyz23456789'
$mail2 = "viewer-$(Get-Random -Maximum 1000000)@example.test"
$pw2 = -join (1..24 | ForEach-Object { $chars[(Get-Random -Maximum $chars.Length)] })
$cred2 = @{ email = $mail2; password = $pw2 } | ConvertTo-Json
# Register and log in; nothing is printed
$null = Invoke-RestMethod -Method Post -Uri "$api/auth/register" -ContentType "application/json" -Body $cred2
$token2 = (Invoke-RestMethod -Method Post -Uri "$api/auth/login" -ContentType "application/json" -Body $cred2).accessToken
$auth2 = @{ Authorization = "Bearer $token2" }
$pw2 = $null
$cred2 = $null
# What the second account gets from the machines route: the status code, and the count when it is 200
function Get-MachineStatus {
    param([hashtable]$Headers)
    try {
        $r = Invoke-WebRequest -Uri "$api/locations/$loc/machines" -Headers $Headers -UseBasicParsing
        "status $([int]$r.StatusCode), machines $(@(($r.Content | ConvertFrom-Json).items).Count)"
    }
    catch {
        "status $([int]$_.Exception.Response.StatusCode)"
    }
}
# The owner changes the visibility; it prints the status code of the PATCH
function Set-LaundryVisibility {
    param([string]$Value)
    $r = Invoke-WebRequest -Method Patch -Uri "$api/laundries/$loc" -Headers $auth -ContentType "application/json" -Body (@{ visibility = $Value } | ConvertTo-Json) -UseBasicParsing
    "owner sets $Value, status $([int]$r.StatusCode)"
}
```

Now run the four steps in order. The expected output is in the comments.

```powershell
# Public: status 200, machines 4
Get-MachineStatus $auth2
# status 200
Set-LaundryVisibility "private"
# Private, and the second account is not a member: status 404
Get-MachineStatus $auth2
# status 200
Set-LaundryVisibility "public"
# Public again: status 200, machines 4
Get-MachineStatus $auth2
```

If the owner call answers 403 or 404, `$loc` is not a laundry of this account: run step a again.
If you stopped half way, run `Set-LaundryVisibility "public"` so the laundry is public again.

#### e. Stop

Stop the simulator with Ctrl+C in the second window. After about 40 seconds without messages the
machines go offline. Run the loop from step c again in the first window to see it: `online` becomes
False and `cycleState` becomes `unknown`.

If a route answers 403 or 404, read the `type` in the response body and compare it with
`docs/api/rest-endpoints.md`. Report it; do not change the stack on the VM.

## Update

Data stays: the volumes are not touched. The backend container is replaced, and the other
services are replaced only when step 4 below says so.

Build and ship the new image (steps 5 and 6), then:

```powershell
# 1. New tag from the new commit, build, save, copy, load
$tag = git rev-parse --short HEAD
docker build --platform linux/amd64 --build-context laundry-contracts=docs/api/contracts -t laundry-backend:$tag src/backend
$tar = "laundry-backend-$tag.tar"
docker save -o "$env:TEMP\$tar" laundry-backend:$tag
Push-Location $env:TEMP
scp -i $key $tar "${remote}:/tmp/"
Pop-Location
ssh -i $key $remote "docker load -i /tmp/$tar && rm /tmp/$tar"
Remove-Item "$env:TEMP\$tar"
# 2. Copy the files that changed FIRST: the compose file, the Caddyfile and the broker files (as in step 7)
scp -i $key infra/compose/compose.cloud.yaml "${remote}:/opt/laundry/compose.yaml"
scp -i $key -r infra/compose/mosquitto infra/compose/caddy "${remote}:/opt/laundry/"
# 3. Point .env at the new tag
ssh -i $key $remote "sed -i 's/^BACKEND_TAG=.*/BACKEND_TAG=$tag/' /opt/laundry/.env"
# 4a. Only the image changed: recreate what changed
ssh -i $key $remote "cd /opt/laundry && docker compose up -d && docker compose ps"
```

If the network (subnet or addresses), the Caddyfile or a broker file (`mosquitto.conf`, `acl`)
changed, use this in place of 4a. A running container keeps its old network, and Caddy and Mosquitto
read their files only at start, so the stack must be recreated. `down` without `-v` removes the
containers and the network and keeps every volume, so the data stays. Never add `-v`.

```powershell
# 4b. Network, Caddyfile or broker files changed
ssh -i $key $remote "cd /opt/laundry && docker compose down && docker compose up -d && docker compose ps"
```

Then run "After a deploy". The mail in mailpit is lost when it is recreated.

### A dropped upload

If `scp` of the image stops half way, do not start over. Resume with `sftp`, which keeps the part
that arrived. `$tar` is the file name from step 1 and the file is still in `$env:TEMP`.

```powershell
# The path with forward slashes, as sftp wants it
$local = "$env:TEMP\$tar" -replace '\\','/'
# put -a continues a partial file; the commands come from standard input
"put -a `"$local`" /tmp/$tar" | sftp -i $key -b - $remote
```

Compare the two checksums. They must be the same. Only then load the image:

```powershell
# On the laptop
(Get-FileHash "$env:TEMP\$tar").Hash.ToLower()
# On the VM
ssh -i $key $remote "sha256sum /tmp/$tar"
# Same? Load it and clean up, then go on with step 2 above
ssh -i $key $remote "docker load -i /tmp/$tar && rm /tmp/$tar"
Remove-Item "$env:TEMP\$tar"
```

## Rollback

Old images stay on the VM until someone removes them by hand, so the previous version is still
there. Roll back by changing `BACKEND_TAG` only. Keep the new compose file and the new Caddyfile.

```powershell
# List the tags on the VM
ssh -i $key $remote "docker images laundry-backend"
# Pick one from the TAG column
$old = Read-Host "Tag to go back to"
ssh -i $key $remote "sed -i 's/^BACKEND_TAG=.*/BACKEND_TAG=$old/' /opt/laundry/.env"
ssh -i $key $remote "cd /opt/laundry && docker compose up -d && docker compose ps"
```

The new compose file works with an older image: it only sets extra environment variables, and an
older image ignores them. The database is not rolled back. The migration `AddRefreshTokens` only
creates the table `identity.refresh_tokens` and its indexes (see
`Identity.Infrastructure/Persistence/Migrations/20261222225323_AddRefreshTokens.cs`). It changes no
other table, so an older image runs on it and leaves the table unused.

**Warning:** an image from before the auth hardening has no rate limit and no lockout. Keep it
running only as long as you must, and put the new image back as soon as you can. If another newer
version changed the schema in another way, the older image may not start. Remove old images only on
purpose, with `docker rmi laundry-backend:TAG` for one tag.

An image from before the laundries work is a special case. The database is not rolled back, so
the laundries, memberships, machines and programs made in step 10 stay in it. Such an image:

- ignores the new schema: the `laundries` schema and the table `resources.programs` stay unused,
  and it has no laundry or program routes and none to register a machine;
- has no laundry access check: its machine read routes do not look at the visibility or the members
  of a laundry, so a private laundry is no longer hidden;
- needs every machine to have a name: the migration `NullableMachineName` made the column
  `resources.machines.Name` nullable, and the older code cannot read a machine without a name. This
  is why step 10 names all four machines. A machine registered without a name breaks the machine
  routes of such an image.

Go back to a newer image as soon as you can.

## Logs

```powershell
# The last 100 lines of one service from the last 5 minutes (postgres, mosquitto, mailpit, backend, caddy)
ssh -i $key $remote "cd /opt/laundry && docker compose logs --tail 100 --since 5m backend"
# Search a log
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color --since 1h backend | grep -i -E 'error|fail|warn'"
# Who connects to the broker
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color --since 10m mosquitto | grep -i -E 'connected|refused|error'"
# Caddy: certificate and request problems; its access log has no query strings
ssh -i $key $remote "cd /opt/laundry && docker compose logs --tail 50 caddy"
# The mail catcher
ssh -i $key $remote "cd /opt/laundry && docker compose logs --tail 50 mailpit"
```

Logs rotate at 10 MB, 3 files per service.

## Mail

The cloud stack has no real mail server. The backend sends its email to `mailpit`, a catcher that
keeps every message and delivers none. This is how you read the confirmation link.

- The `mailpit` service has no `ports` section. Its address is `172.30.0.10` inside the compose network,
  SMTP on 1025 and the web page on 8025. No port of it is ever published, so the internet cannot reach it.
- Messages live in memory. They are lost when the `mailpit` container is recreated (an update that
  recreates it, `down` and `up`, a reboot of the VM).

Open the tunnel in a second PowerShell window. Set the variables there first (print them as shown
above). The command prints nothing and must stay open while you read the mail. Close it with Ctrl+C.

```powershell
# Local port 18025 -> 172.30.0.10:8025 on the VM; -N runs no remote command
ssh -i $key -N -L 18025:172.30.0.10:8025 $remote
```

The inbox is at http://localhost:18025 while the tunnel runs. To open it from the first window:

```powershell
Start-Process "http://localhost:18025"
```

Count the stored messages without a tunnel (the number is in the `Messages` field of the answer):

```powershell
ssh -i $key $remote "curl -s http://172.30.0.10:8025/api/v1/info"
```

## After a deploy

Run these after every deploy or update. Each one has an expected result.

```powershell
# 1. Health: both answer 200
curl.exe -sS "https://$domain/health"
curl.exe -sS "https://$domain/health/ready"
# 2. Five containers; postgres and mailpit must say healthy
ssh -i $key $remote "cd /opt/laundry && docker compose ps --format '{{.Service}} {{.Status}}'"
# 3. The network: expect 172.30.0.0/24 172.30.0.1 172.30.0.128/25
ssh -i $key $remote "docker network inspect laundry_default --format '{{range .IPAM.Config}}{{.Subnet}} {{.Gateway}} {{.IPRange}}{{end}}'"
# 4. The members of the network: mailpit must be at 172.30.0.10
ssh -i $key $remote "docker network inspect laundry_default --format '{{range .Containers}}{{.Name}} {{.IPv4Address}}{{println}}{{end}}'"
# 5. Migration lines and the broker connection
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color backend | grep -i -E 'migration|Connected to the broker and subscribed to 3 topics'"
```

The log of the first start after a deploy that brings new migrations shows one line per migration
that was applied, in the form `Applying migration '<name>'`. A start with nothing new shows only the
"Migrations for the ... schema are applied." lines. The migrations of this version, by module:

| Module | Migration | Expected on the first start of this version |
|---|---|---|
| identity | `20261222225323_AddRefreshTokens` | `Applying migration '20261222225323_AddRefreshTokens'`, if the database is older than the refresh tokens |
| laundries | `20261223134000_InitialLaundries` | `Applying migration '20261223134000_InitialLaundries'` and `Migrations for the laundries schema are applied.` |
| laundries | `20261223135905_AddLaundriesTables` | `Applying migration '20261223135905_AddLaundriesTables'` |
| resources | `20261225210905_NullableMachineName` | `Applying migration '20261225210905_NullableMachineName'` |
| resources | `20261225220201_AddPrograms` | `Applying migration '20261225220201_AddPrograms'` and `Migrations for the resources schema are applied.` |

The Data Protection keys must survive a recreated backend container. List the key file, recreate
only the backend, and list again. The file name and the time must be the same both times:

```powershell
ssh -i $key $remote "cd /opt/laundry && docker compose exec -T backend ls -l /home/app/.aspnet/DataProtection-Keys"
ssh -i $key $remote "cd /opt/laundry && docker compose up -d --force-recreate --no-deps backend"
ssh -i $key $remote "cd /opt/laundry && docker compose exec -T backend ls -l /home/app/.aspnet/DataProtection-Keys"
```

Caddy must not keep a query string. Send one request with a query (the answer is an error; that is
fine), then read the log. The `confirm-email` lines must show a `uri` with the path only, and both
counts must be 0 (`grep -c` prints 0 and finishes with exit code 1 when nothing matches):

```powershell
curl.exe -s -o NUL "https://$domain/api/v1/auth/confirm-email?userId=1&token=NOTASECRET"
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color caddy | grep confirm-email | tail -n 3"
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color caddy | grep -c 'token='"
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color backend | grep -c 'token='"
```

No account may have lockout switched off. The SQL is sent on standard input, so no quote has to
survive the shell. Expected: 0.

```powershell
'SELECT count(*) FROM identity.accounts WHERE NOT "LockoutEnabled";' | ssh -i $key $remote "cd /opt/laundry && docker compose exec -T postgres psql -U laundry -d laundry"
```

## Auth checks

These checks run from the laptop against the public name. They use a generated email and a
generated password, and print only route names and status codes, never a token or a password. You
need the open mail tunnel from "Mail". Set the helpers once in the window you use:

```powershell
# Base address of the API
$api = "https://$domain/api/v1"
# Generated email and password (32 characters without look-alike letters, 24 chosen)
$chars = 'abcdefghijkmnpqrstuvwxyz23456789'
$mail = "check-$(Get-Random -Maximum 1000000)@example.test"
$pw = -join (1..24 | ForEach-Object { $chars[(Get-Random -Maximum $chars.Length)] })
# POST a JSON body. It prints the route and the status code only, and keeps the answer in $last
function Invoke-AuthCall {
    param([string]$Route, $Payload)
    $global:last = $null
    $code = 0
    try {
        $r = Invoke-WebRequest -Method Post -Uri "$api/$Route" -ContentType "application/json" -Body ($Payload | ConvertTo-Json) -UseBasicParsing
        $code = [int]$r.StatusCode
        if ($r.Content) { $global:last = $r.Content | ConvertFrom-Json }
    }
    catch {
        if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode }
    }
    Write-Host "$Route $code"
}
```

### a. Register, confirm, log in

```powershell
# Register: 201
Invoke-AuthCall "auth/register" @{ email = $mail; password = $pw }
# Log in: 200; the access token goes into a header, not to the screen
Invoke-AuthCall "auth/login" @{ email = $mail; password = $pw }
$auth = @{ Authorization = "Bearer $($last.accessToken)" }
# Before the link is opened: False
(Invoke-RestMethod -Uri "$api/me" -Headers $auth).emailConfirmed
# Open the inbox, open the newest mail and click the link in it
Start-Process "http://localhost:18025"
```

After the click the browser shows `emailConfirmed` true. The link starts with
`https://` and the domain, because of `Email__PublicBaseUrl`. Then:

```powershell
# After the link: True (read from the database on every call, no new login needed)
(Invoke-RestMethod -Uri "$api/me" -Headers $auth).emailConfirmed
```

### b. Refresh and logout

```powershell
# New login, then the first refresh: 200, and the refresh token must be a new one
Invoke-AuthCall "auth/login" @{ email = $mail; password = $pw }
$first = $last
Invoke-AuthCall "auth/refresh" @{ refreshToken = $first.refreshToken }
$second = $last
"new refresh token differs: $($second.refreshToken -ne $first.refreshToken)"
# Reuse of the old token: 401, and the whole login is revoked
Invoke-AuthCall "auth/refresh" @{ refreshToken = $first.refreshToken }
# The newest token is revoked too: 401
Invoke-AuthCall "auth/refresh" @{ refreshToken = $second.refreshToken }
# A fresh login, then logout: 204, and a refresh after it: 401
Invoke-AuthCall "auth/login" @{ email = $mail; password = $pw }
$third = $last
Invoke-AuthCall "auth/logout" @{ refreshToken = $third.refreshToken }
Invoke-AuthCall "auth/refresh" @{ refreshToken = $third.refreshToken }
```

Expected lines in order: login 200, refresh 200, `new refresh token differs: True`, refresh 401,
refresh 401, login 200, logout 204, refresh 401.

### c. The limiter and the client address

Login is limited to 10 calls per minute per client address. The client address is the one Caddy saw,
not a header the caller wrote. So 11 calls with a different fake `X-Forwarded-For` each time must
still hit the limit, and a call from another address (the VM) must not be blocked.

```powershell
# Let the window of the earlier checks pass
Start-Sleep -Seconds 65
# A login body for an unknown email; a file, because quotes break on the way to curl.exe
Set-Content -Path "$env:TEMP\login.json" -Value '{"email":"nobody@example.test","password":"wrong-password-1"}' -Encoding ascii
# The same file on the VM
scp -i $key "$env:TEMP\login.json" "${remote}:/tmp/login.json"
# 11 quick calls, a different fake X-Forwarded-For each time. Expect 10 lines with 401, then 429 with a Retry-After number
1..11 | ForEach-Object { "$_ " + (curl.exe -s -o NUL -w '%{http_code} retry-after=%header{retry-after}' -H "Content-Type: application/json" -H "X-Forwarded-For: 10.9.8.$_" --data "@$env:TEMP\login.json" "https://$domain/api/v1/auth/login") }
# At once, while the laptop is blocked: one call from the VM. Expect 401, not 429
ssh -i $key $remote "curl -s -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' --data @/tmp/login.json https://$domain/api/v1/auth/login"
```

The VM call prints `401` with no line break after it. Now show the client addresses Caddy logged
for the login route. Expect two addresses: your own with a count of 11 and the address of the VM with 1.
The pattern reads IPv4 only; if your own address is IPv6, only the VM line shows.

```powershell
ssh -i $key $remote "cd /opt/laundry && docker compose logs --no-color caddy | grep auth/login | grep -o 'client_ip.:.[0-9.]*' | sort | uniq -c"
# Remove the file on the VM and here
ssh -i $key $remote "rm /tmp/login.json"
Remove-Item "$env:TEMP\login.json"
```

### d. Lockout

Five wrong passwords lock the account for 15 minutes. A locked account answers 401
`invalid-credentials`, also for the correct password, so the answer does not show the lock. The
proof is in the database.

```powershell
# Let the limiter window of step c pass
Start-Sleep -Seconds 65
# A new account
$mail2 = "check-$(Get-Random -Maximum 1000000)@example.test"
$pw2 = -join (1..24 | ForEach-Object { $chars[(Get-Random -Maximum $chars.Length)] })
Invoke-AuthCall "auth/register" @{ email = $mail2; password = $pw2 }
# Five wrong passwords, then the correct one: six lines with 401
1..5 | ForEach-Object { Invoke-AuthCall "auth/login" @{ email = $mail2; password = "wrong-password-$_" } }
Invoke-AuthCall "auth/login" @{ email = $mail2; password = $pw2 }
# The lock in the database: expect t
"SELECT `"LockoutEnd`" > now() AS locked FROM identity.accounts WHERE `"Email`" = '$mail2';" | ssh -i $key $remote "cd /opt/laundry && docker compose exec -T postgres psql -U laundry -d laundry"
```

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
# After about a minute: all five services are Up again, without any command from you
ssh -i $key $remote "cd /opt/laundry && docker compose ps"
curl.exe -sS "https://$domain/health/ready"
```

After the restart, the demo accounts and machines must still be there: log in again as in step 11.
Never add `-v` to `down`: it deletes the database.

## When the home IP changes

SSH is open from one address only (`admin_cidr`, a /32). When your IP changes, SSH times out. A
phone hotspot changes the address often, so do this before a demo, from the network you will use.

```powershell
# Read the current public address; stop if the answer is not an IPv4 address
$myip = (Invoke-RestMethod -Uri "https://checkip.amazonaws.com").ToString().Trim()
if ($myip -notmatch '^\d{1,3}(\.\d{1,3}){3}$') { throw "Not an IPv4 address" }
# Replace the admin_cidr line in terraform.tfvars with the new address
$tfvars = "infra/terraform/vm/terraform.tfvars"
(Get-Content $tfvars) -replace '^admin_cidr\s*=.*', ('admin_cidr     = "' + $myip + '/32"') | Set-Content -Path $tfvars -Encoding ascii
# Check the line
Select-String -Path $tfvars -Pattern '^admin_cidr'
# Log in to AWS (the session may have expired), then plan first and read the plan:
# only the security group rule for port 22 may change
aws login
terraform -chdir=infra/terraform/vm plan
terraform -chdir=infra/terraform/vm apply
# Keep a copy of the state outside the repo
Copy-Item infra\terraform\vm\terraform.tfstate "$env:USERPROFILE\Documents\laundry-tfstate\vm\" -Force
# SSH works again: this prints ok
ssh -i $key $remote "echo ok"
```

Ports 80, 443 and 8883 are open to everyone and do not depend on this.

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
- Mailpit warns that its web page has no password. This is expected: the page is not published and
  is reached only through an SSH tunnel.
