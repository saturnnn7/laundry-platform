# UC-06 Handle a fault

- Actors: Technician, Resident, Laundry Admin, IoT device.
- Goal: repair a broken machine and keep bookings working.
- Status: planned. The device already reports the `fault` phase.

## Main flow

1. A fault appears: the device reports `fault`, or a resident, an Admin or a Technician reports it. A ticket is opened.
2. The ticket opens an unavailability window from now until unknown. The machine is out of service, holds on it are cancelled and a running session is cancelled with a refund.
3. A Technician takes the ticket and sets an estimated repair time. The window now lasts until that time plus 15 minutes.
4. For each booking inside the window, the platform tries another machine of the same kind in the same laundry at the same time. If none is free, it tries later starts in 15-minute steps up to 2 hours later.
5. A moved booking triggers an email. A booking that cannot be moved is cancelled, refunded and the resident gets an email.
6. The Technician resolves the ticket and the window closes. Bookings that were moved do not move back.

## Alternative flows and errors

- No estimate yet: only bookings that start within the next 12 hours are processed.
- A ticket past its estimate is marked overdue.
- Any Technician or Admin of the laundry can take a ticket.

## Result

The machine is repaired, and no resident is left with a booking on a broken machine.
