# Changelog

## Unreleased

- **Reading notices a program download.** `read` checks the time of the interface of the used data blocks after the
  values. Before, it returned values from the old addresses as valid until `has_changed` was called. I / Q / M, timers and
  counters are still checked by `has_changed` only.
- **Reading a few names no longer browses the whole program**, only the data blocks the names are in.
- A download during a browse is noticed (the times of change are read before the browse, not after it).
- A variable whose name looks like an access sequence (`BAD.FACE`) is found by its name.
- Not checked on a real CPU yet.

## 0.2.1 - 2026-12-22

- Data that is no valid S7CommPlus (another device behind the address, a disturbed connection) ends the connection
  with an error. Before, the exception in the receive thread ended the whole process.
- The receive thread is a background thread: a connection that was not closed no longer keeps a program or a service
  from ending. A connection closed by the driver is reported to the waiting request at once.
- `SSL_CTX` and `SSL` are freed on `Close` (before, every connect left about 14 kB behind).
- `S7CommPlusDriver.DriverLog.Writer` takes the messages of the driver; the default is the console as before.
- The socket can be closed by the receive thread and the caller at the same time (before, a rare
  `NullReferenceException`).
- The NuGet package, the Python wheel and the native zip contain the GPL text the LGPL refers to, the third-party notices
  (now with Sharp7) and the licence of zlib.net.
- The offline tests of the receive thread, closing and messages also run on .NET Framework 4.7.2 (Windows).

## 0.2.0 - 2026-12-21

- **Writing variables by name** (`write` / `Write` / `s7p_write`, command line `write`). It is off until it is switched
  on for the client (`allow_write=True`, `AllowWrite`, `s7p_allow_write`). Values that do not fit the type are refused,
  never rounded or cut; variables marked as read only for HMI are refused; result per variable. Still no RUN/STOP and no
  download.
- Before a write the program in the CPU is checked for changes. After a download the addresses are browsed again, so a
  value does not end up in the place where another variable used to be. `has_changed` / `refresh` do the same for reading.
- `browse` reports `read_only`.
- Large programs: the browse has its own timeout (30 s, `browse_timeout_ms`).
- `read` with access sequences only no longer browses first.
- A request without an answer closes the connection; before, a late answer could be taken for the answer to the next one.
- Connecting to an address that does not answer ends after the timeout of the client, not of the operating system;
  closing a connection no longer takes up to 2 s.
- A connect could time out now and then on a busy computer: two threads used the TLS connection at the same time.
- Simulated CPU for the tests (`python/tests/sim_cpu.py`): browse, read, write, download, access protection.
- CI builds Linux arm64 too.

## 0.1.0 - 2026-12-20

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
