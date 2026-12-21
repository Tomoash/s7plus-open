"""Read, browse and write against the simulated CPU (sim_cpu.py)."""
import copy
import time

import pytest

from s7plus_open import PlcClient, S7PlusError

import sim_cpu
from sim_cpu import DEMO, SimCpu


@pytest.fixture
def cpu():
    with SimCpu() as c:
        yield c
    assert c.errors == []


def client(cpu, **kw):
    kw.setdefault("allow_write", True)
    c = PlcClient("127.0.0.1", cpu.port, kw.pop("timeout_ms", 4000), **kw)
    c.connect(cpu.fingerprint)
    return c


# ---------------------------------------------------------------------------------------------- reading
def test_browse_and_read_everything(cpu):
    with client(cpu) as c:
        found = {v["name"]: v for v in c.browse()}
        assert set(found) == set(cpu.program.by_name)
        assert found["Motor.Serial"]["read_only"] is True and found["Motor.Speed"]["read_only"] is False
        values = {r["name"]: r for r in c.read(list(found))}
    assert all(r["ok"] for r in values.values())
    assert values["Motor.Name"]["text"] == "pump 1" and values["Motor.Text"]["text"] == "čerpadlo"
    assert values["Motor.Limits[2]"]["value"] == 30 and values["Motor.Axis[2].Pos"]["value"] == 0
    assert values["Types.tLInt"]["value"] == -7 and values["Types.tLdt"]["value"] == 1700000000000000000


def test_read_by_access_sequence_needs_no_browse(cpu):
    with client(cpu) as c:
        access = {v["name"]: v["access"] for v in c.browse()}["Motor.Hours"]
    cpu.requests.clear()
    with client(cpu) as c:
        assert c.read_value(access) == 1200
    assert "explore" not in cpu.requests


# ---------------------------------------------------------------------------------------------- writing
@pytest.mark.parametrize("name,value,stored", [
    ("Motor.Start", True, True), ("Motor.Start", 1, True), ("Motor.Speed", 12.5, 12.5), ("Motor.Speed", 3, 3.0),
    ("Motor.Setpoint", -32768, -32768), ("Motor.Counter", -2147483648, -2147483648), ("Motor.Counter", 2147483647, 2147483647),
    ("Motor.Counter", 64.0, 64), ("Motor.Hours", 4294967295, 4294967295), ("Motor.Limits[3]", 99, 99),
    ("Motor.Name", "", ""), ("Motor.Name", "x" * 20, "x" * 20), ("Motor.Name", "Größe", "Größe"),
    ("Motor.Text", "žluťoučký kůň", "žluťoučký kůň"), ("Motor.Drive.Current", -0.5, -0.5), ("Motor.Axis[2].Pos", 1e300, 1e300),
    ("Motor.Axis[1].Enable", True, True), ("Types.tByte", 255, 255), ("Types.tWord", 65535, 65535),
    ("Types.tDWord", 4294967295, 4294967295), ("Types.tLWord", 2**64 - 1, 2**64 - 1), ("Types.tSInt", -128, -128),
    ("Types.tUSInt", 200, 200), ("Types.tLInt", -(2**63), -(2**63)), ("Types.tLInt", 2**63 - 1, 2**63 - 1),
    ("Types.tLInt", -(2**55) - 1, -(2**55) - 1), ("Types.tULInt", 2**64 - 1, 2**64 - 1), ("Types.tULInt", 2**56, 2**56),
    ("Types.tChar", "Z", "Z"), ("Types.tWChar", "č", "č"), ("Types.tDate", "2026-12-21", 13503), ("Types.tDate", 0, 0),
    ("Types.tTod", 86399999, 86399999), ("Types.tTime", -1, -1), ("Types.tLTime", -1, -1),
    ("Types.tLdt", "2023-11-14T22:13:20", 1700000000000000000), ("Types.tLdt", 1, 1),
    ("Types.tDtl", "2030-05-06T07:08:09.5", "2030-05-06T07:08:09.500000"), ("QArea.Valve", True, True), ("MArea.Recipe", 7, 7),
])
def test_write(cpu, name, value, stored):
    with client(cpu) as c:
        assert c.write({name: value}) == [{"name": name, "ok": True}]
        assert cpu.get(name) == stored
        assert c.read([name])[0]["ok"]
    assert len(cpu.writes) == 1                                 # nothing next to it was touched


