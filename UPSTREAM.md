# Origin of the code

`src/S7CommPlusDriver` and `src/Zlib.net` come from
[thomas-v2/S7CommPlusDriver](https://github.com/thomas-v2/S7CommPlusDriver) (LGPL-3.0, Copyright (C) 2023 Thomas
Wiens), commit `dbd61e447c7aaf4486cf1f1fe0201212a6bd93c8` (2026-03-24). Zlib.net keeps its own licence
(`src/Zlib.net/LICENSE`). The licence texts are in `LICENSE` (LGPL-3.0) and `COPYING` (GPL-3.0, which the LGPL
refers to).

Everything else (`src/S7PlusOpen`, `src/S7PlusOpen.Native`, `include`, `python`, `examples`, `tests`) is new and
under the same licence, LGPL-3.0-or-later.

Upstream calls itself a development version. Of its write functions s7plus-open uses `WriteValues()` only (writing
variables, off by default); the function that changes the operating state is not used.

## Changes to the driver

All changes in the C# sources are marked with `BA:`.

| File | Change |
|---|---|
| `S7CommPlusDriver.csproj` | SDK-style project, targets net472 and net8.0 (NativeAOT compatible), Zlib.net compiled into the same assembly, no bundled OpenSSL binaries |
| `OpenSSL/DllNames.*.cs`, `Native.cs` | OpenSSL library names chosen at build time for net472 (`-p:OpenSslNaming=x64` or `plain`); bindings for the peer certificate (`SSL_get1_peer_certificate`, `i2d_X509`, `X509_free`) |
| `OpenSSL/Resolver.cs` (new) | on .NET 8 / NativeAOT the OpenSSL 3 libraries are looked up at run time: `S7PLUS_OPENSSL_DIR`, then `libssl-3-x64.dll`, `libssl-3.dll`, `libssl.so.3`, `libssl.3.dylib` |
| `OpenSSL/OpenSSLConnector.cs` | `GetPeerCertificateDer()`; a lock around the TLS object - the calling thread and the receive thread used it at the same time and a connect could time out |
| `Net/S7Client.cs` | TLS key log only when `KeyLogFile` is set (upstream always wrote `key_*.log` into the working directory); `GetPeerCertificateDer()`; `TlsGroups` - only classic key exchange groups are offered (with OpenSSL 3.5 the default ClientHello carries a post-quantum key share and has about 1450 bytes, the CPU accepts TPDUs up to 1024 bytes and resets the connection); TLS data larger than one TPDU are cut into several data TPDUs (upstream TODO); packets are built in their own buffer, not in the buffer of the receive thread; `MaxTlsPacket`; `Disconnect()` closes the socket before it waits for the receive thread; the receive thread has its own error variable |
| `Net/MsgSocket.cs` | `Connect()` ends after `ConnectTimeout`; upstream waited for the timeout of the operating system; sending and receiving no longer share one error variable; two threads may close the socket at the same time |
| `ClientApi/Browser.cs` | `VarInfo.HmiReadonly` - attribute "HMI read only" of the variable or of a struct it is in |
| `Net/S7Client.cs`, `S7CommPlusConnection.cs` (receiving) | an exception in the receive thread ends the connection (`OnReceiveFailed`), not the process; length in the PDU header checked; background thread; `SSL_CTX` / `SSL` freed in `Disconnect()` |
| `OpenSSL/OpenSSLConnector.cs` (`Dispose`) | frees the SSL object at once; calls after that do nothing |
| `DriverLog.cs` (new) | messages of the driver go to `DriverLog.Writer` instead of `Console.WriteLine` |
| `Net/S7Consts.cs` | `errTlsNoPeerCertificate`, `errTlsCertificateMismatch` |
| `S7CommPlusConnection.cs` | `PinnedCertificateSha256` (checked right after the TLS handshake, before the session is set up and before a password is used), `HandshakeOnly`, `KeyLogFile`, `Port`, `PeerCertificateDer`, `PeerCertificateSha256`; a failed InitSSL answer no longer returns 0; `ConnectStep` (where `Connect()` stopped - InitSSL and TLS time out with the same code); `TlsGroups`, `MaxTlsPacket`; `BrowseTimeoutMs`; `Abort()`; `WriteValues()` reports an error for every item when the CPU refuses the whole request (upstream returned no error); `BrowseBlocks()` - the variables of some data blocks only; `GetListOfDatablocks()` waits as long as a browse; `ExploreObject()` - explore of one object without its children; OpenSSL resolver registered in `Connect()` |
| removed | `OpenSSL-dll-x64`, `OpenSSL-dll-x86` (binaries), `S7CommPlusGUIBrowser`, `DriverTest`, `plc`, old project files |
