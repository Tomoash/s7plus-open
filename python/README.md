# s7plus-open (Python)

Client for S7-1500 / S7-1200 CPUs over S7CommPlus with TLS. The package calls the native library of
[s7plus-open](https://github.com/Tomoash/s7plus-open) with ctypes; no .NET installation is needed.

```python
import s7plus_open

cert = s7plus_open.get_certificate("192.168.0.1")
print(cert["sha256"])            # check this once against TIA Portal

with s7plus_open.PlcClient("192.168.0.1") as plc:
    plc.connect(cert_sha256="AA:BB:...")
    print(plc.cpu_state(), plc.cycle_times())
    print(plc.read(["MyDb.Counter", "IArea.Start"]))
```

Command line: `python -m s7plus_open cert 192.168.0.1`, then
`python -m s7plus_open info|blocks|browse|read|alarms|dump 192.168.0.1 --cert AA:BB:...`.

Writing has to be switched on for the client:

```python
with s7plus_open.PlcClient("192.168.0.1", allow_write=True) as plc:
    plc.connect(cert_sha256="AA:BB:...")
    print(plc.write({"MyDb.Setpoint": 12.5, "MyDb.Start": True}))
```

OpenSSL 3: on Windows the libraries of the running Python are used, on Linux / macOS those of the system.
`S7PLUS_OPENSSL_DIR` overrides the folder.

LGPL-3.0-or-later. See the main README for details and the origin of the code.