@pytest.mark.parametrize("name,value,reason", [
    ("Motor.Setpoint", 32768, "out of range"), ("Motor.Setpoint", 1.5, "whole number"), ("Motor.Setpoint", "5", "number is expected"),
    ("Motor.Setpoint", None, "number is expected"), ("Motor.Setpoint", True, "number is expected"), ("Motor.Setpoint", [1], "number is expected"),
    ("Motor.Hours", -1, "out of range"), ("Motor.Start", 2, "out of range"), ("Motor.Start", "true", "number is expected"),
    ("Motor.Speed", 1e39, "out of range"), ("Motor.Speed", "1", "number is expected"), ("Motor.Speed", True, "number is expected"),
    ("Motor.Name", "x" * 21, "longer than 20"), ("Motor.Name", "ž", "cannot hold"), ("Motor.Name", 5, "text is expected"),
    ("Types.tULInt", 2**64, "out of range"), ("Types.tLInt", 1e17, "whole number"), ("Types.tChar", "ab", "single character"),
    ("Types.tDate", "21.12.2026", "yyyy-MM-dd"), ("Types.tDate", "1989-12-31", "out of range"), ("Types.tTod", 86400000, "out of range"),
    ("Types.tLdt", "2026-01-01T00:00:00Z", "time zone"), ("Types.tDtl", "1960-01-01", "out of range"),
    ("Motor.Serial", 1, "read only"), ("Motor.Nothing", 1, "unknown name"), ("8A0E0001.9", 1, "unknown name"),
])
def test_unfit_value_is_refused_and_not_sent(cpu, name, value, reason):
    with client(cpu) as c:
        r = c.write({name: value, "Motor.Counter": 5})
    assert r[0]["ok"] is False and reason in r[0]["error"] and r[0]["error_code"] == 0
    assert r[1]["ok"] is True                                   # the other items are written
    assert cpu.writes == [("Motor.Counter", 5)]


def test_nan_is_refused(cpu):
    with client(cpu) as c, pytest.raises(S7PlusError):
        c.write({"Motor.Speed": float("nan")})
    assert cpu.writes == []


def test_writing_is_off_by_default(cpu):
    with client(cpu, allow_write=False) as c:
        with pytest.raises(S7PlusError, match="not allowed"):
            c.write({"Motor.Speed": 1.0})
        assert c.read_value("Motor.Speed") == 0
    assert cpu.writes == [] and cpu.requests.count("write") == 1  # the one of the session setup


def test_many_values_in_several_requests(cpu):
    spec = {"dbs": [(7, "Big", [(f"v{i}", "Int", 0) for i in range(700)])]}
    cpu.download(spec)
    with client(cpu) as c:
        r = c.write({f"Big.v{i}": i for i in range(700)})
        assert all(x["ok"] for x in r)
        assert [x["value"] for x in c.read([f"Big.v{i}" for i in range(700)])] == list(range(700))


def test_whole_request_refused_is_not_a_success(cpu):
    with client(cpu) as c:
        c.browse()
        cpu.reject_writes = True
        r = c.write({"Motor.Speed": 1.0, "Motor.Counter": 1})
    assert [x["ok"] for x in r] == [False, False] and all(x["error_code"] for x in r)


def test_cpu_with_protection(cpu):
    with SimCpu(password=True) as locked:
        c = PlcClient("127.0.0.1", locked.port, 4000, allow_write=True)
        c.connect(locked.fingerprint)
        r = c.write({"Motor.Speed": 1.0})[0]
        assert r["ok"] is False and r["error_code"]
        c.close()
        c = PlcClient("127.0.0.1", locked.port, 4000, allow_write=True)
        c.connect(locked.fingerprint, password="secret")
        assert c.write({"Motor.Speed": 1.0})[0]["ok"]
        c.close()
        assert locked.errors == []


# ---------------------------------------------------------------------------------------------- change of the program
def shifted():
    """The same names in another order: every address now belongs to another variable."""
    spec = copy.deepcopy(DEMO)
    n, name, members = spec["dbs"][0]
    spec["dbs"][0] = (n, name, [("New", "Real", 0.0)] + members)
    spec["areas"]["MArea"].insert(0, ("Before", "Int", 0))
    return spec


