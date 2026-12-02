import random
import uuid
from datetime import UTC, datetime

import pytest

from laundry_sim.contracts import Channel, Contracts, format_ts
from laundry_sim.machine import Kind, Machine, Outcome, Phase, Reason, Transition

OK = Outcome("ok")
NOW = datetime(2026, 12, 2, 19, 0, 0, tzinfo=UTC)


def make(kind: Kind = Kind.WASHER, seed: int = 1) -> Machine:
    return Machine(kind, random.Random(seed))


def rejected(reason: Reason) -> Outcome:
    return Outcome("rejected", reason)


def running(kind: Kind = Kind.WASHER, minutes: int = 10) -> Machine:
    m = make(kind)
    assert m.start("p1", minutes) == OK
    return m


def finished(kind: Kind = Kind.WASHER) -> Machine:
    m = running(kind)
    m.advance(600)
    assert m.phase is Phase.FINISHED
    return m


def faulted_from_idle() -> Machine:
    m = make()
    assert m.inject_fault("E_TEST")
    return m


def shape(m: Machine) -> tuple:
    d = m.metrics()
    return tuple(
        d.get(k) for k in ("phase", "step", "programId", "remainingSec", "doorClosed", "locked")
    )


def test_initial_state():
    m = make()
    assert m.metrics()["phase"] == "idle"
    assert m.door_closed
    assert not m.locked


def test_full_washer_cycle():
    m = running(Kind.WASHER, 10)  # 600 s: fill 60, wash 270, rinse 150, spin 120
    seen = []
    last_remaining = 601
    for _ in range(600):
        d = m.metrics()
        if not seen or seen[-1] != d["step"]:
            seen.append(d["step"])
        assert d["remainingSec"] < last_remaining
        last_remaining = d["remainingSec"]
        m.advance(1)
    assert seen == ["fill", "wash", "rinse", "spin"]
    d = m.metrics()
    assert d["phase"] == "finished"
    assert d["programId"] == "p1"
    assert d["remainingSec"] == 0
    assert "step" not in d
    assert not d["locked"]
    m.advance(29)
    assert m.phase is Phase.FINISHED
    assert m.advance(1) == [Transition(Phase.FINISHED, Phase.IDLE)]
    assert m.phase is Phase.IDLE
    assert not m.door_closed
    assert "programId" not in m.metrics()


def test_full_dryer_cycle():
    m = running(Kind.DRYER, 20)  # 1200 s: heat 240, dry 780, cool 180
    seen = []
    for _ in range(1200):
        step = m.metrics()["step"]
        if not seen or seen[-1] != step:
            seen.append(step)
        m.advance(1)
    assert seen == ["heat", "dry", "cool"]
    assert m.phase is Phase.FINISHED
    m.advance(30)
    assert m.phase is Phase.IDLE
    assert not m.door_closed


@pytest.mark.parametrize(
    ("elapsed", "step"),
    [
        (0, "fill"),
        (59, "fill"),
        (60, "wash"),
        (329, "wash"),
        (330, "rinse"),
        (479, "rinse"),
        (480, "spin"),
        (599, "spin"),
    ],
)
def test_washer_step_boundaries(elapsed: int, step: str):
    m = running(Kind.WASHER, 10)
    m.advance(elapsed)
    assert m.metrics()["step"] == step


def test_remaining_rounds_up_and_is_at_least_one():
    m = running(Kind.WASHER, 10)
    m.advance(0.4)
    assert m.metrics()["remainingSec"] == 600
    m.advance(598.7)  # 0.9 s left
    assert m.metrics()["remainingSec"] == 1


def test_transition_lists():
    m = running()
    assert m.advance(10) == []
    assert m.advance(590) == [Transition(Phase.RUNNING, Phase.FINISHED)]
    assert m.advance(30) == [Transition(Phase.FINISHED, Phase.IDLE)]
    assert m.advance(100) == []
    m = running()
    assert m.advance(10_000) == [
        Transition(Phase.RUNNING, Phase.FINISHED),
        Transition(Phase.FINISHED, Phase.IDLE),
    ]
    assert not m.door_closed
    assert not m.locked


def test_big_advance_equals_many_small():
    for total in (0, 1, 59, 60, 300, 599, 600, 610, 629, 630, 700):
        big = running()
        big.advance(total)
        small = running()
        for _ in range(total):
            small.advance(1)
        assert shape(big) == shape(small), total


def test_negative_dt_raises():
    with pytest.raises(ValueError):
        make().advance(-0.1)


def test_start_zero_minutes_raises():
    with pytest.raises(ValueError):
        make().start("p", 0)


