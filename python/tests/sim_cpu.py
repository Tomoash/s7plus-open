"""Simulated S7-1500 for offline tests: S7CommPlus over TLS 1.3 on 127.0.0.1 with data blocks, I / Q / M areas, symbolic
browse, read and write. Written for the client of this repository; it knows only the functions that client uses and
is no replacement for a test with a real CPU (the error codes in particular are made up).

    with SimCpu() as cpu:
        ... PlcClient("127.0.0.1", cpu.port) ... connect(cpu.fingerprint) ...
        cpu.get("Motor.Speed"), cpu.set("Motor.Speed", 12.5), cpu.download(other_program)
"""
from __future__ import annotations

import datetime
import hashlib
import os
import re
import shutil
import socket
import ssl
import struct
import tempfile
import threading
import time

# error values of single items (made up, only "not 0" matters)
ERR_NOT_FOUND = 0x8000000000010001
ERR_TYPE = 0x8000000000010002
ERR_ACCESS = 0x8000000000010003

FN_EXPLORE, FN_CREATE, FN_DELETE, FN_SETVAR = 0x04BB, 0x04CA, 0x04D4, 0x04F2
FN_SETMULTI, FN_GETMULTI, FN_GETSUB, FN_INITSSL = 0x0542, 0x054C, 0x0586, 0x05B3

# type name -> (soft data type, protocol data type, array of bytes / words)
TYPES = {
    "Bool": (1, 0x01), "Byte": (2, 0x0A), "Char": (3, 0x02), "Word": (4, 0x0B), "Int": (5, 0x07), "DWord": (6, 0x0C),
    "DInt": (7, 0x08), "Real": (8, 0x0E), "Date": (9, 0x03), "Time_Of_Day": (10, 0x04), "Time": (11, 0x08),
    "String": (19, 0x02), "LReal": (48, 0x0F), "ULInt": (49, 0x05), "LInt": (50, 0x09), "LWord": (51, 0x0D),
    "USInt": (52, 0x02), "UInt": (53, 0x03), "UDInt": (54, 0x04), "SInt": (55, 0x06), "WChar": (61, 0x03),
    "WString": (62, 0x03), "LTime": (64, 0x11), "LDT": (66, 0x10), "DTL": (67, 0x17),
}
SIZES = {"Bool": 1, "Byte": 1, "Char": 1, "USInt": 1, "SInt": 1, "Word": 2, "Int": 2, "UInt": 2, "Date": 2, "WChar": 2,
         "LReal": 8, "ULInt": 8, "LInt": 8, "LWord": 8, "LTime": 8, "LDT": 8, "DTL": 12}
DTL_ID = 0x02000043
DTL_STAMP = 0x10FF4AD6DFD5774C
AREAS = {"IArea": (80, 0x90010000), "QArea": (81, 0x90020000), "MArea": (82, 0x90030000)}
DATA, AREA_DATA = 2550, 3736                                  # sub area of the values (DB / I, Q, M)

# (name, type, start value[, "ro"]); a list instead of a type is a struct
DEMO = {
    "dbs": [
        (1, "Motor", [
            ("Start", "Bool", False), ("Speed", "Real", 0.0), ("Setpoint", "Int", 0), ("Counter", "DInt", 0),
            ("Name", "String[20]", "pump 1"), ("Text", "WString[20]", "čerpadlo"), ("Hours", "UDInt", 1200),
            ("Limits", "Array[0..3] of Int", [10, 20, 30, 40]), ("Serial", "UInt", 4711, "ro"),
            ("Drive", [("Current", "Real", 1.5), ("Fault", "Bool", False)], None),
            ("Axis", ("Array[1..2]", [("Pos", "LReal", 0.0), ("Enable", "Bool", False)]), None),
        ]),
        (2, "Types", [
            ("tByte", "Byte", 1), ("tWord", "Word", 2), ("tDWord", "DWord", 3), ("tLWord", "LWord", 4), ("tSInt", "SInt", -5),
            ("tUSInt", "USInt", 6), ("tLInt", "LInt", -7), ("tULInt", "ULInt", 8), ("tChar", "Char", "A"),
            ("tWChar", "WChar", "ž"), ("tDate", "Date", 12000), ("tTod", "Time_Of_Day", 3600000), ("tTime", "Time", 1500),
            ("tLTime", "LTime", 1500000000), ("tLdt", "LDT", 1700000000000000000), ("tDtl", "DTL", "2026-01-02T03:04:05"),
        ]),
    ],
    "areas": {"IArea": [("Sensor", "Bool", True), ("Level", "Int", 512)], "QArea": [("Valve", "Bool", False)],
              "MArea": [("Flag", "Bool", False), ("Recipe", "Int", 3)]},
}


