# Backend

The backend is a .NET 10 modular monolith. The Host is the only runnable project.
The Identity module (accounts, email confirmation, login, JWT access tokens, refresh tokens), the Resources module (machines) and the Telemetry module (device messages and machine state) exist. The Laundries module (laundries, members, invites and joining, see Laundries below) exists. Other modules come later.

## Requirements

- .NET SDK 10.0.404 (pinned in `global.json`; a newer feature band is accepted)
- Docker, for PostgreSQL and for the tests

## Layout

```
src/backend
  src/Host                      runnable web app: wiring, health checks, OpenAPI
  src/BuildingBlocks/Domain     Result and Error types
  src/BuildingBlocks/Api        endpoint registration, ProblemDetails helpers
  src/Modules/Identity          accounts, email confirmation, login, JWT and refresh tokens
  src/Modules/Laundries         laundries, members, invites, joining, and the development seed laundry
  src/Modules/Resources         machines (washers and dryers) and the development seed
  src/Modules/Telemetry         MQTT messages, machine state, readings, machine routes
  tests/Laundry.Tests           unit, API, architecture and database tests (xUnit)
```

## Modules

A module is five library projects in `src/Modules/<Name>/`:

| Project | Holds |
|---|---|
| `<Name>.Contracts` | The public part other modules may use: queries, events, DTOs |
| `<Name>.Domain` | Aggregates, value objects, domain rules |
| `<Name>.Application` | Use cases (a command or query with its handler) and the ports they need |
| `<Name>.Infrastructure` | EF Core, PostgreSQL schema and migrations, adapters |
| `<Name>.Api` | Minimal API endpoints and module registration |

Domain depends on nothing but `BuildingBlocks.Domain`. Application never references Infrastructure or Api.
A module may use another module only through its Contracts project. Only the Host references the Api projects.
The tests in `tests/Laundry.Tests/Architecture` read the project files and fail when a rule is broken.

