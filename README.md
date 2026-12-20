# s7plus-open

Read-only client for S7-1500 and S7-1200 CPUs over S7CommPlus with TLS, for **Python, C#, C and C++** from one
code base.

- CPU state (RUN / STOP) and cycle times (configured and measured)
- blocks (DB, FB, FC, OB) with name, number, language code and the time of the last change of code and interface
- symbolic browse of all variables the CPU offers (DBs, inputs, outputs, memory, timers, counters)
- read by name - **optimized and standard DBs alike**, no PUT/GET needed
- active alarms with texts in a chosen language, comments of variables and blocks
- dump of a CPU to CSV / JSON (blocks, variables, values) to compare before / after a change
- no TIA Portal needed; the certificate of the CPU is pinned, a password is sent only after it matched

It builds on [S7CommPlusDriver](https://github.com/thomas-v2/S7CommPlusDriver) by Thomas Wiens (see
[UPSTREAM.md](UPSTREAM.md) for what was changed).

> **Read only.** This version has no write, RUN/STOP or download functions. Reading still loads the CPU a little
> (similar to an HMI); read large amounts of values in batches and not faster than you need.

## Requirements

- CPU with secure PG/HMI communication: S7-1500 from firmware V2.9, S7-1200 from V4.5 (configured with TIA Portal
  V17 or newer).
- Network access to the CPU on TCP port 102 (ISO-on-TCP).
- OpenSSL 3 (`libssl` / `libcrypto`). Python on Windows brings its own, Linux and macOS have it in the system. Any
  other folder: environment variable `S7PLUS_OPENSSL_DIR`.

## What has been checked

| | Status |
|---|---|
| Reading on a real CPU (CPU 1517F-3 PN, firmware V4.0.4, in RUN): certificate, CPU state, cycle times, blocks, browse of about 200 000 variables, read by name from optimized and standard DBs and I/Q/M, alarms, comments, dump | checked |
| Fake PLC tests (TLS handshake, pinning, error paths) in C# and Python | run on every build |
| Windows x64: C# library, native library, Python wheel, C and C++ examples | built and checked |
| Linux x64 | built by CI, not yet run against a CPU |
| macOS | not built yet |
| CPU with access protection (password), S7-1200, STOP state | not checked yet |
| Writing variables, changing the operating state | **not part of this library**. The underlying driver has such functions, but they are not exposed and have not been checked by this project. |

## Security

- The SHA-256 fingerprint of the CPU certificate is pinned. A connection without a pin is refused; when another device answers, the connection is closed right after the TLS handshake.
- A password of the CPU protection is passed in memory only and is sent only after the certificate matched. The library never stores it.
- No TLS key log is written unless you ask for one (`KeyLogFile` in the driver, for Wireshark).
- The library only reads. Any tool that writes to a CPU or changes its operating state should only do so with the knowledge of the people operating the machine.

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
pip install s7plus_open-0.1.0-py3-none-win_amd64.whl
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

Command line: `python -m s7plus_open info|blocks|browse|read|alarms|dump <host> --cert <sha256> [names]`.

## C#

Not on NuGet.org yet. Use `S7PlusOpen.0.1.0.nupkg` from the releases (add its folder as a local package source) or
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

Needs the .NET SDK (8 or newer), the C toolchain of the platform for NativeAOT (Windows: Visual Studio with
"Desktop development with C++"), and Python with setuptools and wheel. Output in `out/`.

Tests: `dotnet run --project tests/FakePlcTests -c Release` and `pytest python/tests` run against a fake PLC on
localhost (TLS handshake, certificate pinning, large ClientHello cut into TPDUs, error paths).

## Licence

LGPL-3.0-or-later, see [LICENSE](LICENSE) and [COPYING](COPYING). You may use the library in closed-source
programs as long as the library itself stays replaceable (dynamic linking, separate DLL / package) and changes to
it are published under the same licence.

Third-party code and its licences: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

This project is not a product of Siemens AG and is not affiliated with or endorsed by Siemens. SIMATIC, S7-1200,
S7-1500 and TIA Portal are trademarks of Siemens AG.

Česky: [README.cs.md](README.cs.md).