# ---------------------------------------------------------------------------------------------- numbers of variable length
def vlq(v: int) -> bytes:
    out = [v & 0x7F]
    v >>= 7
    while v:
        out.append((v & 0x7F) | 0x80)
        v >>= 7
    return bytes(reversed(out))


def svlq(v: int) -> bytes:
    out = [v & 0x7F]
    while not -0x40 <= v < 0x40:
        v >>= 7
        out.append((v & 0x7F) | 0x80)
    return bytes(reversed(out))


def vlq64(v: int, signed: bool = False) -> bytes:
    """64 bit: at most 9 bytes, the ninth one carries 8 bits."""
    limit = (-(1 << 55) <= v < (1 << 55)) if signed else v < (1 << 56)
    if limit:
        return svlq(v) if signed else vlq(v)
    low, rest, out = v & 0xFF, v >> 8, []
    for _ in range(8):
        out.append((rest & 0x7F) | 0x80)
        rest >>= 7
    return bytes(reversed(out)) + bytes([low])


class Reader:
    def __init__(self, data: bytes, pos: int = 0):
        self.d, self.p = data, pos

    def take(self, n: int) -> bytes:
        if self.p + n > len(self.d):
            raise ValueError("request is too short")
        b = self.d[self.p:self.p + n]
        self.p += n
        return b

    def uint(self, n: int) -> int:
        return int.from_bytes(self.take(n), "big")

    def vlq(self, signed: bool = False, wide: bool = False) -> int:
        v = 0
        for i in range(8 if wide else 5):
            b = self.uint(1)
            if i == 0 and signed and b & 0x40:
                v = -1
            v = (v << (6 if i == 0 and signed else 7)) | (b & (0x3F if i == 0 and signed else 0x7F))
            if not b & 0x80:
                return v
        return (v << 8) | self.uint(1) if wide else v

    def value(self):
        """(flags, data type, value) of one PValue."""
        flags, dt = self.uint(1), self.uint(1)
        if flags & 0x30:
            return flags, dt, [self._scalar(dt) for _ in range(self.vlq())]
        return flags, dt, self._scalar(dt)

    def _scalar(self, dt: int):
        if dt in (0x01, 0x02, 0x0A):
            return self.uint(1)
        if dt == 0x06:
            return struct.unpack(">b", self.take(1))[0]
        if dt == 0x07:
            return struct.unpack(">h", self.take(2))[0]
        if dt in (0x03, 0x0B):
            return self.uint(2)
        if dt in (0x0C, 0x12):
            return self.uint(4)
        if dt in (0x0D, 0x10):
            return self.uint(8)
        if dt in (0x04, 0x13):
            return self.vlq()
        if dt == 0x08:
            return self.vlq(signed=True)
        if dt == 0x05:
            return self.vlq(wide=True)
        if dt in (0x09, 0x11):
            return self.vlq(signed=True, wide=True)
        if dt == 0x0E:
            return struct.unpack(">f", self.take(4))[0]
        if dt == 0x0F:
            return struct.unpack(">d", self.take(8))[0]
        if dt == 0x14:
            self.vlq()
            return self.take(self.vlq())
        if dt == 0x15:
            return self.take(self.vlq()).decode("utf-8")
        if dt == 0x17:
            sid = self.uint(4)
            if 0x02000000 < sid < 0x02FFFFFF:                   # packed system type (DTL)
                stamp, _flags = self.uint(8), self.vlq()
                return sid, stamp, self.take(self.vlq())
            out = {}
            while True:
                key = self.vlq()
                if not key:
                    return out
                out[key] = self.value()
        if dt == 0x00:
            return None
        raise ValueError(f"data type 0x{dt:02X} is not supported")


