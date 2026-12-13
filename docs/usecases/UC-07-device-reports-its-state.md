# UC-07 Device reports its state

- Actor: IoT device (the Python simulator today, an ESP32 later).
- Goal: keep the platform's picture of the machine correct.
- Status: built.

## Main flow

1. The device connects to the MQTT broker over TLS with its own certificate. The broker accepts only certificates signed by the project's certificate authority.
2. The device publishes a retained `online` status, then telemetry on a timer and at every phase change, and events such as a button press.
3. The backend subscribes to these messages, validates each one against its JSON Schema, and updates the state of the machine and stores the reading.
4. Residents and admins read the state through the REST API (UC-03).

## Alternative flows and errors

- The device stops cleanly: it publishes `offline`.
- The device dies or loses the network: the broker publishes its last will, `offline`.
- A message that is too large, not valid JSON, fails its schema, comes from an unknown device or another location, or names a different device than its topic is dropped and logged.
- A device can only publish and read topics that contain its own device id.
- Raw readings are deleted after 3 days. The derived state and the events are kept.

## Result

The platform always knows whether each machine is online and what it is doing.
