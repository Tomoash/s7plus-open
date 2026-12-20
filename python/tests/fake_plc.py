"""Minimal fake PLC on 127.0.0.1 for offline tests: ISO-on-TCP (COTP), InitSSL and a TLS 1.3 handshake inside COTP
data packets, then one dummy answer per request. It drops TPDUs longer than 1024 bytes like a real CPU."""
from __future__ import annotations

import datetime
import hashlib
import os
import socket
import ssl
import tempfile
import threading


def make_cert(cn: str):
    """Self-signed EC certificate -> (cert_pem_path, key_pem_path, der)."""
    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import ec
    from cryptography.x509.oid import NameOID

    key = ec.generate_private_key(ec.SECP256R1())
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, cn)])
    now = datetime.datetime.now(datetime.timezone.utc)
    cert = (x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key())
            .serial_number(x509.random_serial_number()).not_valid_before(now - datetime.timedelta(days=1))
            .not_valid_after(now + datetime.timedelta(days=30)).sign(key, hashes.SHA256()))
    d = tempfile.mkdtemp(prefix="s7plus_fake_")
    cp, kp = os.path.join(d, "cert.pem"), os.path.join(d, "key.pem")
    with open(cp, "wb") as f:
        f.write(cert.public_bytes(serialization.Encoding.PEM))
    with open(kp, "wb") as f:
        f.write(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8,
                                  serialization.NoEncryption()))
    return cp, kp, cert.public_bytes(serialization.Encoding.DER)


def sha256_colon(der: bytes) -> str:
    h = hashlib.sha256(der).hexdigest().upper()
    return ":".join(h[i:i + 2] for i in range(0, len(h), 2))


def _read_exact(s: socket.socket, n: int) -> bytes | None:
    buf = b""
    while len(buf) < n:
        chunk = s.recv(n - len(buf))
        if not chunk:
            return None
        buf += chunk
    return buf


def _read_packet(s: socket.socket) -> bytes | None:
    hdr = _read_exact(s, 4)
    if hdr is None:
        return None
    rest = _read_exact(s, ((hdr[2] << 8) | hdr[3]) - 4)
    return None if rest is None else hdr + rest


def _write_data(s: socket.socket, data: bytes) -> None:
    for i in range(0, len(data), 900):
        chunk = data[i:i + 900]
        size = 7 + len(chunk)
        s.sendall(bytes([3, 0, size >> 8, size & 0xFF, 2, 0xF0, 0x80]) + chunk)


def _frame(version: int, data: bytes) -> bytes:
    return bytes([0x72, version, len(data) >> 8, len(data) & 0xFF]) + data + bytes([0x72, version, 0, 0])


class FakePlc:
    def __init__(self, cert_pem: str, key_pem: str):
        self.ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        self.ctx.minimum_version = ssl.TLSVersion.TLSv1_3
        self.ctx.load_cert_chain(cert_pem, key_pem)
        self.sock = socket.socket()
        self.sock.bind(("127.0.0.1", 0))
        self.sock.listen(1)
        self.port = self.sock.getsockname()[1]
        self.tls_version = None
        self.requests_after_handshake = 0
        self.largest_tls_packet = 0
        self.error = ""
        self.done = threading.Event()
        threading.Thread(target=self._run, daemon=True).start()

    def close(self):
        self.sock.close()

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    def _run(self):
        try:
            conn, _ = self.sock.accept()
            conn.settimeout(4)
            with conn:
                if _read_packet(conn) is None:                         # COTP connection request
                    return
                cc = bytearray(36)
                cc[0], cc[3], cc[4], cc[5] = 3, 36, 31, 0xD0
                conn.sendall(bytes(cc))
                req = _read_packet(conn)                               # InitSSL (plain)
                if req is None:
                    return
                version, seq_hi, seq_lo = req[8], req[7 + 4 + 7], req[7 + 4 + 8]
                _write_data(conn, _frame(version, bytes([0x32, 0, 0, 0x05, 0xB3, 0, 0, seq_hi, seq_lo, 0, 0])))
                inc, out = ssl.MemoryBIO(), ssl.MemoryBIO()
                tls = self.ctx.wrap_bio(inc, out, server_side=True)
                handshaken = False
                while True:
                    if not handshaken:
                        try:
                            tls.do_handshake()
                            handshaken = True
                            self.tls_version = tls.version()
                        except ssl.SSLWantReadError:
                            pass
                    if handshaken:                                    # data may follow Finished in the same packet
                        while True:
                            try:
                                data = tls.read(65536)
                            except ssl.SSLWantReadError:
                                break
                            if not data:
                                return
                            self.requests_after_handshake += 1
                            tls.write(_frame(data[1], bytes([0x32, 0, 0, 0x04, 0xCA, 0, 0, 0, 1, 0, 0])))
                    pending = out.read()
                    if pending:
                        _write_data(conn, pending)
                    p = _read_packet(conn)
                    if p is None or len(p) - 4 > 1024:                # a CPU drops oversized TPDUs
                        return
                    self.largest_tls_packet = max(self.largest_tls_packet, len(p) - 7)
                    inc.write(p[7:])
        except (OSError, ssl.SSLError) as e:
            self.error = f"{type(e).__name__}: {e}"
        finally:
            self.done.set()
