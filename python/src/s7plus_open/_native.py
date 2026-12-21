"""Loads the s7plus-open native library (C ABI) with ctypes. LGPL-3.0-or-later."""
from __future__ import annotations

import ctypes
import glob
import json
import os
import sys
import threading

_LOCK = threading.Lock()
_LIB = None

if sys.platform == "win32":
    LIB_NAME = "s7plus_open.dll"
elif sys.platform == "darwin":
    LIB_NAME = "libs7plus_open.dylib"
else:
    LIB_NAME = "libs7plus_open.so"


class S7PlusError(Exception):
    """Error of the library or the CPU. code = driver error code, step = where the connect stopped."""

    def __init__(self, message: str, code: int = 0, step: str | None = None):
        super().__init__(message)
        self.code = code
        self.step = step


def _candidates():
    env = os.environ.get("S7PLUS_OPEN_LIB")
    if env:
        yield env
    here = os.path.dirname(os.path.abspath(__file__))
    yield os.path.join(here, LIB_NAME)
    # source checkout: out/native/<rid>/ next to the python folder
    root = os.path.dirname(os.path.dirname(os.path.dirname(here)))
    yield from sorted(glob.glob(os.path.join(root, "out", "native", "*", LIB_NAME)))


def _openssl_dir() -> str | None:
    """Folder with the OpenSSL 3 libraries of this Python (Windows), used when S7PLUS_OPENSSL_DIR is not set."""
    if os.environ.get("S7PLUS_OPENSSL_DIR"):
        return os.environ["S7PLUS_OPENSSL_DIR"]
    if sys.platform != "win32":
        return None                                   # libssl.so.3 / libssl.3.dylib of the system
    try:
        import _ssl
        dirs = [os.path.dirname(_ssl.__file__)]
    except (ImportError, AttributeError):
        dirs = []
    dirs += [os.path.join(sys.base_prefix, "DLLs"), sys.base_prefix]
    for d in dirs:
        if glob.glob(os.path.join(d, "libssl-3*.dll")):
            return d
    return None


def lib():
    global _LIB
    with _LOCK:
        if _LIB is not None:
            return _LIB
        errors = []
        for path in _candidates():
            if not os.path.isfile(path):
                continue
            try:
                l = ctypes.CDLL(path)
                break
            except OSError as e:
                errors.append(f"{path}: {e}")
        else:
            raise S7PlusError(f"Native library {LIB_NAME} not found or not loadable. Set S7PLUS_OPEN_LIB to its path. "
                              + "; ".join(errors))
        cp, i32, i64, u32 = ctypes.c_char_p, ctypes.c_int, ctypes.c_int64, ctypes.c_uint32
        res = ctypes.c_void_p                         # char* that must be released with s7p_free
        sig = {
            "s7p_free": ([ctypes.c_void_p], None),
            "s7p_version": ([], res),
            "s7p_set_openssl_dir": ([cp], None),
            "s7p_set_debug": ([i32], None),
            "s7p_certificate": ([cp, i32, i32], res),
            "s7p_open": ([cp, i32, i32], i64),
            "s7p_connect": ([i64, cp, cp, cp], res),
            "s7p_close": ([i64], None),
            "s7p_cpu_state": ([i64], res),
            "s7p_cycle_times": ([i64], res),
            "s7p_blocks": ([i64, i32, i32], res),
            "s7p_browse": ([i64], res),
            "s7p_read": ([i64, cp], res),
            "s7p_allow_write": ([i64, i32], res),
            "s7p_write": ([i64, cp], res),
            "s7p_has_changed": ([i64, cp], res),
            "s7p_refresh": ([i64], res),
            "s7p_set_browse_timeout": ([i64, i32], res),
            "s7p_read_attributes": ([i64, u32, cp], res),
            "s7p_alarms": ([i64, i32], res),
            "s7p_comments": ([i64, u32], res),
        }
        for name, (args, ret) in sig.items():
            f = getattr(l, name)
            f.argtypes, f.restype = args, ret
        d = _openssl_dir()
        if d:
            l.s7p_set_openssl_dir(d.encode("utf-8"))
        _LIB = l
        return l


def enc(s: str | None):
    return None if s is None else str(s).encode("utf-8")


def call(name: str, *args):
    """Calls a function that returns a JSON envelope; returns its result or raises S7PlusError."""
    l = lib()
    p = getattr(l, name)(*args)
    if not p:
        raise S7PlusError(f"{name}: no answer from the native library")
    try:
        doc = json.loads(ctypes.string_at(p).decode("utf-8"))
    finally:
        l.s7p_free(p)
    if not doc.get("ok"):
        raise S7PlusError(doc.get("error") or "unknown error", int(doc.get("code") or 0), doc.get("step"))
    return doc.get("result")
