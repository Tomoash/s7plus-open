# Changelog

## 0.1.0 - unreleased

First version, read only.

- C# library `S7PlusOpen` (net472, net8.0): certificate of the CPU, connect with a pinned certificate, CPU state,
  cycle times, blocks (DB / FB / FC / OB) with the times of the last change, symbolic browse, read by name or access
  sequence (optimized and standard DBs, I / Q / M, timers, counters), active alarms with texts, comments, raw
  attributes.
- Native library `s7plus_open` (NativeAOT) with a C interface (`include/s7plus_open.h`), results as JSON, and a
  header-only C++ wrapper (`include/s7plus_open.hpp`).
- Python package `s7plus-open` (ctypes, no .NET needed) with a command line and a dump to CSV / JSON.
- Driver: OpenSSL 3 found at run time on .NET 8 (Windows, Linux, macOS names).
- Tests against a fake PLC (C# and Python); checked on an S7-1500 (CPU 1517F-3 PN, FW V4.0) in RUN.
