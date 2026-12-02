import io
import json

from laundry_sim.contracts import Channel
from laundry_sim.messages import Message
from laundry_sim.publisher import MemoryPublisher, StdoutPublisher

MESSAGE = Message(Channel.EVENT, "v1/loc/dev/event", {"b": 1, "a": "caf\u00e9"}, 1, False)


def test_stdout_publisher_line_format():
    stream = io.StringIO()
    publisher = StdoutPublisher(stream)
    publisher.publish(MESSAGE)
    publisher.publish(MESSAGE)
    publisher.close()
    lines = stream.getvalue().splitlines()
    assert len(lines) == 2
    assert lines[0] == '{"payload":{"a":"caf\\u00e9","b":1},"topic":"v1/loc/dev/event"}'
    assert set(json.loads(lines[0])) == {"topic", "payload"}
    assert stream.getvalue().isascii()


def test_stdout_publisher_defaults_to_stdout(capsys):
    publisher = StdoutPublisher()
    publisher.publish(MESSAGE)
    publisher.close()
    assert capsys.readouterr().out.count("\n") == 1


def test_memory_publisher_keeps_messages():
    publisher = MemoryPublisher()
    publisher.publish(MESSAGE)
    publisher.close()
    assert publisher.messages == [MESSAGE]