@pytest.mark.parametrize("name", ["Motor.Counter", "MArea.Recipe"])
def test_write_after_a_download_finds_the_right_place(cpu, name):
    with client(cpu) as c:
        c.browse()
        cpu.download(shifted())
        assert c.has_changed([name]) is True
        assert c.write({name: 77}) == [{"name": name, "ok": True}]
        assert c.has_changed([name]) is False
    assert cpu.writes == [(name, 77)] and cpu.get(name) == 77


def test_deleted_variable_is_not_written(cpu):
    with client(cpu) as c:
        c.browse()
        cpu.download({"dbs": [(1, "Motor", [("Other", "Int", 0)])]})
        r = c.write({"Motor.Start": True, "MArea.Flag": True})
    assert [x["error"] for x in r] == ["unknown name", "unknown name"] and cpu.writes == []


def test_refresh_reads_the_new_program(cpu):
    with client(cpu) as c:
        names = ["Motor.Hours", "MArea.Recipe", "IArea.Level"]
        assert c.has_changed(names) is False                    # nothing browsed yet
        c.read(names)
        assert c.has_changed(names) is False
        cpu.download(shifted())
        assert c.has_changed(names) is True
        c.refresh()
        assert [r["value"] for r in c.read(names)] == [1200, 3, 512]


# ---------------------------------------------------------------------------------------------- faults
def test_no_confirmation_is_an_error_and_closes_the_connection(cpu):
    c = client(cpu, timeout_ms=1000)
    c.browse()
    c.read(["Motor.Speed"])
    cpu.delay = 1.4
    with pytest.raises(S7PlusError):
        c.write({"Motor.Speed": 5.0})
    cpu.delay = 0
    with pytest.raises(S7PlusError, match="Not connected"):     # no late answer is taken for a new one
        c.read(["Motor.Speed"])
    c.connect(cpu.fingerprint)
    assert c.write({"Motor.Speed": 6.0})[0]["ok"] and c.read_value("Motor.Speed") == 6
    c.close()


def test_slow_browse_is_waited_for(cpu):
    cpu.browse_delay = 1.6
    with client(cpu, timeout_ms=1000) as c:
        assert len(c.browse()) == len(cpu.program.by_name)
    with client(cpu, timeout_ms=1000, browse_timeout_ms=500) as c, pytest.raises(S7PlusError):
        c.browse()


def test_connect_does_not_wait_longer_than_the_timeout():
    # 192.0.2.0/24 is reserved for documentation, nobody answers there
    c = PlcClient("192.0.2.1", 102, 1000)
    t = time.monotonic()
    with pytest.raises(S7PlusError) as e:
        c.connect("AA" * 32)
    c.close()
    assert e.value.step == "tcp" and time.monotonic() - t < 4


def test_numbers_of_variable_length():
    r = sim_cpu.Reader
    for v in (0, 1, 127, 128, 2**32 - 1):
        assert r(sim_cpu.vlq(v)).vlq() == v
    for v in (0, 63, 64, -64, -65, 2**31 - 1, -(2**31)):
        assert r(sim_cpu.svlq(v)).vlq(signed=True) == v
    for v in (2**55 - 1, 2**55, 2**63 - 1, -(2**55), -(2**55) - 1, -(2**63)):
        assert r(sim_cpu.vlq64(v, True)).vlq(signed=True, wide=True) == v
    for v in (2**56 - 1, 2**56, 2**64 - 1):
        assert r(sim_cpu.vlq64(v)).vlq(wide=True) == v


# ---------------------------------------------------------------------------------------------- command line
def test_command_line_write(cpu, capsys):
    from s7plus_open.__main__ import main
    base = ["write", "127.0.0.1", "--port", str(cpu.port), "--cert", cpu.fingerprint]
    with pytest.raises(SystemExit):
        main(base + ["Motor.Speed=1.5"])                        # --allow-write is missing
    with pytest.raises(SystemExit):
        main(base + ["--allow-write", "Motor.Speed"])
    assert cpu.writes == []
    assert main(base + ["--allow-write", "Motor.Speed=1.5", 'Motor.Name="a=b"']) == 0
    assert cpu.get("Motor.Speed") == 1.5 and cpu.get("Motor.Name") == "a=b"
    assert main(base + ["--allow-write", "Motor.Speed=2.5", "Motor.Missing=1"]) == 1
    assert cpu.get("Motor.Speed") == 2.5
    capsys.readouterr()