To create a module, run `tools/new-module.ps1 -Name <Name>`. See [tools/README.md](../../tools/README.md#new-module).

## Secrets and configuration

`Jwt:SigningKey` is required. The Host does not start without it. It is Base64 text of at least 32 random bytes.

Generate a key and store it with user-secrets (PowerShell, from `src/backend`):

```powershell
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
dotnet user-secrets set "Jwt:SigningKey" ([Convert]::ToBase64String($bytes)) --project src/Host
```

In other environments use the environment variable `Jwt__SigningKey`.
Never commit the key. It must not appear in any file in git.

The database connection string is a secret too. Set it with user-secrets (from `src/backend`):

```
dotnet user-secrets set "ConnectionStrings:Postgres" "Host=127.0.0.1;Port=5432;Database=laundry;Username=laundry;Password=<your-password>" --project src/Host
```

Or use the environment variable `ConnectionStrings__Postgres`. In PowerShell put the value in single quotes so `$` is not expanded.
Use `127.0.0.1` and not `localhost`: the compose port is published on IPv4 only, and `localhost` may resolve to IPv6 first.

Settings that are not secret are in `src/Host/appsettings.json`:

| Setting | Value |
|---|---|
| `Jwt:Issuer` | `laundry-platform` |
| `Jwt:Audience` | `laundry-api` |
| `Jwt:AccessTokenMinutes` | `60` (allowed: 1 to 1440) |

`Database:MigrateOnStartup` tells the Host to apply the database migrations before it accepts requests.
It is `false` by default. `src/Host/appsettings.Development.json` sets it to `true`.
In another environment set `Database__MigrateOnStartup` to `true` for the first start.

## Account settings

Added for registration, confirmation and tokens. Same rules as above: a double underscore replaces the colon in an
environment variable.

| Setting | Default | Meaning |
|---|---|---|
| `RateLimiting:Enabled` | `true` (in `appsettings.json`) | `false` turns the per-address limits off. The tests set it to `false`; leave it `true` elsewhere |
| `ForwardedHeaders:TrustedNetworks` | empty list (in `appsettings.json`) | CIDR networks whose proxies may set `X-Forwarded-For` and `X-Forwarded-Proto`, for example `172.16.0.0/12`. Empty means only loopback |
| `Email:Smtp:Host` | none; `127.0.0.1` in Development | the mail server |
| `Email:Smtp:Port` | none; `1025` in Development | 1 to 65535 |
| `Email:Smtp:From` | none; `no-reply@laundry-platform.local` in Development | the sender address, a plain address |
| `Email:PublicBaseUrl` | none; `http://localhost:5080` in Development | the public address of the Host, an absolute http or https URL without a query. Links in emails start with it |

The Email settings are checked when a mail is sent, not at start, so a Host without them still starts. Registration then
still works, but no email goes out (a Warning is logged) and the person has to use resend-confirmation later.
Mail is sent over plain SMTP without TLS and without a login: it is meant for the local mail catcher below. A real mail
server needs another sender.

### The numbers

| What | Value | Where in the code |
|---|---|---|
| Register, login, confirm-email | 10 calls per minute per address | `BuildingBlocks/Api/RateLimiting/RateLimitRules.cs` |
| Resend confirmation | 3 calls per 10 minutes per address | `RateLimitRules.cs` |
| Refresh and logout (one shared limit) | 30 calls per minute per address | `RateLimitRules.cs` |
| Resend cooldown per account | 1 email per 60 seconds | `RateLimitRules.cs` (`ResendConfirmationAccount`) |
| Lockout | 5 wrong passwords, locked for 15 minutes | `Identity.Domain/LockoutRules.cs` |
| Confirmation link | valid 24 hours | `Identity.Domain/ConfirmationRules.cs` |
| Access token | 60 minutes | `Jwt:AccessTokenMinutes` in `appsettings.json` |
| Refresh token | 7 days, counted again at every refresh, no maximum age | `Identity.Domain/RefreshTokenRules.cs` |
| Refresh token cleanup | every hour, deletes rows that expired more than one day ago | `RefreshTokenRules.cs` |

An IPv6 address is counted as its /64 prefix. The limits are kept in memory, so a restart resets them and they are per process.

### Proxy trust

Behind a reverse proxy every request seems to come from the proxy. The Host takes the client address from
`X-Forwarded-For` only when the request arrives from a network in `ForwardedHeaders:TrustedNetworks`. Anyone else can send
that header too, so it is ignored for them and the real remote address is used. Without this a caller could pick a new
"address" for every request and escape the limits.

- The default list is empty, which means only loopback (`127.0.0.0/8` and `::1`) is trusted. A deploy has to name its proxy network on purpose.
- Only the last value of `X-Forwarded-For` is used (`ForwardLimit` is 1). That is the value the trusted proxy added itself. Earlier values were written by the client or by hops we do not trust.
- Only `X-Forwarded-For` and `X-Forwarded-Proto` are read. `X-Forwarded-Host` is ignored.
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` makes the .NET host add its own forwarded headers middleware at the start of the pipeline and trust every sender. Our code removes that registration and installs its own middleware with the settings above, so the variable can stay set (the cloud compose file sets it) without widening the trust.

### Local mail catcher

The compose file has `mailpit`, a catcher that shows every email the Host sends and delivers none. Start it from the repo root:

```
docker compose -f infra/compose/compose.yaml up -d
```

The inbox is at http://127.0.0.1:8025. To confirm an account: register, open the email in the inbox and open its link in a browser.
The link starts with `Email:PublicBaseUrl`, so the Host must run on that address. The local values of the Email settings are in
`appsettings.Development.json`, so the Host has to run in Development (`dotnet run` does that). Messages are lost when the container is removed.

### Confirm-email is a GET

`GET /api/v1/auth/confirm-email` changes state (it confirms the account). It is a GET because the link is opened in a
browser from an email and there is no frontend that could send a POST. It needs the secret token from the email, it is
limited per address, and opening it twice is safe: the second call answers 200 as well.

### Cloud settings for this Part

Environment variables the cloud Host needs (names only; the values belong to the deploy):

| Variable | Meaning |
|---|---|
| `Email__Smtp__Host` | the mail server |
| `Email__Smtp__Port` | its port |
| `Email__Smtp__From` | the sender address |
| `Email__PublicBaseUrl` | the public address of the Host, for example `https://laundry-platform.duckdns.org` |
| `ForwardedHeaders__TrustedNetworks__0` | the Docker network that holds the reverse proxy, in CIDR form. Without it the limits see only the proxy address |
| `Database__MigrateOnStartup` | `true`, because the migration `AddRefreshTokens` creates the refresh token table |
| `RateLimiting__Enabled` | `true` by default; leave it unset |

## Laundries

The Laundries module owns the laundries, their members and their invites (schema `laundries`). The routes are in
[docs/api/rest-endpoints.md](../../docs/api/rest-endpoints.md#laundries). In short:

- An account with a confirmed email creates a laundry (name, city, time zone, currency, opening hours, `public` or
  `private`) and becomes its Admin. A member is a Resident, a Technician or an Admin. A laundry always has at least
  one Admin: the last one cannot be demoted, removed or leave.
- A Public laundry can be read by every signed-in account and joined by id. A Private laundry looks missing (404) to
  everyone who is not a member.
- An Admin makes invite codes (10 characters, a role, a number of uses, an expiry within 30 days). The code is shown
  once; only its SHA-256 hash is stored. A person joins with the code.
- The use counter of an invite is one conditional statement in the database, in the same transaction as the new
  membership, so ten people joining at once with an invite of three uses give exactly three members.
- Other modules ask the Laundries module through `Laundry.Laundries.Contracts.ILaundryLookup`: the role of an account
  in a laundry, and whether a laundry exists and is Public. The machine routes of Telemetry use it (see Machine access).
- Any signed-in account finds Public laundries in the catalog, `GET /api/v1/laundries` (see Catalog below).

### Catalog

`GET /api/v1/laundries` lists the Public laundries: `id`, `name`, `city`, `timeZone`, `currency`, `opensAt` and
`closesAt`, ordered by laundry id, 50 per page by default (1 to 100) with the same opaque cursor as the other lists. It
needs a login only, not a confirmed email (D-34). A Private laundry is never listed, also not for its own members, and
the items carry no member data and no role.

The optional filters `name` and `city` match a part of the text, ignoring letter case, and both must match. A filter
is trimmed, and a blank one means no filter. The text is a plain text, not a pattern: the characters `%`, `_` and
backslash match only themselves. The query builds the pattern with those three characters escaped with a backslash
and sends it to PostgreSQL as `ILIKE ... ESCAPE '\'` in a parameter, so the filtering runs in the database and no
user text becomes SQL. A filter over 100 characters, or one with a control character, answers 400 `invalid-filter`.

`ILIKE` folds the case with the locale of the database, so a city with Polish capital letters is found by its
lower-case form on the official `postgres:17` image (`en_US.utf8`). There is no index for the filters: a catalog of a
few thousand laundries is read with a scan, which is enough for the sizes in the project description.

A name or a city cannot contain a control character (400 `laundry-name-invalid` or `laundry-city-invalid`). A zero
character used to reach PostgreSQL, which cannot store it, and answered 500.

### Join limits

The two join routes share one budget: 20 calls a minute per client address and 5 calls a minute per account. A call
over a limit answers 429 `too-many-requests` with `Retry-After`. The limits are in memory, like the other limits, and
follow `RateLimiting:Enabled`.

### The seed laundry

In Development, at start, after the migrations, the Host creates one Public laundry when none with the id
`Seed:Laundries:LaundryId` exists. An existing laundry with that id is left as it is. Outside Development nothing is
created.

| Setting | Default | Meaning |
|---|---|---|
| `Seed:Laundries:LaundryId` | `0f1e2d3c-4b5a-4968-8777-665544332211` | the id of the seed laundry; it must not be empty |

The default is the same id as `Seed:Resources:LocationId`, so the simulator machines belong to this laundry. A test
fails when the two settings differ. The laundry is "Campus Laundry", Warsaw, `Europe/Warsaw`, `PLN`, open 07:00 to
23:00. Its only member is an Admin with the fixed account id `00000000-0000-4000-8000-000000005eed`. That id belongs
to no account, so nobody can sign in as it. The seed creates no account, no password and no invite. To manage the seed
laundry as a person, create an account and a laundry of your own, or add a membership row by hand in a development
database.

### Known limits of the Laundries module

- A laundry opens and closes on the same day: `opensAt` must be before `closesAt`. There is no 24-hour opening and no
  opening over midnight.
- A member who was removed (or who left) can join again with an invite code that is still active. Removing a member
  does not revoke the invite they used.
- Admins see the email of every member of their laundry.
- There is no limit on how many laundries one account can create, or how many invites a laundry can have.
- The invite hash is a plain SHA-256 of the code, with no secret key on the server. A code has about 50 bits of
  randomness and an invite lives at most 30 days, but whoever reads the database can try codes offline.
- The time zone check needs ICU and the time zone data of the operating system. Do not
  set `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT`: a zone such as `Europe/Warsaw` would then be refused.
- The catalog filters scan the table (no index, no full-text search). Letters that are not ASCII are folded by the locale
  of the database.

## Machine access

The two machine read routes (`GET /api/v1/machines/{machineId}` and `GET /api/v1/locations/{locationId}/machines`)
follow the laundry whose id equals the `locationId` of the machines. The rule is in one class,
`LocationAccess` in `Telemetry.Application`, and both handlers use it before anything else:

- no such laundry: denied;
- Public: allowed for any signed-in account, member or not (a confirmed email is not needed);
- Private: allowed only for a member with any role.

Telemetry asks the Laundries module only through `ILaundryLookup` in `Laundries.Contracts`. The caller is the `sub`
claim of the token. Membership is read on every request, so a removed member loses access on the next call.

A denied call answers 404 like a missing one: `machine-not-found` for one machine, `location-not-found` for the
list. The body is the same apart from the ids and the trace id. Access is checked before `limit` and `cursor`, so a
hidden or unknown location with a bad value is still 404. A laundry the caller may read that has no machines gives
200 with an empty list. The Development seed creates a Public laundry with the id of the seeded machines, so any
signed-in account reads them. Outside Development no laundry is created, so machines whose location has no laundry
are not readable until the laundry exists.

## Managing machines and programs

An Admin of a laundry registers, renames and deletes its machines, and creates, changes and deletes its programs
(routes and slugs in [docs/api/rest-endpoints.md](../../docs/api/rest-endpoints.md), sections "Managing machines" and
"Programs"). The code is in the Resources module. The write handlers ask the Laundries module only through
`ILaundryLookup`; the Admin check is one class, `LaundryAdminAccess`, used by the machine and the program handlers.
Reading programs follows the same rule as reading machines (`LaundryReadAccess`, the twin of `LocationAccess`).

- The checks run in a fixed order: the laundry is visible to the caller (404), the caller is an Admin (403), the item
  exists (404), the input (400), then the conflict (409). A hidden laundry looks like a missing one.
- A device id (machines) and a program key (per laundry) are unique. The database decides: a unique index, and a
  violation is turned into 409 by `ResourcesDbContext.CommitAsync`, so two requests at the same time cannot both win.
- A program key is `^[a-z0-9]+(-[a-z0-9]+)*$`, at most 64 characters. The device contract limits `programId` only by
  length (64), so the pattern is the rule of the API. Name 1 to 40 characters, minutes 5 to 240, as in the `start`
  command.
- The tables are `resources.machines` and `resources.programs`.

### Known limits

- Any Admin of any laundry can register any free `deviceId`. There is no claim of a device, no certificate check and no
  proof that the device belongs to the laundry. First come, first served. A taken id answers 409 `device-id-taken`, which
  also tells an Admin that the id is in use somewhere. A real claim belongs with the device certificates.
- Deleting a machine removes only the machine row. The Telemetry rows stay: the derived state of the machine (never
  shown again), its device events, and its readings until the 3 day cleanup. A device id registered again gets a new
  machine id and starts clean, but a reading with the same boot id and `seq` as an old stored reading is not stored again,
  and an event with an old event id counts as a duplicate.
- There is no limit on machines per laundry or on programs per laundry, and a new laundry has no programs.
- The Development seed (`Seed:Resources`) creates `sim-0001` and the next ones in the seed laundry at every start. If one
  of its machines is deleted, the next start creates it again with a new machine id and the name `Simulator 000N`. If the
  device id was registered again in another laundry, the seed logs a warning and leaves it alone. It never touches the
  name of a machine that exists. The Admin of the seed laundry is an id with no account, so nobody can delete these
  machines through the API; they can go only through the database.

## Telemetry settings

The Host connects to the MQTT broker with mutual TLS, reads the device messages and keeps the state of
each machine. The settings below have defaults in code. Set them in `appsettings*.json` or with environment
variables: a double underscore replaces the colon, for example `Telemetry__Mqtt__Enabled`.

`Telemetry:Mqtt`:

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | `false` turns the broker connection off. No certificate files are needed then |
| `Host` | `localhost` | a host name, not an IP address: the broker certificate has no IP entry |
| `Port` | `8883` | 1 to 65535 |
| `ClientId` | `laundry-backend` | one process per client id |
| `CaCertificatePath` | none | the CA file, the only trust anchor |
| `ClientCertificatePath` | none | the backend certificate (PEM) |
| `ClientKeyPath` | none | the backend private key (PEM) |
| `KeepAliveSeconds` | `30` | 1 to 65535 |

`Telemetry:Ingestion`, `Telemetry:Retention` and `Seed:Resources`:

| Setting | Default | Meaning |
|---|---|---|
| `Telemetry:Ingestion:QueueCapacity` | `2000` | messages waiting for the handler, 1 to 100000. A full queue drops new messages |
| `Telemetry:Retention:ReadingsAge` | `3.00:00:00` | raw readings older than this are deleted (3 days) |
| `Telemetry:Retention:Interval` | `01:00:00` | how often the cleanup runs (1 hour) |
| `Telemetry:Retention:BatchSize` | `10000` | rows deleted per statement |
| `Seed:Resources:LocationId` | `0f1e2d3c-4b5a-4968-8777-665544332211` | the location of the seeded machines |
| `Seed:Resources:Kind` | `washer` | `washer` or `dryer`, in any letter case |
| `Seed:Resources:Count` | `4` | 1 to 100 machines `sim-0001`, `sim-0002`, ... |

The seed runs only in Development, at start, after the migrations. It creates the machines that are missing and
sets the kind of its own machines to `Kind`. It never changes a machine of another location and never renames one.

The certificate settings are paths only. A key is never put into a setting or a file in git. The Host reads
three files: `ca.crt`, `backend.crt` and `backend.key`. A relative path starts at the Host folder
(`src/backend/src/Host`). In Development the paths point to the `certs` folder in the repo root; make the files
with `tools\gen-certs.ps1` (see [infra/compose/README.md](../../infra/compose/README.md#certificates)). In another
environment set the three paths with environment variables. With `Enabled` true the Host does not start when
a file is missing. If the broker itself is down, the Host starts and keeps trying to connect. The tests set
`Enabled` to `false`, so they need no broker.

## What the Host does with a message

The Host subscribes to `v1/+/+/telemetry`, `v1/+/+/status` and `v1/+/+/event`. It drops a message and writes one
line to the log (never the payload) when the payload is larger than 64 KiB, is not valid JSON, breaks the schema
in `docs/api/contracts`, comes from a device that is not a machine of the Resources module, carries another
location than the machine, or is a reading of another kind than the machine (a washer reading for a dryer). A
valid reading updates the state of the machine and is stored; a device that is silent for more than 30 seconds
while running, or 180 seconds in any other phase, counts as offline. A message that fails inside the Host is
logged and lost: nothing is retried.

## Demo script

[tools/demo.ps1](../../tools/demo.ps1) runs the whole demo by itself. It works in Windows PowerShell 5.1 and in PowerShell 7. Run it from the repo root:

```powershell
.\tools\demo.ps1
.\tools\demo.ps1 -CheckOnly
```

`-CheckOnly` runs only the checks of step 1 and starts nothing. `-TimeLimitSeconds` (default 300) limits the watch of the cycle in step 6. `-Until n` (2 to 10, default 10) runs the steps up to and including step n, then cleans up and prints the summary; for example `.\tools\demo.ps1 -Until 4` stops after the demo account.

The steps, in order: (1) it checks the prerequisites and changes nothing; (2) it starts the broker and PostgreSQL with `docker compose up -d --wait`; (3) it builds the Host (own limit of 180 seconds), starts it in Development in its own window and waits until `/health/ready` answers Healthy (limit 60 seconds); (4) it registers a new demo account and logs in; (5) it starts the simulator with two devices in its own window; (6) it prints every change of the two machines (online, phase) until both cycles have finished; (7) the person stops the simulator with Ctrl+C, and the script measures how fast both devices turn offline; (8) it starts the simulator again, kills the whole process tree while the machines are idle, and measures how fast both turn offline (the last will); (9) it runs five devices for about 15 seconds and checks that `sim-0005`, which the seed does not know, creates no machine, and prints the Host log lines that mention it; (10) the person stops the Host with Ctrl+C, and the script checks that it ended by itself; (11) it prints one line per step with OK or FAILED. At the end it stops what it started: the simulator windows, the Host and, only if the script started them, the containers (`docker compose stop`, never `down`). The exit code is 0 only when every step was OK.

Prerequisites: the .NET 10 SDK, Docker with Compose, and uv. Certificates for five devices: `.\tools\gen-certs.ps1 -Devices 5`. The signing key and the connection string for the Host, as in [Secrets and configuration](#secrets-and-configuration). The port 5080 must be free. Step 1 reports what is missing and how to fix it.

The script asks the person to press Ctrl+C twice, each time in one named window: in the window titled "DEMO simulator (run 1)" in step 7, and in the window titled "DEMO Host" in step 10. The other windows are stopped by the script.

Every run uses new simulator seeds. The seed gives the boot id of a device, and with the same seed the Host sees an old boot and keeps the old state, so the machine would look dead.

The log folder `laundry-demo-<date and time>` is new for every run and is under the temp folder of the user. It holds `build.log` (the build of the Host), `host.log` (its first line is "host window started"; then the Host output, shown in the Host window too) and `host-run.ps1` (the launcher of the Host window). The script prints the folder at the start and in the summary.

## Demo by hand

This shows the whole path: simulator, broker, Host, database and the REST routes. Use one PowerShell window per
long-running program. Commands run from the repo root unless a line says otherwise. The machine routes are described
in [docs/api/rest-endpoints.md](../../docs/api/rest-endpoints.md#machines).

1. Start the stack and make certificates for 5 devices. Both containers must be healthy. The script makes only
   what is missing and prints `kept` for the rest.

   ```powershell
   docker compose -f infra/compose/compose.yaml up -d --wait
   .\tools\gen-certs.ps1 -Devices 5
   ```

2. Start the Host in Development (window 1). The two secrets above must be set. `dotnet run` uses
   `launchSettings.json`, which sets Development and port 5080.

   ```powershell
   cd src\backend
   dotnet run --project src/Host
   ```

   Expected log lines: `Resources seed done: 4 created, 0 updated, 0 unchanged, 0 skipped.` on the first start
   (`0 created, ... 4 unchanged` later), `Connected to the broker and subscribed to 3 topics.` and
   `Now listening on: http://localhost:5080`.

3. Register once, log in and keep the token (window 2). Swagger UI works too: http://localhost:5080/swagger.

   ```powershell
   $base = 'http://localhost:5080/api/v1'
   $body = @{ email = 'demo@example.com'; password = '<password of 10 to 128 characters>' } | ConvertTo-Json
   Invoke-RestMethod "$base/auth/register" -Method Post -ContentType 'application/json' -Body $body
   $token = (Invoke-RestMethod "$base/auth/login" -Method Post -ContentType 'application/json' -Body $body).accessToken
   $auth = @{ Authorization = "Bearer $token" }
   $location = '0f1e2d3c-4b5a-4968-8777-665544332211'
   ```

   The token lasts 60 minutes. A second `register` with the same email gives 409; use only the login line then.
   Expected: the register call returns an `id`, and `$token` is not empty.

4. Show the machines before any device runs. The four seeded machines have never reported, or reported long ago:
   `online` is `False` and `cycleState` is `unknown`.

   ```powershell
   $list = { (Invoke-RestMethod "$base/locations/$location/machines" -Headers $auth).items |
     Format-Table deviceId, kind, online, cycleState, @{ n = 'step'; e = { $_.lastReading.step } }, @{ n = 'remainingSec'; e = { $_.lastReading.remainingSec } }, lastSeenAt }
   & $list
   ```

5. Run the simulator (window 3) with two devices. The boot id of a device comes from `--seed`, so give every run a
   new seed; a repeated seed looks like an old boot and the Host keeps the old state.
   The demo script does this itself.

   ```powershell
   cd src\simulator
   uv run laundry-sim run wash-cycle --devices 2 --speed 30 --seed 31 --location-id 0f1e2d3c-4b5a-4968-8777-665544332211
   ```

   The scenario takes about 400 seconds. At 22 seconds the cycle starts. At `--speed 30` the five-minute
   program lasts about 10 seconds, so use `--speed 5` (about 60 seconds) to watch the steps.

6. Call the list again (window 2) every few seconds, for example `while ($true) { & $list; Start-Sleep 5 }`.
   Expected: sim-0001 and sim-0002 are `online True` with `cycleState` `idle`, then `running` with a `step`
   (`fill`, `wash`, `rinse`, `spin`) and a falling `remainingSec`, then `finished` (for a moment) and `idle`.
   Readings arrive every 10 seconds while running and every 60 seconds otherwise, and at once when the phase changes.
   One machine in detail: `Invoke-RestMethod "$base/machines/<machineId>" -Headers $auth`, with a `machineId` from the list.

7. Stop the simulator with Ctrl+C (window 3). It tells the broker that the devices go offline, and prints a line
   with `ended_by=stopped`. Call the list: sim-0001 and sim-0002 show `online False` and `cycleState unknown` at
   once. `lastSeenAt` and the last readings stay.

8. Start it again with a new seed (`--seed 32`) and wait until the machines are online. Then kill the process
   (window 2), so the device cannot say goodbye:

   ```powershell
   Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -match 'laundry[-_]sim' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
   ```

   Call the list after a few seconds: both machines are `online False`. The broker published the last will of
   each device. Without the last will a machine would go offline anyway after the silence limit (30 s running,
   180 s otherwise).

9. Run with five devices and a new seed. The Host has only four machines, so sim-0005 is dropped:

   ```powershell
   uv run laundry-sim run wash-cycle --devices 5 --speed 30 --seed 33 --location-id 0f1e2d3c-4b5a-4968-8777-665544332211
   ```

   The Host log shows lines such as `Dropped a message of an unknown device on v1/.../sim-0005/telemetry.` The list
   still has four machines: nothing is created for an unknown device. Stop the run with Ctrl+C.

10. Restart the Host: Ctrl+C in window 1, then `dotnet run --project src/Host` again. Call the list. The states are
    kept in the database: `lastSeenAt` and the last readings of each machine are still there. No machine whose last
    reading is older than the silence limit is `online`, even if it was online when the Host stopped.

Thresholds: a machine is online for 30 seconds after its last reading while its phase is `running`, and for 180
seconds in any other phase. The age is counted from the time the Host received the reading.

## Dryer demo

The seed sets the kind of its own machines. In window 1 stop the Host, set the kind and start it again:

```powershell
$env:Seed__Resources__Kind = 'dryer'
dotnet run --project src/Host
```

The log says `Resources seed done: 0 created, 4 updated, ...` and the list shows `kind dryer`. Run the simulator with
a dryer and a new seed:

```powershell
uv run laundry-sim run wash-cycle --devices 2 --speed 30 --seed 41 --kind dryer --location-id 0f1e2d3c-4b5a-4968-8777-665544332211
```

The machines go online as dryers. A device of the other kind is dropped (`kind differs`). To switch back, stop the
Host, run `Remove-Item Env:Seed__Resources__Kind` and start it again: the seed sets the kind back to `washer`.

## Notes

- The silence limits use the time the Host received a reading, not the time in the message. A simulator run with
  `--speed` below 1 reports less often than the limit and looks offline.
- Retained status messages of earlier runs stay on the broker. When the location of an old run differs, the Host
  logs `Dropped a message with the wrong location ...` after a start. This is harmless. To clear them, find the
  volume name with `docker volume ls` (it is `laundry_mosquitto-data` here), stop the stack, remove only that volume
  and start again. This deletes the data of the broker only, not the database:

  ```powershell
  docker compose -f infra/compose/compose.yaml down
  docker volume rm laundry_mosquitto-data
  docker compose -f infra/compose/compose.yaml up -d --wait
  ```

- `dotnet run` uses `launchSettings.json`, which forces Development. To start with another environment use
  `dotnet run --no-launch-profile` and set `ASPNETCORE_ENVIRONMENT` and the URL yourself.
- The tests need Docker (PostgreSQL by Testcontainers). The four broker tests run only when the stack is up and the
  certificates exist; otherwise they are skipped with a reason.

## Running and testing

Start the database from the repo root. Create `infra/compose/.env` first; see [infra/compose/README.md](../../infra/compose/README.md).

```
docker compose -f infra/compose/compose.yaml up -d postgres
```

Then, from `src/backend`, with the two secrets above set:

```
dotnet build
dotnet run --project src/Host
```

The Host listens on http://localhost:5080:
- http://localhost:5080/swagger (API docs; the Authorize button takes a token)
- http://localhost:5080/health (liveness)
- http://localhost:5080/health/ready (readiness, checks PostgreSQL)

In Development the Host applies the migrations at start, so the database must be reachable.

Try the Identity routes (PowerShell). Routes and rules: [docs/api/rest-endpoints.md](../../docs/api/rest-endpoints.md).

```powershell
$base = 'http://localhost:5080/api/v1'
$body = @{ email = 'ana@example.com'; password = '<password of 10 to 128 characters>' } | ConvertTo-Json
Invoke-RestMethod "$base/auth/register" -Method Post -ContentType 'application/json' -Body $body
$token = (Invoke-RestMethod "$base/auth/login" -Method Post -ContentType 'application/json' -Body $body).accessToken
Invoke-RestMethod "$base/me" -Headers @{ Authorization = "Bearer $token" }
```

Run the tests from `src/backend`:

```
dotnet test
```

The tests need Docker running. They start a PostgreSQL container with Testcontainers (the first run downloads `postgres:17`).
They need no other setup: they create their own random signing key and databases.

## CI

`.github/workflows/ci.yml` runs restore, build and test on every pull request to `main`.

## Known limitations

- The access token lives on after logout or after a refresh token is revoked, for up to 60 minutes.
- A retry with an old refresh token ends the whole login: there is no grace period. A client must not retry a refresh call with the old token.
- There is no plan for key rotation. Changing `Jwt:SigningKey` invalidates every access token and leaves the refresh tokens valid.
- Register answers 409 `email-taken`, which shows that an email is registered (accepted, D-22).
- Resend-confirmation answers the same in every case, but a real send takes longer (a mail server round trip), so timing can differ.
- Confirmation links depend on the Data Protection keys. If the keys are lost, old links stop working and resend-confirmation makes a new one.
- The Hosting request log is set to Warning so a token in a URL is not logged. A reverse proxy access log may still contain it.
- The rate limits and the resend cooldown are in memory: they are per process and a restart resets them.
- Mail goes over plain SMTP without TLS and a login (see Account settings).
