# Backend

The backend is a .NET 10 modular monolith. The Host is the only runnable project.
The Identity module (accounts, login, JWT access tokens) exists. Other modules come later.

## Requirements

- .NET SDK 10.0.404 (pinned in `global.json`; a newer feature band is accepted)
- Docker, for PostgreSQL and for the tests

## Layout

```
src/backend
  src/Host                      runnable web app: wiring, health checks, OpenAPI
  src/BuildingBlocks/Domain     Result and Error types
  src/BuildingBlocks/Api        endpoint registration, ProblemDetails helpers
  src/Modules/Identity          the Identity module (five projects, see below)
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

## Broker connection

The Host connects to the MQTT broker with mutual TLS and reads the device messages. The settings are in
the section `Telemetry:Mqtt`:

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | `false` turns the connection off (no files needed) |
| `Host` | `localhost` | a host name, not an IP address: the broker certificate has no IP entry |
| `Port` | `8883` | 1 to 65535 |
| `ClientId` | `laundry-backend` | one process per client id |
| `CaCertificatePath` | none | the CA file, the only trust anchor |
| `ClientCertificatePath`, `ClientKeyPath` | none | the backend certificate and key (PEM files) |
| `KeepAliveSeconds` | `30` | |

Only paths are set, never key content. A relative path starts at the Host folder. In Development the paths
point to the `certs` folder in the repo root (see [infra/compose/README.md](../../infra/compose/README.md#certificates)).
In another environment set them with environment variables, for example `Telemetry__Mqtt__CaCertificatePath`.
With `Enabled` true the Host does not start when a file is missing. If the broker itself is down, the Host
starts and keeps trying to connect. The tests set `Enabled` to `false`, so they need no broker.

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

- No email confirmation. `emailConfirmed` stays `false`.
- No refresh tokens and no token revocation. A token is valid for 60 minutes.
- No lockout and no rate limiting on login and register.
- Register shows whether an email is already taken (409 `email-taken`).
