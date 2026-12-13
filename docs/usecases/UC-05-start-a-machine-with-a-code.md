# UC-05 Start a machine with a code

- Actor: Resident, with the IoT device on the machine.
- Goal: start a cycle so that only the right person can start the machine.
- Status: planned. The device side (events, commands, acknowledgements) is built.

## Main flow

1. The resident presses the button on the machine. The device sends the event `buttonPressed`.
2. The platform creates a 6-character code, valid for 60 seconds, stores only its hash, and sends the command `showCode`. The device shows it.
3. The resident enters the code in the API. The platform checks the attempt limit (5 per minute), the code, membership, the blacklist and that nobody else holds the machine now, then binds the resident to the machine.
4. The platform sends `unlock` with the resident's display name.
5. The resident picks a program. The platform checks that it fits before the next reservation on this machine, calls the payment stub and sends `start`.
6. When the device reports `finished`, the session is completed.

## Alternative flows and errors

- The machine is busy or out of service: the platform sends `showMessage` instead of a code.
- The code expires: the resident presses the button again.
- A booking or hold of the resident that covers the current time is used up at step 5.
- The program does not fit before the next reservation: refused.

## Result

The machine runs the chosen program for the right person.