def pv(dt: int, v, array: bool = False) -> bytes:
    """PValue: flags, data type, value."""
    if array:
        return bytes([0x10, dt]) + vlq(len(v)) + b"".join(_enc(dt, x) for x in v)
    return bytes([0, dt]) + _enc(dt, v)


def _enc(dt: int, v) -> bytes:
    if dt in (0x01, 0x02, 0x0A):
        return bytes([int(v)])
    if dt == 0x06:
        return struct.pack(">b", v)
    if dt == 0x07:
        return struct.pack(">h", v)
    if dt in (0x03, 0x0B):
        return struct.pack(">H", v)
    if dt in (0x0C, 0x12):
        return struct.pack(">I", v)
    if dt in (0x0D, 0x10):
        return struct.pack(">Q", v)
    if dt == 0x04:
        return vlq(v)
    if dt == 0x08:
        return svlq(v)
    if dt == 0x05:
        return vlq64(v)
    if dt in (0x09, 0x11):
        return vlq64(v, signed=True)
    if dt == 0x0E:
        return struct.pack(">f", v)
    if dt == 0x0F:
        return struct.pack(">d", v)
    if dt == 0x15:
        b = v.encode("utf-8")
        return vlq(len(b)) + b
    raise ValueError(dt)


# ---------------------------------------------------------------------------------------------- program
class Item:
    """One readable value."""

    def __init__(self, name: str, typ: str, maxlen: int, value, read_only: bool):
        self.name, self.typ, self.maxlen, self.value, self.read_only = name, typ, maxlen, value, read_only

    def encode(self) -> bytes:
        dt, v = TYPES[self.typ][1], self.value
        if self.typ == "Char":
            return pv(dt, ord(v))
        if self.typ == "WChar":
            return pv(dt, ord(v))
        if self.typ == "String":
            b = v.encode("latin-1")
            return pv(dt, bytes([self.maxlen, len(b)]) + b.ljust(self.maxlen, b"\0"), True)
        if self.typ == "WString":
            u = [ord(c) for c in v]
            return pv(dt, [self.maxlen, len(u)] + u + [0] * (self.maxlen - len(u)), True)
        if self.typ == "DTL":
            t = datetime.datetime.fromisoformat(v)
            raw = struct.pack(">HBBBBBBI", t.year, t.month, t.day, 0, t.hour, t.minute, t.second, t.microsecond * 1000)
            return bytes([0, dt]) + struct.pack(">IQ", DTL_ID, DTL_STAMP) + vlq(2) + vlq(len(raw)) + raw
        return pv(dt, v)

    def write(self, flags: int, dt: int, v) -> int:
        """Stores a written PValue; returns an item error (0 = ok). Type and length must fit like in a CPU."""
        array = self.typ in ("String", "WString")
        if dt != TYPES[self.typ][1] or bool(flags & 0x10) != array:
            return ERR_TYPE
        if array:
            if v[0] != self.maxlen or v[1] > self.maxlen or len(v) < v[1] + 2 or len(v) > self.maxlen + 2:
                return ERR_TYPE
            chars = v[2:2 + v[1]]
            self.value = bytes(chars).decode("latin-1") if self.typ == "String" else "".join(map(chr, chars))
        elif self.typ == "DTL":
            sid, stamp, raw = v
            if sid != DTL_ID or stamp != DTL_STAMP or len(raw) != 12:
                return ERR_TYPE
            y, mo, d, _w, h, mi, s, ns = struct.unpack(">HBBBBBBI", raw)
            self.value = datetime.datetime(y, mo, d, h, mi, s, ns // 1000).isoformat()
        elif self.typ in ("Char", "WChar"):
            self.value = chr(v)
        else:
            self.value = bool(v) if self.typ == "Bool" else v
        return 0


class Program:
    """Flat items by address plus the type information objects of the browse."""

    def __init__(self, spec: dict, first_lid: int = 9, stamp_ns: int = 1_700_000_000_000_000_000):
        self.items: dict[tuple, Item] = {}
        self.by_name: dict[str, Item] = {}
        self.types: dict[int, bytes] = {}                       # relation id -> type info object
        self.dbs: dict[int, dict] = {}
        self.first_lid = first_lid
        self._next = 0x91000001
        for number, name, members in spec.get("dbs", []):
            rid = 0x8A0E0000 | number
            ti = 0x92000000 | number
            self.dbs[rid] = {"number": number, "name": name, "ti": ti, "stamp": stamp_ns}
            self._type(ti, members, [(name, rid, ())])
        for area, members in spec.get("areas", {}).items():
            rid, ti = AREAS[area]
            self._type(ti, members, [(area, rid, ())])

    def _type(self, rid: int, members: list, places: list) -> int:
        """Type info object of a struct used at all the given places (name, area, lids); returns its size."""
        elems, names, offset = [], [], 0
        for i, m in enumerate(members):
            name, typ, start = m[0], m[1], m[2]
            ro = len(m) > 3 and m[3] == "ro"
            lid = self.first_lid + i
            names.append(name)
            flags = 0x0800 | 0x0200 | 0x0080 | (0x0400 if ro else 0)       # visible, accessible, optimized, read only
            here = [(f"{p}.{name}", a, ids + (lid,)) for p, a, ids in places]
            if isinstance(typ, list):                                       # struct
                sub = self._new()
                size = self._type(sub, typ, here)
                info = (12, struct.pack("<HHIIIIIII", 0, 0, offset, offset, sub, 0, 0, 0, 0))
                sdt = 17
            elif isinstance(typ, tuple):                                    # array of struct
                lo, hi = _bounds(typ[0])
                sub = self._new()
                size = self._type(sub, typ[1], [(f"{p}[{lo + k}]", a, ids + (k, 1))
                                                for p, a, ids in here for k in range(hi - lo + 1)])
                info = (13, struct.pack("<HHIIiIIIIIIII", 0, 0, offset, offset, lo, hi - lo + 1, size, size, sub, 0, 0, 0, 0))
                sdt, size = 17, size * (hi - lo + 1)
            else:
                arr = re.fullmatch(r"(Array\[.*\]) of (.*)", typ)
                base = arr.group(2) if arr else typ
                text = re.fullmatch(r"(W?String)\[(\d+)\]", base)
                maxlen = int(text.group(2)) if text else 0
                base = text.group(1) if text else base
                sdt, size = TYPES[base][0], SIZES.get(base, 4) if not text else maxlen + 2
                if arr:
                    lo, hi = _bounds(arr.group(1))
                    info = (10, struct.pack("<HHIIiI", 0, maxlen, offset, offset, lo, hi - lo + 1))
                    for p, a, ids in here:
                        for k in range(hi - lo + 1):
                            self._item(f"{p}[{lo + k}]", a, ids + (k,), base, maxlen, start[k], ro)
                    size *= hi - lo + 1
                else:
                    info = ((9, struct.pack("<HHII", 0, maxlen, offset, offset)) if text
                            else (8, struct.pack("<HH", offset, offset)))
                    for p, a, ids in here:
                        self._item(p, a, ids, base, maxlen, start, ro)
            offset += size
            crc = int.from_bytes(hashlib.sha256(name.encode()).digest()[:4], "big")
            elems.append(struct.pack("<II", lid, crc) + bytes([sdt]) + struct.pack(">H", flags | info[0] << 12) + b"\0" + info[1])
        self.types[rid] = _obj(rid, 511, [(1502, pv(0x04, offset))],
                               lists=_blocks(0xAB, elems, struct.pack("<I", 1))
                               + _blocks(0xAC, [bytes([len(n.encode())]) + n.encode() + b"\0" for n in names], b""))
        return offset

    def _new(self) -> int:
        self._next += 1
        return self._next

    def _item(self, name, area, ids, typ, maxlen, value, ro):
        it = Item(name, typ, maxlen, value, ro)
        self.items[(area, ids)] = it
        self.by_name[name] = it


def _bounds(s: str) -> tuple[int, int]:
    m = re.fullmatch(r"Array\[(-?\d+)\.\.(-?\d+)\]", s)
    return int(m.group(1)), int(m.group(2))


def _blocks(tag: int, elems: list[bytes], head: bytes) -> bytes:
    """List of elements in blocks of limited length, closed by an empty block."""
    out, block = bytes([tag]), head
    for e in elems:
        if len(block) + len(e) > 60000:
            out += struct.pack(">H", len(block)) + block
            block = b""
        block += e
    return out + struct.pack(">H", len(block)) + block + b"\0\0"


def _obj(rid: int, cls: int, attrs: list, children: bytes = b"", lists: bytes = b"") -> bytes:
    return (b"\xA1" + struct.pack(">I", rid) + vlq(cls) + vlq(0) + vlq(0)
            + b"".join(b"\xA3" + vlq(a) + v for a, v in attrs) + lists + children + b"\xA2")


# ---------------------------------------------------------------------------------------------- network
def make_cert(cn: str = "sim-cpu") -> tuple[bytes, bytes, bytes]:
    """Self-signed certificate -> (certificate PEM, key PEM, DER)."""
    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import ec
    from cryptography.x509.oid import NameOID

    key = ec.generate_private_key(ec.SECP384R1())
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, cn)])
    now = datetime.datetime.now(datetime.timezone.utc)
    cert = (x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key())
            .serial_number(x509.random_serial_number()).not_valid_before(now - datetime.timedelta(days=1))
            .not_valid_after(now + datetime.timedelta(days=3650)).sign(key, hashes.SHA384()))
    return (cert.public_bytes(serialization.Encoding.PEM),
            key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()),
            cert.public_bytes(serialization.Encoding.DER))


