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


def at_request(cpu, wanted, action):
    """Runs the action once, right before the n-th answer of a function (from now on): wanted = (name, n)."""
    left = [wanted[1]]

    def before(fn):
        if fn == wanted[0]:
            left[0] -= 1
            if left[0] == 0:
                action()
    cpu.before = before


@pytest.mark.parametrize("whole", [False, True])
def test_read_after_a_download_returns_the_new_values(cpu, whole):
    with client(cpu) as c:
        if whole:
            c.browse()
        names = ["Motor.Hours", "Motor.Name"]
        assert [r["text"] for r in c.read(names)] == ["1200", "pump 1"]
        cpu.download(shifted())
        assert [r["text"] for r in c.read(names)] == ["1200", "pump 1"]
        cpu.download({"dbs": [(1, "Motor", [("Other", "Int", 0)])]})
        assert [x["error"] for x in c.read(names)] == ["unknown name", "unknown name"]


@pytest.mark.parametrize("whole", [False, True])
@pytest.mark.parametrize("n", range(1, 8))
def test_download_at_any_moment_of_a_read(cpu, whole, n):
    """The program changes before the n-th answer of the browse or of the reading."""
    with client(cpu) as c:
        for fn in ("read", "explore"):
            cpu.download(DEMO)
            c.refresh()
            at_request(cpu, (fn, n), lambda: cpu.download(shifted()))
            if whole:
                c.browse()
            for _ in range(2):
                assert [r["value"] for r in c.read(["Motor.Hours", "Types.tLInt"])] == [1200, -7]
            cpu.before = None


def test_program_that_keeps_changing_is_an_error(cpu):
    lids = iter(range(20, 1000))
    with client(cpu) as c:
        c.read(["Motor.Hours"])
        cpu.before = lambda fn: cpu.download(DEMO, next(lids)) if fn == "read" else None
        with pytest.raises(S7PlusError, match="being changed"):
            c.read(["Motor.Hours"])
        cpu.before = None
        assert c.read_value("Motor.Hours") == 1200


# ---------------------------------------------------------------------------------------------- only the used blocks
WHOLE = 537                                                     # type information of the whole program


def test_reading_few_names_browses_only_their_blocks(cpu):
    with client(cpu) as c:
        assert c.read_value("Motor.Axis[2].Pos") == 0
        assert c.read_value("MArea.Recipe") == 3
        assert c.write({"Motor.Drive.Current": 2.5})[0]["ok"]
        assert WHOLE not in cpu.explored and 0x92000002 not in cpu.explored      # nor the other data block
        n = len(cpu.explored)
        assert c.read_value("Motor.Hours") == 1200 and len(cpu.explored) == n    # known already
        whole = {v["name"]: v for v in c.browse()}
        assert WHOLE in cpu.explored and set(whole) == set(cpu.program.by_name)


def test_partial_browse_finds_the_same_as_the_whole_one(cpu):
    names = list(cpu.program.by_name)
    with client(cpu) as c:
        parts = {n: c.read([n])[0] for n in names}
        assert WHOLE not in cpu.explored
    with client(cpu) as c:
        c.browse()
        assert {r["name"]: r for r in c.read(names)} == parts
        assert c.write({"Motor.Serial": 1})[0]["error"] == "the variable is read only for HMI"


def test_unknown_names(cpu):
    with client(cpu) as c:
        assert c.read(["Nowhere.x"])[0]["error"] == "unknown name"
        n = len(cpu.explored)
        assert c.read(["Nowhere.x", "nothing"])[0]["error"] == "unknown name" and len(cpu.explored) <= n + 1
        n = len(cpu.explored)
        c.read(["Nowhere.x", "nothing"])
        assert len(cpu.explored) == n and WHOLE not in cpu.explored              # not asked for again
        assert c.read(["Motor.Nothing", "Motor.Hours"])[0]["error"] == "unknown name"
        assert cpu.explored.count(WHOLE) == 1                                    # looked for in the whole program, once
        c.read(["Motor.Nothing", "Types.tNothing"])
        assert cpu.explored.count(WHOLE) == 1


def test_many_blocks_are_browsed_at_once(cpu):
    cpu.download({"dbs": [(i, f"Db{i}", [("v", "Int", i)]) for i in range(1, 31)]})
    with client(cpu) as c:
        assert [r["value"] for r in c.read([f"Db{i}.v" for i in range(1, 31)])] == list(range(1, 31))
        assert cpu.explored == [3, 3, 3, WHOLE]


def test_block_names_with_a_dot_and_like_an_access_sequence(cpu):
    cpu.download({"dbs": [(1, "a", [("b", [("c", "Int", 1)], None)]), (2, "a.b", [("d", "Int", 2)]), (3, "BAD", [("FACE", "Int", 3)])]})
    with client(cpu) as c:
        assert [r["value"] for r in c.read(["a.b.d", "BAD.FACE"])] == [2, 3]
        assert c.read_value("a.b.c") == 1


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
