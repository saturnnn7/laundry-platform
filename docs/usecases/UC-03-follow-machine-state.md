# UC-03 Follow machine state

- Actors: Resident, Laundry Admin.
- Goal: know what each machine is doing right now.
- Status: built for the state API. The catalog, access by membership and the blacklist are planned.

## Main flow

1. The person logs in and asks for the machines of a laundry, or for one machine.
2. The platform returns each machine with its state: idle, running, finished, fault or offline, and when it was last heard from.

## Alternative flows and errors

- A machine that has not reported for 30 seconds while running, or 180 seconds in other phases, is shown as offline.
- Old, duplicated or out-of-order messages do not make a machine look alive.
- Without a valid token the platform answers 401.
- (Planned) A person who is not a member of a private laundry, or is blocked, gets 404.

## Result

The person sees the current state and decides whether to go to the laundry.
