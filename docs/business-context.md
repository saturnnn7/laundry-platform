# Business context

## The idea

Laundry Platform is a cloud service for shared laundries: dormitories, residential buildings and public self-service laundries. IoT devices on washers and dryers report their real state. Residents see which machines are free, book a slot or hold a machine, and start it with a code shown on the machine. Technicians handle faults. Laundry owners see their machines, faults and usage.

## The problem

- Residents walk to the laundry and find every machine busy or broken.
- A machine can be finished for a long time while the laundry sits inside, so the next person waits for nothing.
- A fault is noticed late, and nobody knows who repairs it or when the machine works again.
- Owners have no live view of their machines and no record of faults.

## Who uses it

| Role | What they do |
|---|---|
| Resident | Finds a laundry, sees machine state, books or holds a machine, starts it with a code, reports a fault. |
| Technician | Takes repair tickets, sets an estimated repair time, resolves tickets. One technician can serve several laundries. |
| Laundry Admin | Creates a laundry, sets visibility and opening hours, creates invite codes, blocks accounts, manages machines and programs. |
| IoT device | A controller on a machine. Sends telemetry, status and events, and runs commands from the platform. |

Roles are per laundry: one account can be a resident in one laundry and the admin of another. There is no platform super-admin.

## How it works

1. A device sends its state over MQTT (encrypted, with a certificate per device) to a broker.
2. The backend reads these messages, keeps the current state of every machine and answers REST calls.
3. Residents and admins use the REST API. There is no separate frontend: the API is shown and tested through Swagger UI and a Bruno collection.
4. The backend sends commands back to a device through the broker, for example to show a code on the machine.

The architecture is described in `docs/architecture` (C4 diagrams).

## Business model and customers

The platform is multi-tenant software: each laundry owner is a customer (a tenant) and runs one or more independent laundries on the same platform. Residents pay per machine hold, at a fixed price for 5, 10 or 15 minutes; payment is a stub in this project. Pricing of the service for owners is not part of this project.

A laundry is public (anyone with a confirmed account can find it and use it) or private (members only, joining with an invite code).

## Scale assumptions

Used for sizing and for the cost estimate:

- 1000 devices and 300 customers (laundry owners).
- About 10 residents per machine, so about 10,000 residents.
- About one telemetry message per 30 seconds per device on average, about 33 messages per second in total.
- About 20 REST requests per second at peak.
- Raw readings are kept for 3 days. Derived state, bookings and tickets are kept.

## Scope

In scope: live machine state, accounts and sign-in, laundries with roles and invites, booking and holds, starting a machine with a code, repair tickets with automatic rebooking, email notifications through a port.

Not in scope: a web or mobile frontend, real payments, other kinds of devices than washers and dryers (the model allows them later), penalties for no-shows, a platform super-admin.

## Status of this version

| Area | Status |
|---|---|
| Device simulator, MQTT broker with mutual TLS | Built |
| Backend: accounts (register, login), machines, telemetry, machine state API | Built |
| Cloud deployment, email confirmation, Google sign-in | Planned |
| Laundries, invites, blacklist, catalog | Planned |
| Booking, holds, starting a machine with a code | Planned |
| Repair tickets and rebooking | Planned |

See `docs/user-stories.md` for the status of each story and `docs/usecases/` for the main flows.

## Glossary

| Term | Meaning |
|---|---|
| Laundry | A place with machines. In the code it is a `Location`. |
| Machine | A washer or dryer with a device. In the code it is a `Resource` with a kind. |
| Booking | A reservation of a machine for a future time slot (15-minute grid). |
| Hold | A reservation that starts now and lasts 5, 10 or 15 minutes. |
| Session | One use of a machine, from the code to the end of the cycle. |
| Ticket | A repair request for a machine. |
| Unavailability window | The time in which a machine cannot be booked because of a ticket. |
