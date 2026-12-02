"""Where messages go. The runner only knows this interface.

An MQTT implementation will be added behind the same Publisher interface, so
the device and scenario code does not change when it arrives.
"""

import json
import sys
from typing import Protocol, TextIO

from laundry_sim.messages import Message


class Publisher(Protocol):
    """Takes messages from a device and delivers them somewhere."""

    def publish(self, message: Message) -> None: ...

    def close(self) -> None: ...


class StdoutPublisher:
    """Writes one JSON line per message: {"payload": ..., "topic": ...}.

    Output is compact, key-sorted and ASCII only, so equal runs give equal bytes.
    """

    def __init__(self, stream: TextIO | None = None) -> None:
        self._stream = stream if stream is not None else sys.stdout

    def publish(self, message: Message) -> None:
        line = json.dumps(
            {"topic": message.topic, "payload": message.payload},
            sort_keys=True,
            separators=(",", ":"),
            ensure_ascii=True,
        )
        self._stream.write(line + "\n")

    def close(self) -> None:
        self._stream.flush()


class MemoryPublisher:
    """Keeps messages in a list. For tests."""

    def __init__(self) -> None:
        self.messages: list[Message] = []

    def publish(self, message: Message) -> None:
        self.messages.append(message)

    def close(self) -> None:
        pass
