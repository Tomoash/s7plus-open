# s7plus-open

Client for S7-1500 and S7-1200 CPUs over S7CommPlus with TLS, for **Python, C#, C and C++** from one
code base.

- CPU state (RUN / STOP) and cycle times (configured and measured)
- blocks (DB, FB, FC, OB) with name, number, language code and the time of the last change of code and interface
- symbolic browse of all variables the CPU offers (DBs, inputs, outputs, memory, timers, counters)
- read by name - **optimized and standard DBs alike**, no PUT/GET needed
- write by name, off until it is switched on for the client
- active alarms with texts in a chosen language, comments of variables and blocks
- dump of a CPU to CSV / JSON (blocks, variables, values) to compare before / after a change
- no TIA Portal needed; the certificate of the CPU is pinned, a password is sent only after it matched

It builds on [S7CommPlusDriver](https://github.com/thomas-v2/S7CommPlusDriver) by Thomas Wiens (see
[UPSTREAM.md](UPSTREAM.md) for what was changed).

> **Writing is off by default** and has to be switched on for each client. There are no RUN/STOP or download
> functions. Writing has so far been tested against a simulated CPU only, **not on a real one** - try it on a test
> system first. Reading loads the CPU a little (similar to an HMI); read large amounts of values in batches and not
> faster than you need.

## Requirements

- CPU with secure PG/HMI communication: S7-1500 from firmware V2.9, S7-1200 from V4.5 (configured with TIA Portal
  V17 or newer).
- Network access to the CPU on TCP port 102 (ISO-on-TCP).
- OpenSSL 3 (`libssl` / `libcrypto`). Python on Windows brings its own, Linux and macOS have it in the system. Any
  other folder: environment variable `S7PLUS_OPENSSL_DIR`.

## What has been checked

| | Status |
|---|---|
| Reading on a real CPU with version 0.1 (CPU 1517F-3 PN, firmware V4.0.4, in RUN): certificate, CPU state, cycle times, blocks, browse of about 200 000 variables, read by name from optimized and standard DBs and I/Q/M, alarms, comments, dump | checked |
| Fake PLC tests (TLS handshake, pinning, error paths) in C# and Python | run on every build |
| Browse, read, write and the detection of a download against a simulated CPU | run on every build |
| Writing on a real CPU, the attribute "read only for HMI", detection of a download, browse of single data blocks | **not checked yet** |
| Windows x64: C# library, native library, Python wheel, C and C++ examples | built and checked |
| Linux x64, Linux arm64 | built by CI, not yet run against a CPU |
| macOS | not built yet |
| CPU with access protection (password), S7-1200, STOP state | not checked yet |
| Changing the operating state, download | **not part of this library** |

## Security

- The SHA-256 fingerprint of the CPU certificate is pinned. A connection without a pin is refused; when another device answers, the connection is closed right after the TLS handshake.
- A password of the CPU protection is passed in memory only and is sent only after the certificate matched. The library never stores it.
- No TLS key log is written unless you ask for one (`KeyLogFile` in the driver, for Wireshark).
- Writing is refused until the program switches it on for the client. Write only with the knowledge of the people operating the machine; the library cannot know what a value does there. Interlocks belong in the PLC program.
- Before a write the program in the CPU is checked for changes (time of the interface of the data block, id and type of I / Q / M tags). After a download the variables are browsed again.
- After every read by name the time of the interface of the used data blocks is read as well (one small request). When it changed, the variables are browsed and read again, so a value never comes from the place where another variable is now. For I / Q / M, timers and counters call `has_changed` from time to time; access sequences are not checked.
- The first read of a few names browses only the data blocks they are in. With more than 10 blocks, or when a name is not found, the whole program is browsed.

## The certificate comes first

The CPU identifies itself with a (usually self-signed) certificate. Read its SHA-256 fingerprint once, compare it
with the certificate of the CPU in TIA Portal (device configuration -> Protection & Security -> Certificate
manager), then pin it. If another device answers on that address, the connection is closed right after the TLS
handshake - before a session is set up and before a password is used.

