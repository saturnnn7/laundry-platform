# UC-04 Book or hold a machine

- Actor: Resident with a confirmed email.
- Goal: have a machine free when needed.
- Status: planned.

## Main flow: booking

1. The resident chooses a machine kind, a program and a start time on the 15-minute grid, inside opening hours.
2. The platform checks the slot (start at least 15 minutes from now and at most 7 days ahead, at most 3 future bookings in that laundry) and that no other booking overlaps.
3. The platform creates the booking. Occupied time is the program time plus 5 minutes load and 5 minutes unload, rounded up to 15.

## Main flow: hold

1. The resident asks to hold a free machine for 5, 10 or 15 minutes.
2. The platform charges the fixed price through the payment stub and holds the machine starting now.

## Alternative flows and errors

- The slot overlaps another booking: refused. The database also enforces that two active reservations on one machine never overlap.
- The resident cancels at least 15 minutes before the start: free cancellation.
- The resident does not claim the booking within 10 minutes after the start: it becomes a no-show and the slot is freed. There is no penalty.
- A fault on the machine: see UC-06.

## Result

The machine is reserved for the resident.
