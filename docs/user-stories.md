# User stories

Template: As a [type of user], I want [a goal] so that [a reason].

Status: Built means it works in the current version. Planned means it is designed and scheduled.

## Resident

| ID | Story | Status |
|---|---|---|
| US-01 | As a resident, I want to register with my email and password so that I can use the platform. | Built (email confirmation planned) |
| US-02 | As a resident, I want to sign in with my Google account so that I do not need another password. | Planned |
| US-03 | As a resident, I want to find a laundry by name or city so that I can use one near me. | Planned |
| US-04 | As a resident, I want to join a private laundry with an invite code so that I can use the laundry of my building. | Planned |
| US-05 | As a resident, I want to see which machines are free, running, finished or out of service so that I do not walk to the laundry for nothing. | Built (state API) |
| US-06 | As a resident, I want to book a machine for a future slot so that it is free when I arrive. | Planned |
| US-07 | As a resident, I want to hold a machine for 5, 10 or 15 minutes so that nobody takes it while I walk there. | Planned |
| US-08 | As a resident, I want to cancel a booking for free until 15 minutes before it starts so that I can change my plans. | Planned |
| US-09 | As a resident, I want to start a machine by pressing its button and entering a code so that only I can start it. | Planned |
| US-10 | As a resident, I want an email when my booking is moved or cancelled because of a fault so that I know what changed. | Planned |
| US-11 | As a resident, I want to report a broken machine so that it gets repaired. | Planned |

## Technician

| ID | Story | Status |
|---|---|---|
| US-12 | As a technician, I want to see the open tickets of my laundries so that I know what to repair. | Planned |
| US-13 | As a technician, I want to take a ticket and set an estimated repair time so that residents and bookings know when the machine works again. | Planned |
| US-14 | As a technician, I want to resolve a ticket so that the machine can be booked again. | Planned |

## Laundry Admin

| ID | Story | Status |
|---|---|---|
| US-15 | As a laundry admin, I want to create a laundry with opening hours, time zone, currency and visibility so that residents can use it. | Planned |
| US-16 | As a laundry admin, I want to create invite codes with a role, a maximum number of uses and an expiry date so that I control who joins. | Planned |
| US-17 | As a laundry admin, I want to block an account in my laundry so that abusive users cannot use it. | Planned |
| US-18 | As a laundry admin, I want to see all machines of my laundry with their live state so that I know what is running and what is idle. | Built (state API) |
| US-19 | As a laundry admin, I want to add machines and wash programs so that residents can choose them. | Planned |
| US-20 | As a laundry admin, I want reports on machine usage and faults so that I can plan maintenance. | Planned (first to be cut) |

## Device and platform

| ID | Story | Status |
|---|---|---|
| US-21 | As an IoT device, I want to send telemetry, status and events over an encrypted MQTT connection so that the platform knows my state. | Built |
| US-22 | As an IoT device, I want to receive commands (show a code, unlock, start, stop) and confirm each one so that a resident can use me. | Device side built, sending from the backend planned |
| US-23 | As the platform operator, I want a device without a valid certificate to be refused, and every device to reach only its own topics, so that nobody can fake or disturb a machine. | Built |
| US-24 | As the platform operator, I want a machine that stops reporting to show as offline so that nobody trusts old data. | Built |
| US-25 | As a developer, I want a documented REST API and a test collection so that I can integrate with the platform. | Swagger built, Bruno collection planned |