def _exact(s: socket.socket, n: int) -> bytes:
    buf = b""
    while len(buf) < n:
        chunk = s.recv(n - len(buf))
        if not chunk:
            raise ConnectionError("closed")
        buf += chunk
    return buf


def _packet(s: socket.socket) -> bytes:
    hdr = _exact(s, 4)
    return hdr + _exact(s, ((hdr[2] << 8) | hdr[3]) - 4)


def _cotp(s: socket.socket, data: bytes) -> None:
    for i in range(0, len(data), 1017):
        chunk = data[i:i + 1017]
        s.sendall(struct.pack(">BBH", 3, 0, 7 + len(chunk)) + bytes([2, 0xF0, 0x80 if i + 1017 >= len(data) else 0]) + chunk)


class SimCpu:
    def __init__(self, program: dict | None = None, host: str = "127.0.0.1", port: int = 0, password: bool = False,
                 tags_per_request: int = 20, version: str = "1;6ES7 517-3FP00-0AB0;V4.0"):
        self.program = Program(program or DEMO)
        self.locked = password                                  # access level "no access" until any password is sent
        self.tags_per_request, self.version = tags_per_request, version
        self.run = True
        self.lock = threading.RLock()
        self.requests: list[str] = []                           # function names in the order they came
        self.explored: list[int] = []                           # relation ids, 537 = type information of the whole program
        self.before = None                                      # called with the function name before every answer
        self.writes: list[tuple] = []                           # (name, value)
        self.errors: list[str] = []
        self.delay = 0.0                                        # answer later (timeouts)
        self.browse_delay = 0.0
        self.reject_writes = False                              # whole request refused, no item errors
        cert, key, der = make_cert()
        h = hashlib.sha256(der).hexdigest().upper()
        self.fingerprint = ":".join(h[i:i + 2] for i in range(0, len(h), 2))
        self.ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        self.ctx.minimum_version = ssl.TLSVersion.TLSv1_3
        d = tempfile.mkdtemp(prefix="s7plus_sim_")
        try:
            for name, data in (("c.pem", cert), ("k.pem", key)):
                with open(os.path.join(d, name), "wb") as f:
                    f.write(data)
            self.ctx.load_cert_chain(os.path.join(d, "c.pem"), os.path.join(d, "k.pem"))
        finally:
            shutil.rmtree(d, ignore_errors=True)
        self.sock = socket.create_server((host, port))
        self.port = self.sock.getsockname()[1]
        self.conns: set[socket.socket] = set()
        self._stop = False
        threading.Thread(target=self._accept, daemon=True).start()

    # ------------------------------------------------------------------------------------------ control
    def get(self, name: str):
        with self.lock:
            return self.program.by_name[name].value

    def set(self, name: str, value) -> None:
        with self.lock:
            self.program.by_name[name].value = value

    def download(self, program: dict, first_lid: int = 9) -> None:
        """Another program: new addresses and a new time of the interface, open connections stay."""
        with self.lock:
            self.program = Program(program, first_lid, time.time_ns())

    def drop(self) -> None:
        """Closes all connections."""
        for c in list(self.conns):
            try:
                c.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass

    def close(self) -> None:
        self._stop = True
        self.sock.close()
        self.drop()

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    # ------------------------------------------------------------------------------------------ connection
    def _accept(self):
        while not self._stop:
            try:
                conn, _ = self.sock.accept()
            except OSError:
                return
            conn.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
            self.conns.add(conn)
            threading.Thread(target=self._serve, args=(conn,), daemon=True).start()

    def _serve(self, conn: socket.socket):
        try:
            with conn:
                self._session(conn)
        except (ConnectionError, OSError):
            pass
        except Exception as e:                                  # noqa: BLE001 - shown by the test
            self.errors.append(f"{type(e).__name__}: {e}")
        finally:
            self.conns.discard(conn)

    def _session(self, conn: socket.socket):
        cr = _packet(conn)
        # connection confirm: references, class 0, TPDU size 1024 and both TSAPs back = 36 bytes
        conn.sendall(bytes([3, 0, 0, 36, 31, 0xD0, cr[8], cr[9], 0, 1, 0, 0xC0, 1, 10]) + cr[14:36])
        req = _packet(conn)
        r = Reader(req, 7 + 4)
        r.take(3)
        if r.uint(2) != FN_INITSSL:
            return
        r.take(2)
        _cotp(conn, _frames(1, struct.pack(">BHHHHB", 0x32, 0, FN_INITSSL, 0, r.uint(2), 0) + vlq64(0) + b"\0" * 4)[0])
        inc, out = ssl.MemoryBIO(), ssl.MemoryBIO()
        tls = self.ctx.wrap_bio(inc, out, server_side=True)
        ready, body = False, b""
        state = {"open": not self.locked}
        while True:
            if not ready:
                try:
                    tls.do_handshake()
                    ready = True
                except ssl.SSLWantReadError:
                    pass
            while ready:                                        # data may follow Finished in the same packet
                try:
                    rec = tls.read(65536)
                except ssl.SSLWantReadError:
                    break
                if not rec:
                    return
                n = (rec[2] << 8) | rec[3]
                body += rec[4:4 + n]
                if len(rec) < n + 8:                            # more fragments follow
                    continue
                answer, body = self._answer(body, state), b""
                for frame in _frames(rec[1], answer) if answer else []:
                    tls.write(frame)                            # one TLS record per fragment, one TPDU per record
                    _cotp(conn, out.read())
            pending = out.read()
            if pending:
                _cotp(conn, pending)
            p = _packet(conn)
            if len(p) > 1024:                                   # a CPU drops TPDUs that are too long
                return
            inc.write(p[7:])

    # ------------------------------------------------------------------------------------------ functions
    def _answer(self, body: bytes, state: dict) -> bytes | None:
        r = Reader(body)
        r.take(3)
        fn = r.uint(2)
        r.take(2)
        seq, _session, _flags = r.uint(2), r.uint(4), r.uint(1)
        names = {FN_EXPLORE: "explore", FN_CREATE: "create", FN_DELETE: "delete", FN_SETVAR: "setvar",
                 FN_SETMULTI: "write", FN_GETMULTI: "read", FN_GETSUB: "getsub"}
        self.requests.append(names.get(fn, hex(fn)))
        if self.before:
            self.before(self.requests[-1])
        if self.delay:
            time.sleep(self.delay)
        head = struct.pack(">BHHHHB", 0x32, 0, fn, 0, seq, 0)
        with self.lock:
            if fn == FN_CREATE:
                version = b"\0\x17" + struct.pack(">I", 314) + vlq(319) + pv(0x15, self.version) + b"\0"
                return head + vlq64(0) + b"\x02" + vlq(0x70000390) + vlq(0x70000391) + _obj(0x70000390, 287, [(306, version)]) + b"\0" * 4
            if fn == FN_DELETE:
                return head + vlq64(0) + struct.pack(">I", r.uint(4)) + b"\0" * 4
            if fn == FN_GETMULTI:
                r.uint(4)
                n = r.vlq()
                r.vlq()
                items = [self._address(r) for _ in range(n)]
                return head + self._read(items, state) + vlq((seq + self._integrity(r)) & 0xFFFFFFFF) + b"\0" * 4
            if fn == FN_SETMULTI:
                return head + self._write(r, state, seq) + b"\0" * 4
            if fn == FN_GETSUB:
                r.uint(4)
                r.take(3)
                addr = r.vlq()
                iid = self._integrity(r, 2)
                value = pv(0x04, 1 if state["open"] else 4) if addr == 1842 else pv(0x02, os.urandom(20), True)
                return head + vlq64(0) + b"\0" + value + vlq((seq + iid) & 0xFFFFFFFF) + b"\0" * 4
            if fn == FN_SETVAR:
                r.uint(4)
                r.vlq()
                addr = r.vlq()
                r.value()
                if addr == 1846:                                # any password opens the simulated CPU
                    state["open"] = True
                return head + vlq64(0) + vlq((seq + self._integrity(r, 1)) & 0xFFFFFFFF) + b"\0" * 4
            if fn == FN_EXPLORE:
                return self._explore(r, head, seq)
        return None

    @staticmethod
    def _integrity(r: Reader, extra: int = 0) -> int:
        """Skips the object qualifier and returns the IntegrityId behind it."""
        r.uint(4)
        for _ in range(3):
            r.vlq()
            r.value()
        r.take(1 + extra)
        return r.vlq()

    @staticmethod
    def _address(r: Reader) -> tuple:
        r.vlq()                                                 # symbol CRC, 0 = not checked
        area, n = r.vlq(), r.vlq()
        sub = r.vlq()
        return area, sub, tuple(r.vlq() for _ in range(n - 1))

    def _read(self, items: list, state: dict) -> bytes:
        good, bad = b"", b""
        for i, (area, sub, ids) in enumerate(items, 1):
            v = self._attribute(area, sub, ids)
            if v is None and sub in (DATA, AREA_DATA):
                item = self.program.items.get((area, ids))
                if item is not None:
                    v = item.encode() if state["open"] else ERR_ACCESS
            if isinstance(v, bytes):
                good += vlq(i) + v
            else:
                bad += vlq(i) + vlq64(v or ERR_NOT_FOUND)
        return vlq64(1 if bad else 0) + good + b"\0" + bad + b"\0"

    def _attribute(self, area: int, sub: int, ids: tuple) -> bytes | None:
        db = self.program.dbs.get(area)
        if area == 201 and sub == 1037:
            return pv(0x08, self.tags_per_request if ids[0] >= 1000 else 100)
        if area == 52:
            return {2168: pv(0x08, 3 if self.run else 1), 2171: pv(0x11, 150_000_000), 2172: pv(0x11, 1_000_000),
                    2173: pv(0x11, 2_200_000), 2174: pv(0x11, 900_000), 2175: pv(0x11, 1_100_000)}.get(sub)
        if db is None:
            return None
        if sub == DATA:
            return pv(0x12, db["ti"]) if ids == (1,) else None
        return {233: pv(0x15, db["name"]), 2521: pv(0x03, db["number"]), 2522: pv(0x01, 0), 2523: pv(0x03, 5),
                2529: pv(0x10, db["stamp"]), 2543: pv(0x10, db["stamp"])}.get(sub)

    def _write(self, r: Reader, state: dict, seq: int) -> bytes:
        obj, n = r.uint(4), r.vlq()
        fields = r.vlq()
        if obj:                                                 # session setup, no IntegrityId
            return vlq64(0) + b"\0" + vlq(0)
        items = [self._address(r) for _ in range(n)]
        if sum(4 + len(ids) for _a, _s, ids in items) != fields:
            raise ValueError("wrong number of address fields")
        values = {}
        while True:
            i = r.vlq()
            if not i:
                break
            values[i] = r.value()
        iid = self._integrity(r)
        tail = vlq((seq + iid) & 0xFFFFFFFF)
        if self.reject_writes:
            return vlq64(ERR_ACCESS) + b"\0" + tail
        bad = b""
        for i, (area, _sub, ids) in enumerate(items, 1):
            item = self.program.items.get((area, ids))
            err = ERR_NOT_FOUND if item is None else 0 if state["open"] else ERR_ACCESS
            err = err or item.write(*values[i])
            if err:
                bad += vlq(i) + vlq64(err)
            else:
                self.writes.append((item.name, item.value))
        return vlq64(1 if bad else 0) + bad + b"\0" + tail

    def _explore(self, r: Reader, head: bytes, seq: int) -> bytes:
        rid = r.uint(4)
        self.explored.append(rid)
        r.vlq()
        r.take(3)
        filtered = r.uint(1) == 1
        if filtered:
            r._scalar(0x17) if r.d[r.p] != 0 else r.value()
            r.take(1)
        for _ in range(r.vlq()):
            r.vlq()
        iid = r.vlq()
        head += vlq64(0) + struct.pack(">I", rid) + vlq((seq + iid) & 0xFFFFFFFF)
        if rid == 3:                                            # the PLC program: tree, or a flat list of DBs
            dbs = b"".join(_obj(x, 2574, [(233, pv(0x15, d["name"])), (2521, pv(0x03, d["number"]))])
                           for x, d in self.program.dbs.items())
            objs = dbs if filtered else _obj(3, 2520, [], children=dbs)
        elif rid == 537:                                        # all type information
            if self.browse_delay:
                time.sleep(self.browse_delay)
            objs = _obj(537, 534, [], children=b"".join(self.program.types.values()))
        else:
            objs = self.program.types.get(rid, b"")
        return head + objs + b"\0" * 4


def _frames(version: int, data: bytes) -> list[bytes]:
    parts = [data[i:i + 980] for i in range(0, len(data), 980)]
    out = [bytes([0x72, version]) + struct.pack(">H", len(p)) + p for p in parts]
    out[-1] += bytes([0x72, version, 0, 0])
    return out