@pytest.mark.parametrize("code", ["", "a", "E", "lower", "X" * 17, "BAD CODE", "E-1"])
def test_bad_fault_code_raises(code: str):
    with pytest.raises(ValueError):
        make().inject_fault(code)


def test_start_ok_from_idle():
    m = make()
    assert m.start("p1", 10) == OK
    assert m.phase is Phase.RUNNING
    assert m.locked
    assert m.metrics()["step"] == "fill"


def test_start_rejected_cases():
    assert running().start("p2", 10) == rejected(Reason.BUSY)
    assert finished().start("p2", 10) == rejected(Reason.BUSY)
    assert faulted_from_idle().start("p2", 10) == rejected(Reason.FAULT)
    m = make()
    m.open_door()
    assert m.start("p2", 10) == rejected(Reason.DOOR_OPEN)


def test_start_check_order_fault_then_busy_then_door():
    # fault beats busy: fault during a running cycle
    m = running()
    m.inject_fault("E_TEST")
    assert m.start("p", 10) == rejected(Reason.FAULT)
    # fault beats door_open
    m = make()
    m.open_door()
    m.inject_fault("E_TEST")
    assert m.start("p", 10) == rejected(Reason.FAULT)
    # busy is reported with a closed door (a locked door cannot be open)
    assert running().start("p", 10) == rejected(Reason.BUSY)


def test_start_allowed_when_finished_but_door_open_is_idle():
    m = finished()
    assert m.open_door()
    assert m.phase is Phase.IDLE
    assert m.start("p", 10) == rejected(Reason.DOOR_OPEN)
    m.close_door()
    assert m.start("p", 10) == OK


def test_unlock_rules():
    m = make()
    m.lock()
    assert m.unlock() == OK
    assert not m.locked
    assert running().unlock() == rejected(Reason.BUSY)
    f = finished()
    assert f.unlock() == OK
    assert f.phase is Phase.FINISHED
    flt = faulted_from_idle()
    assert flt.unlock() == OK


def test_unlock_stays_unlocked_until_lock_or_start():
    m = make()
    m.unlock()
    m.advance(100)
    assert not m.locked
    assert m.lock() == OK
    assert m.locked
    m.unlock()
    m.start("p", 10)
    assert m.locked


def test_lock_rules():
    m = make()
    assert m.lock() == OK
    assert m.locked
    m = make()
    m.open_door()
    assert m.lock() == rejected(Reason.DOOR_OPEN)
    assert not m.locked


def test_stop_rules():
    idle = make()
    assert idle.stop() == OK
    assert idle.metrics()["phase"] == "idle"
    assert faulted_from_idle().stop() == rejected(Reason.FAULT)
    r = running()
    assert r.stop() == OK
    d = r.metrics()
    assert d["phase"] == "idle"
    assert not d["locked"]
    assert d["doorClosed"]
    assert "step" not in d and "programId" not in d and "remainingSec" not in d
    f = finished()
    assert f.stop() == OK
    assert f.phase is Phase.IDLE
    assert not f.locked
    assert f.door_closed


def test_stop_in_idle_changes_nothing():
    m = make()
    m.lock()
    before = m.metrics()
    assert m.stop() == OK
    assert m.metrics() == before


def test_door_cannot_open_while_locked():
    m = make()
    m.lock()
    assert not m.open_door()
    assert m.door_closed
    m.unlock()
    assert m.open_door()
    assert not m.door_closed
    assert not m.open_door()


def test_door_locked_during_cycle():
    m = running()
    assert not m.open_door()


def test_open_door_when_finished_goes_idle_at_once():
    m = finished()
    m.unlock()
    assert m.open_door()
    assert m.phase is Phase.IDLE
    assert "programId" not in m.metrics()
    assert m.advance(100) == []


def test_close_door():
    m = make()
    assert not m.close_door()
    m.open_door()
    assert m.close_door()
    assert m.door_closed


def test_door_opens_by_itself_after_configured_time():
    m = Machine(Kind.WASHER, random.Random(1), finished_door_open_sec=5)
    m.start("p", 5)
    m.advance(300)
    assert m.phase is Phase.FINISHED
    m.advance(4.9)
    assert m.phase is Phase.FINISHED
    m.advance(0.1)
    assert m.phase is Phase.IDLE


