"""The message a device wants to publish. Nothing here sends anything."""

from dataclasses import dataclass
from typing import Any

from laundry_sim.contracts import Channel


@dataclass(frozen=True, slots=True)
class Message:
    """A topic, a payload and the delivery flags the contract sets for the channel."""

    channel: Channel
    topic: str
    payload: dict[str, Any]
    qos: int
    retain: bool


# (qos, retain) for the channels a device publishes, from the contract table.
DELIVERY: dict[Channel, tuple[int, bool]] = {
    Channel.TELEMETRY: (1, False),
    Channel.EVENT: (1, False),
    Channel.STATUS: (1, True),
    Channel.CMD_ACK: (1, False),
}
