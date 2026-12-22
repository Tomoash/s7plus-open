"""Client for S7-1500 / S7-1200 CPUs over S7CommPlus with TLS. LGPL-3.0-or-later."""
from __future__ import annotations

import csv
import json
import os
from datetime import datetime, timezone

from . import _native
from ._native import S7PlusError, call, enc

DEFAULT_PORT = 102


def version() -> str:
    return call("s7p_version")


def get_certificate(host: str, port: int = DEFAULT_PORT, timeout_ms: int = 5000) -> dict:
    """TLS handshake only: certificate of the CPU {sha256, subject, issuer, not_before, not_after, self_signed,
    der_base64}. Check sha256 against TIA Portal once, then pass it to PlcClient.connect()."""
    return call("s7p_certificate", enc(host), int(port), int(timeout_ms))


def set_debug(on: bool = True) -> None:
    """Lets the driver write its diagnostics to stdout."""
    _native.lib().s7p_set_debug(1 if on else 0)


class PlcClient:
    """One connection. Reads; writes only with allow_write=True.

        with PlcClient("192.168.0.1") as plc:
            plc.connect(cert_sha256="AA:BB:...")
            print(plc.cpu_state(), plc.cycle_times())
            print(plc.read(["MyDb.Counter", "IArea.Start"]))

    browse_timeout_ms: time to wait for the large answers of a browse (the first read by name browses too).
    """

    def __init__(self, host: str, port: int = DEFAULT_PORT, timeout_ms: int = 5000,
                 allow_write: bool = False, browse_timeout_ms: int = 30000):
        if not str(host or "").strip():
            raise ValueError("host is empty")
        self.host, self.port, self.timeout_ms = str(host).strip(), int(port), int(timeout_ms)
        self._h = _native.lib().s7p_open(enc(self.host), self.port, self.timeout_ms)
        if not self._h:
            raise S7PlusError("could not create the client")
        call("s7p_set_browse_timeout", self._h, int(browse_timeout_ms))
        if allow_write:
            call("s7p_allow_write", self._h, 1)

    # ------------------------------------------------------------------------------------------ connection
    def connect(self, cert_sha256: str, password: str | None = None, user: str | None = None) -> "PlcClient":
        """Connects with the pinned certificate. The password (only when the CPU protection asks for one) is sent
        only after the certificate matched."""
        call("s7p_connect", self._handle(), enc(cert_sha256), enc(password), enc(user))
        return self

    def close(self) -> None:
        if self._h:
            _native.lib().s7p_close(self._h)
            self._h = 0

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

    def __del__(self):
        try:
            self.close()
        except Exception:  # noqa: BLE001 - interpreter shutdown
            pass

    def _handle(self) -> int:
        if not self._h:
            raise S7PlusError("client is closed")
        return self._h

    # ------------------------------------------------------------------------------------------ queries
    def cpu_state(self) -> dict:
        """{mode: run|stop|unknown, raw, verified}"""
        return call("s7p_cpu_state", self._handle())

    def cycle_times(self) -> dict:
        """{configured_max_ms, configured_min_ms, measured_max_ms, measured_min_ms, last_ms}"""
        return call("s7p_cycle_times", self._handle())

    def blocks(self, max_number: int = 9999, max_ob_number: int = 999) -> list[dict]:
        """DB / FB / FC / OB: {type, number, name, language_code, code_changed, interface_changed (UTC ISO),
        standard_access (DB only), rid}"""
        return call("s7p_blocks", self._handle(), int(max_number), int(max_ob_number))

    def browse(self) -> list[dict]:
        """All variables the CPU offers by name: {name, access, type, softdatatype, optimized_offset,
        standard_offset, standard_bit, read_only}"""
        return call("s7p_browse", self._handle())

    def read(self, names) -> list[dict]:
        """Reads by symbolic name (as browse() returns it) or access sequence ("8A0E0001.A"):
        [{name, ok, type, value, text} | {name, ok: False, error, error_code}]

        A program download is noticed for data blocks: the names are browsed and read again. For I / Q / M, timers and
        counters use has_changed(). S7PlusError "being changed": the program changed several times during the read."""
        if isinstance(names, str):
            names = [names]
        return call("s7p_read", self._handle(), enc(json.dumps(list(names))))

    def read_value(self, name: str):
        r = self.read([name])[0]
        if not r["ok"]:
            raise S7PlusError(f"{name}: {r.get('error')}", int(r.get("error_code") or 0))
        return r["value"]

    # ------------------------------------------------------------------------------------------ writing
    def write(self, values: dict) -> list[dict]:
        """Writes {name: value}, names as browse() returns them. Only with allow_write=True.

        Result per item: {name, ok} | {name, ok: False, error, error_code}; error_code 0 = the value was not sent
        (unknown name, wrong type, out of range, read only for HMI). Before anything is sent the program of the CPU is
        checked for changes and browsed again if needed. S7PlusError: the CPU did not confirm the request; whether the
        values were taken over is then not known.

        Numbers and bool as they are, text for String / WString / Char / WChar, Time and Time_Of_Day in ms, LTime in
        ns, Date / LDT / DTL as ISO text without a time zone (Date also in days since 1990, LDT in ns since 1970)."""
        items = [{"name": str(n), "value": v} for n, v in values.items()]
        try:
            doc = json.dumps(items, allow_nan=False)
        except (TypeError, ValueError) as e:
            raise S7PlusError(f"value cannot be written: {e}") from e
        return call("s7p_write", self._handle(), enc(doc))

    def write_value(self, name: str, value) -> None:
        r = self.write({name: value})[0]
        if not r["ok"]:
            raise S7PlusError(f"{name}: {r.get('error')}", int(r.get("error_code") or 0))

    def has_changed(self, names) -> bool:
        """True when the program of the CPU was changed and the addresses of these names are no longer valid."""
        return call("s7p_has_changed", self._handle(), enc(json.dumps(list(names))))

    def refresh(self) -> None:
        """Forgets the browsed variables; the next browse(), read() or write() asks the CPU again."""
        call("s7p_refresh", self._handle())

    def read_attributes(self, rid: int, attribute_ids) -> list[dict]:
        return call("s7p_read_attributes", self._handle(), int(rid), enc(json.dumps([int(a) for a in attribute_ids])))

    def alarms(self, language_id: int = 1033) -> list[dict]:
        """Active alarms with texts in the language (LCID, 1033 = en-US, 1031 = de-DE, 1029 = cs-CZ)."""
        return call("s7p_alarms", self._handle(), int(language_id))

    def comments(self, rid: int) -> dict:
        """Comments of the variables (XML per language) and of the block; rid e.g. 0x8A0E0000 + DB number."""
        return call("s7p_comments", self._handle(), int(rid))

    # ------------------------------------------------------------------------------------------ dump
    def dump(self, folder: str, values: bool = False, value_filter: str | None = None, batch: int = 500) -> dict:
        """Writes blocks.csv, variables.csv, alarms.json, summary.json (and values.csv when values=True; only names
        starting with value_filter when given). Read only."""
        os.makedirs(folder, exist_ok=True)
        summary = {"host": self.host, "time": datetime.now(timezone.utc).isoformat(timespec="seconds"),
                   "library": version()}
        summary["cpu_state"] = self.cpu_state()
        summary["cycle_times"] = self.cycle_times()
        blocks = self.blocks()
        _csv(os.path.join(folder, "blocks.csv"), blocks)
        summary["blocks"] = {t: sum(1 for b in blocks if b["type"] == t) for t in ("DB", "FB", "FC", "OB")}
        variables = self.browse()
        _csv(os.path.join(folder, "variables.csv"), variables)
        summary["variables"] = len(variables)
        try:
            alarms = self.alarms()
        except S7PlusError as e:
            alarms = {"error": str(e)}
        with open(os.path.join(folder, "alarms.json"), "w", encoding="utf-8") as f:
            json.dump(alarms, f, ensure_ascii=False, indent=1)
        if values:
            names = [v["name"] for v in variables if not value_filter or v["name"].startswith(value_filter)]
            rows = []
            for i in range(0, len(names), batch):
                for r in self.read(names[i:i + batch]):
                    rows.append({"name": r["name"], "ok": r["ok"], "type": r.get("type"),
                                 "text": r.get("text") if r["ok"] else r.get("error")})
            _csv(os.path.join(folder, "values.csv"), rows)
            summary["values"] = len(rows)
        with open(os.path.join(folder, "summary.json"), "w", encoding="utf-8") as f:
            json.dump(summary, f, ensure_ascii=False, indent=1)
        return summary


def _csv(path: str, rows: list[dict]) -> None:
    keys = list(rows[0].keys()) if rows else ["empty"]
    with open(path, "w", newline="", encoding="utf-8-sig") as f:
        w = csv.DictWriter(f, fieldnames=keys, delimiter=";", extrasaction="ignore")
        w.writeheader()
        w.writerows(rows)
