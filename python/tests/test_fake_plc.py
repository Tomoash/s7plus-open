"""Offline tests of the Python package and the native library against a fake PLC on localhost."""
import pytest

import s7plus_open
from s7plus_open import PlcClient, S7PlusError

from fake_plc import FakePlc, make_cert, sha256_colon

ERR_CERT_MISMATCH = 0x03300000


@pytest.fixture(scope="module")
def certs():
    return make_cert("fake-plc"), make_cert("other-plc")


def test_version():
    assert s7plus_open.version() == s7plus_open.__version__


def test_certificate_is_reported(certs):
    (cp, kp, der), _ = certs
    with FakePlc(cp, kp) as plc:
        info = s7plus_open.get_certificate("127.0.0.1", plc.port, 4000)
        plc.done.wait(5)
    assert info["sha256"] == sha256_colon(der)
    assert "fake-plc" in info["subject"] and info["self_signed"] is True
    assert plc.tls_version == "TLSv1.3"
    assert 0 < plc.largest_tls_packet <= 1017


def test_wrong_pin_stops_before_the_session(certs):
    (cp, kp, _der), (_c2, _k2, other) = certs
    with FakePlc(cp, kp) as plc:
        c = PlcClient("127.0.0.1", plc.port, 4000)
        with pytest.raises(S7PlusError) as e:
            c.connect(sha256_colon(other), password="not-used")
        c.close()
        plc.done.wait(5)
    assert e.value.code == ERR_CERT_MISMATCH and e.value.step == "tls"
    assert plc.requests_after_handshake <= 1


def test_pin_is_required():
    c = PlcClient("127.0.0.1", 1, 500)
    with pytest.raises(S7PlusError, match="fingerprint is missing"):
        c.connect("")
    c.close()


def test_unreachable_port_gives_tcp_step():
    c = PlcClient("127.0.0.1", 1, 1000)
    with pytest.raises(S7PlusError) as e:
        c.connect("AA" * 32)
    c.close()
    assert e.value.step == "tcp"


def test_closed_client_raises():
    c = PlcClient("127.0.0.1")
    c.close()
    with pytest.raises(S7PlusError, match="closed"):
        c.cpu_state()


def test_not_connected_query_is_an_error_not_a_crash():
    with PlcClient("127.0.0.1") as c:
        with pytest.raises(S7PlusError, match="Not connected"):
            c.blocks()