def test_fault_freezes_time_during_run():
    m = running()
    m.advance(100)
    before = m.metrics()
    assert m.inject_fault("E_MOTOR")
    d = m.metrics()
    assert d["phase"] == "fault"
    assert d["faultCode"] == "E_MOTOR"
    assert d["step"] == before["step"]
    assert d["programId"] == "p1"
    assert d["remainingSec"] == before["remainingSec"]
    assert d["locked"]
    frozen = m.metrics()
    assert m.advance(10_000) == []
    assert m.metrics() == frozen


def test_fault_from_finished_keeps_program_and_zero_remaining():
    m = finished()
    m.inject_fault("E_TEST")
    d = m.metrics()
    assert d["programId"] == "p1"
    assert d["remainingSec"] == 0
    assert "step" not in d
    assert m.advance(1000) == []


def test_fault_from_idle_has_no_cycle_fields():
    d = faulted_from_idle().metrics()
    assert d["faultCode"] == "E_TEST"
    assert "step" not in d and "programId" not in d and "remainingSec" not in d


def test_second_fault_is_ignored():
    m = faulted_from_idle()
    assert not m.inject_fault("E_OTHER")
    assert m.metrics()["faultCode"] == "E_TEST"


def test_clear_fault():
    m = running()
    m.inject_fault("E_TEST")
    assert m.clear_fault()
    d = m.metrics()
    assert d["phase"] == "idle"
    assert not d["locked"]
    assert "step" not in d and "programId" not in d and "faultCode" not in d
    assert not m.clear_fault()
    assert make().clear_fault() is False
    assert m.start("p", 10) == OK


def test_metrics_omission_rules():
    idle = make().metrics()
    assert set(idle) == {"phase", "doorClosed", "locked", "vibration", "currentA", "temperatureC"}
    run = running().metrics()
    assert {"step", "programId", "remainingSec"} <= set(run)
    fin = finished().metrics()
    assert "programId" in fin and "step" not in fin and fin["remainingSec"] == 0


def test_metrics_do_not_draw_random_numbers():
    m = running()
    assert m.metrics() == m.metrics()
    a, b = running(), running()
    a.metrics()
    a.metrics()
    a.advance(10)
    b.advance(10)
    assert a.metrics() == b.metrics()


def test_values_are_rounded_and_not_negative():
    m = running(Kind.DRYER, 20)
    for _ in range(200):
        m.advance(7)
        d = m.metrics()
        for key in ("vibration", "currentA", "temperatureC"):
            assert d[key] >= 0
            assert d[key] == round(d[key], 2)


def reachable_machines() -> list[tuple[str, Machine]]:
    out: list[tuple[str, Machine]] = [("idle", make())]
    for kind, minutes, bounds in (
        (Kind.WASHER, 10, [0, 60, 330, 480]),
        (Kind.DRYER, 20, [0, 240, 1020]),
    ):
        for t in bounds:
            m = running(kind, minutes)
            m.advance(t)
            out.append((f"{kind}-{t}", m))
        f = running(kind, minutes)
        f.advance(minutes * 60)
        out.append((f"{kind}-finished", f))
        r = running(kind, minutes)
        r.advance(100)
        r.inject_fault("E_TEST")
        out.append((f"{kind}-fault-running", r))
        fin = running(kind, minutes)
        fin.advance(minutes * 60)
        fin.inject_fault("E_TEST")
        out.append((f"{kind}-fault-finished", fin))
    out.append(("fault-idle", faulted_from_idle()))
    return out


@pytest.mark.parametrize(
    ("name", "machine"), reachable_machines(), ids=lambda v: v if isinstance(v, str) else ""
)
def test_metrics_validate_in_telemetry_envelope(name: str, machine: Machine):
    contracts = Contracts.load()
    for _ in range(3):
        envelope = {
            "schemaVersion": 1,
            "deviceId": "sim-0001",
            "bootId": str(uuid.uuid4()),
            "seq": 0,
            "ts": format_ts(NOW),
            "kind": machine.kind.value,
            "metrics": machine.metrics(),
        }
        contracts.validate(Channel.TELEMETRY, envelope)
        machine.advance(1)


def test_every_step_is_covered_by_the_schema_check():
    steps = set()
    for _, m in reachable_machines():
        steps.add(m.metrics().get("step"))
    assert {"fill", "wash", "rinse", "spin", "heat", "dry", "cool"} <= steps


def run_script(seed: int) -> list[dict]:
    m = make(Kind.WASHER, seed)
    out = [m.metrics()]
    m.start("p1", 10)
    out.append(m.metrics())
    for _ in range(70):
        m.advance(9)
        out.append(m.metrics())
    return out


def test_same_seed_same_results():
    assert run_script(5) == run_script(5)


def test_different_seed_different_noise():
    assert run_script(5) != run_script(6)
