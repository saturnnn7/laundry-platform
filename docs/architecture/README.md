# Architecture diagrams (C4)

Two diagrams in the C4 model (https://c4model.com/): the System Context diagram (level 1) and the Container diagram (level 2).

| Diagram | Image | Editable source |
|---|---|---|
| System Context | `c4-1-system-context.png` | `c4-1-system-context.drawio` |
| Container | `c4-2-container.png` | `c4-2-container.drawio` |

The `.drawio` files open in https://app.diagrams.net/ (File > Open from > Device). Export a new PNG with File > Export as > PNG.

## 1. System Context

The Laundry Platform is one software system. Three kinds of people use it:

- Resident: finds a laundry, books or holds a machine, starts it with a code.
- Technician: repairs machines that report a fault.
- Laundry Admin: owns laundries and manages members, machines and invites.

Two outside services are used: Google (sign-in) and an email service (Amazon SES, confirmation and notification emails).

## 2. Containers

| Container | Technology | Job |
|---|---|---|
| API client | Swagger UI, Bruno collection | Calls every REST route. There is no separate frontend. |
| Reverse proxy | Caddy | HTTPS with a DuckDNS name, forwards requests to the backend. |
| Backend | ASP.NET Core, .NET 10 | Modular monolith (Identity, Laundries, Resources, Telemetry, Booking, Maintenance). REST API and MQTT client. |
| Database | PostgreSQL | One schema per module. |
| MQTT broker | Eclipse Mosquitto | MQTTS on port 8883, mutual TLS, access rules by certificate name. |
| IoT device | Python simulator (an ESP32 later) | Sends telemetry, status and events, runs commands. |

Main flows:

- A person calls the REST API through the proxy; the backend reads and writes PostgreSQL.
- A device publishes telemetry, status and events to the broker; the backend subscribes to them and publishes commands back (topics `v1/{locationId}/{deviceId}/{channel}`, see `docs/api/contracts`).
- The backend verifies Google sign-in and sends emails through the email service.

Backend, proxy, broker and database run in Docker Compose on one AWS virtual machine, created with Terraform. The IoT device runs at the laundry.

## Status of this version

Built: simulator, broker with mutual TLS, backend with Identity, Resources and Telemetry, PostgreSQL. Planned: reverse proxy and cloud deployment, Laundries, Booking and Maintenance modules, Google sign-in, email sending. The diagrams show the target design.
