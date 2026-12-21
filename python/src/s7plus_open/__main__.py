"""Command line: python -m s7plus_open <command> <host> ... LGPL-3.0-or-later."""
from __future__ import annotations

import argparse
import getpass
import json
import os
import sys

from . import PlcClient, S7PlusError, get_certificate


def main(argv=None) -> int:
    p = argparse.ArgumentParser(prog="s7plus_open", description="Access to S7-1500 / S7-1200 over S7CommPlus (TLS).")
    p.add_argument("command", choices=["cert", "info", "blocks", "browse", "read", "write", "alarms", "dump"])
    p.add_argument("host")
    p.add_argument("names", nargs="*", help="read: variable names or access sequences; write: name=value (JSON value, e.g. 12.5, true, \"text\")")
    p.add_argument("--allow-write", action="store_true", help="write: required, the CPU is changed")
    p.add_argument("--cert", help="SHA-256 of the CPU certificate (from the 'cert' command, checked in TIA Portal)")
    p.add_argument("--port", type=int, default=102)
    p.add_argument("--timeout", type=int, default=5000, help="ms")
    p.add_argument("--password", action="store_true", help="ask for the password of the CPU protection")
    p.add_argument("--user", default=None)
    p.add_argument("--lang", type=int, default=1033, help="alarm language (LCID), e.g. 1033, 1031, 1029")
    p.add_argument("--out", default=None, help="dump: folder")
    p.add_argument("--values", action="store_true", help="dump: read the values too")
    p.add_argument("--filter", default=None, help="dump: only values of names starting with this")
    a = p.parse_args(argv)
    try:
        if a.command == "cert":
            _print(get_certificate(a.host, a.port, a.timeout))
            return 0
        if not a.cert:
            p.error("--cert is required (run the 'cert' command first and check the fingerprint in TIA Portal)")
        values = {}
        if a.command == "write":
            if not a.allow_write:
                p.error("write changes values in a running CPU; repeat the command with --allow-write")
            for item in a.names:
                for i in (i for i, c in enumerate(item) if c == "=" and i):
                    try:
                        values[item[:i]] = json.loads(item[i + 1:])
                        break
                    except ValueError:
                        continue                    # a "=" inside the name
                else:
                    p.error(f"name=value with a JSON value is expected, not {item}")
            if not values:
                p.error("nothing to write")
        pw = getpass.getpass("CPU password: ") if a.password else None
        with PlcClient(a.host, a.port, a.timeout, allow_write=a.command == "write") as plc:
            plc.connect(a.cert, pw, a.user)
            if a.command == "info":
                _print({"cpu_state": plc.cpu_state(), "cycle_times": plc.cycle_times()})
            elif a.command == "blocks":
                _print(plc.blocks())
            elif a.command == "browse":
                _print(plc.browse())
            elif a.command == "read":
                _print(plc.read(a.names))
            elif a.command == "write":
                result = plc.write(values)
                _print(result)
                if not all(r["ok"] for r in result):
                    return 1
            elif a.command == "alarms":
                _print(plc.alarms(a.lang))
            elif a.command == "dump":
                out = a.out or os.path.join(os.getcwd(), "s7plus_dump_" + a.host.replace(":", "_"))
                _print(plc.dump(out, values=a.values, value_filter=a.filter))
                print("written to", out, file=sys.stderr)
        return 0
    except S7PlusError as e:
        print(f"error: {e}", file=sys.stderr)
        return 1


def _print(obj) -> None:
    print(json.dumps(obj, ensure_ascii=False, indent=1))


if __name__ == "__main__":
    sys.exit(main())