```
python -m s7plus_open cert 192.168.0.1
```

## Python

Not on PyPI yet. Install the wheel from the [releases](https://github.com/Tomoash/s7plus-open/releases) or build it
(see Build):

```
pip install s7plus_open-0.2.1-py3-none-win_amd64.whl
```

```python
import s7plus_open

with s7plus_open.PlcClient("192.168.0.1") as plc:
    plc.connect(cert_sha256="AA:BB:CC:...")          # fingerprint checked in TIA Portal
    print(plc.cpu_state())                            # {'mode': 'run', 'raw': 3, 'verified': True}
    print(plc.cycle_times())                          # {'configured_max_ms': 150, 'measured_max_ms': 2.2, ...}
    for b in plc.blocks():
        print(b["type"], b["number"], b["name"], b["code_changed"])
    names = [v["name"] for v in plc.browse()]
    print(plc.read(["MyDb.Counter", "MyStandardDb.Speed", "IArea.Start"]))
    print(plc.alarms(language_id=1033))
    plc.dump("dump_folder", values=True, value_filter="MyDb.")
```

Writing:

```python
with s7plus_open.PlcClient("192.168.0.1", allow_write=True) as plc:
    plc.connect(cert_sha256="AA:BB:CC:...")
    for r in plc.write({"MyDb.Setpoint": 12.5, "MyDb.Start": True, "MyDb.Name": "batch 7"}):
        print(r["name"], "written" if r["ok"] else r["error"])
```

Every variable has its own result; a value that does not fit the type is refused, not rounded or cut. The variables of
one call are not written in the same cycle for certain. If the CPU does not confirm the request, an exception says so:
the values may or may not have been taken over.

| Type | Value |
|---|---|
| Bool | `true` / `false`, 0 / 1 |
| Byte, Word, DWord, LWord, SInt ... ULInt | whole number in the range of the type |
| Real, LReal | number |
| Char, WChar, String, WString | text, not longer than declared |
| Date | ISO text (`2026-12-21`) or days since 1990-01-01 |
| Time, Time_Of_Day | ms |
| LTime | ns |
| LDT | ISO text without a time zone or ns since 1970-01-01 |
| DTL | ISO text without a time zone |

Other types (timers, counters, pointers, whole structs and arrays) cannot be written.

Command line: `python -m s7plus_open info|blocks|browse|read|alarms|dump <host> --cert <sha256> [names]`,
`python -m s7plus_open write <host> --cert <sha256> --allow-write MyDb.Setpoint=12.5`.

## C#

Not on NuGet.org yet. Use `S7PlusOpen.0.2.1.nupkg` from the releases (add its folder as a local package source) or
reference `src/S7PlusOpen/S7PlusOpen.csproj` directly.

```csharp
using S7PlusOpen;

var cert = PlcClient.GetCertificate("192.168.0.1");
using (var plc = new PlcClient("192.168.0.1"))
{
    plc.Connect("AA:BB:CC:...");
    Console.WriteLine(plc.GetCpuState().Mode);
    foreach (var r in plc.Read(new[] { "MyDb.Counter", "IArea.Start" }))
        Console.WriteLine($"{r.Name} = {r.Text}");
}
```

Targets .NET Framework 4.7.2 and .NET 8 (64-bit). OpenSSL 3 is not part of the package: on .NET 8 the platform names are tried (and `S7PLUS_OPENSSL_DIR`), on .NET Framework `libssl-3-x64.dll` / `libcrypto-3-x64.dll` must be found by Windows (application folder or PATH).

The driver writes its messages to the console. In a service or a program with its own output send them elsewhere, once at
the start: `S7CommPlusDriver.DriverLog.Writer = text => log.Debug(text);` (`null` = no messages).

## C and C++

The native library `s7plus_open` (`.dll`, `.so`, `.dylib`) needs no .NET runtime. Results are JSON documents.

```c
#include "s7plus_open.h"

s7p_handle h = s7p_open("192.168.0.1", 102, 5000);
char *r = s7p_connect(h, "AA:BB:CC:...", NULL, NULL);   /* {"ok":true,"result":true} */
s7p_free(r);
r = s7p_read(h, "[\"MyDb.Counter\",\"IArea.Start\"]");
puts(r);
s7p_free(r);
s7p_close(h);
```

```cpp
#include "s7plus_open.hpp"

s7p::Client plc("192.168.0.1");
plc.connect("AA:BB:CC:...");
std::string values = plc.read({"MyDb.Counter", "IArea.Start"});   // parse with your JSON library
```

See [include/s7plus_open.h](include/s7plus_open.h) and [examples](examples).

## API overview

| Python | C# | C | Result |
|---|---|---|---|
| `get_certificate(host)` | `PlcClient.GetCertificate` | `s7p_certificate` | sha256, subject, validity |
| `connect(cert, password, user)` | `Connect` | `s7p_connect` | - |
| `cpu_state()` | `GetCpuState` | `s7p_cpu_state` | run / stop / unknown |
| `cycle_times()` | `GetCycleTimes` | `s7p_cycle_times` | ms |
| `blocks()` | `GetBlocks` | `s7p_blocks` | DB / FB / FC / OB with change times |
| `browse()` | `Browse` | `s7p_browse` | name, access, type |
| `read(names)` | `Read` | `s7p_read` | value, text, type per name |
| `write({name: value})` | `Write` | `s7p_write` | ok or error per name |
| `has_changed(names)`, `refresh()` | `HasChanged`, `Refresh` | `s7p_has_changed`, `s7p_refresh` | program changed since the browse |
| `alarms(lcid)` | `GetActiveAlarms` | `s7p_alarms` | texts, state, timestamps |
| `comments(rid)` | `GetComments` | `s7p_comments` | XML per language |
| `read_attributes(rid, ids)` | `ReadAttributes` | `s7p_read_attributes` | raw attributes of CPU objects |

Names are the ones `browse()` returns: `DbName.Struct.Member`, `IArea.<tag>`, `QArea.<tag>`, `MArea.<tag>`,
`S7Timers.<tag>`. An access sequence (`8A0E0001.A`) works as well.

## Notes and limits

- Block times are the times the CPU reports for the last change of the code and of the interface (UTC). The
  language is reported as the raw code of the CPU.
- `standard_access` of a DB comes from a block attribute that was true exactly for the DBs without optimized
  access on the tested CPU.
- FB, FC and OB are found by number (up to 9999 / 999 by default); DBs come from the complete list of the CPU.
- The STOP value of the operating state has not been checked on a CPU yet (`verified` is false for it).
- The password of the CPU protection (access levels) is passed to the driver as it is; it has not been tested with
  a protected CPU yet.
- 64-bit only.

## Build

```
python build.py            # NuGet package, native library for this machine, Python wheel, offline tests
```

Needs the .NET SDK (9 or newer), the C toolchain of the platform for NativeAOT (Windows: Visual Studio with
"Desktop development with C++"), and Python with setuptools and wheel. Output in `out/`.

Tests: `dotnet run --project tests/FakePlcTests -c Release` and `pytest python/tests` run against a fake PLC on
localhost (TLS handshake, certificate pinning, large ClientHello cut into TPDUs, error paths) and a simulated CPU
(browse, read, write, download).

## Licence

LGPL-3.0-or-later, see [LICENSE](LICENSE) and [COPYING](COPYING). You may use the library in closed-source
programs as long as the library itself stays replaceable (dynamic linking, separate DLL / package) and changes to
it are published under the same licence.

Third-party code and its licences: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

This project is not a product of Siemens AG and is not affiliated with or endorsed by Siemens. SIMATIC, S7-1200,
S7-1500 and TIA Portal are trademarks of Siemens AG.

Česky: [README.cs.md](README.cs.md).
