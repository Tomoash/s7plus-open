# Third-party notices

## S7CommPlusDriver

`src/S7CommPlusDriver` - Copyright (C) 2023 Thomas Wiens, https://github.com/thomas-v2/S7CommPlusDriver,
LGPL-3.0 (see `LICENSE`, `COPYING`). Changes are listed in [UPSTREAM.md](UPSTREAM.md). It is compiled into the
C# package and the native library.

The network part (`Net/S7Client.cs`, `Net/MsgSocket.cs`, `Net/S7Consts.cs`) is based on Sharp7 (part of Snap7),
Copyright (C) Davide Nardella, http://snap7.sourceforge.net, LGPL-3.0 or later.

## zlib.net

`src/Zlib.net` - ComponentAce zlib.net, a C# port of zlib (Jean-loup Gailly and Mark Adler). Licence in
`src/Zlib.net/LICENSE`, in the NuGet package `licenses/zlib.net/LICENSE` (BSD-style). It is compiled into the C# package and the native library.

## OpenSSL

OpenSSL 3 (Apache-2.0, https://www.openssl.org/source/license.html) is used at run time but **not shipped** with this
project: the Python package uses the OpenSSL libraries of the running Python (Windows) or of the system
(Linux, macOS), the C# package and the native library load `libssl` / `libcrypto` of the system or from
`S7PLUS_OPENSSL_DIR`. If you ship OpenSSL with your application, add its licence there.

## .NET runtime (native library)

The native library `s7plus_open` is built with .NET NativeAOT and contains parts of the .NET runtime
(MIT, https://github.com/dotnet/runtime/blob/main/LICENSE.TXT).
