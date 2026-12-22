"""Builds s7plus-open: NuGet package, native library (NativeAOT), Python wheel, and runs the offline tests.

    python build.py                     # everything for this machine
    python build.py --rid linux-x64     # native library for another runtime id (needs that toolchain)
    python build.py --skip-tests

Needs: .NET SDK 9 or newer, the C toolchain of the platform for NativeAOT (Windows: Visual Studio with
"Desktop development with C++"; Linux: clang, zlib1g-dev), Python 3.9+ with setuptools and wheel.
Output: out/nuget, out/native/<rid>, out/python.
"""
from __future__ import annotations

import argparse
import glob
import os
import platform
import shutil
import subprocess
import sys

ROOT = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(ROOT, "out")
LIB = {"win": "s7plus_open.dll", "linux": "libs7plus_open.so", "osx": "libs7plus_open.dylib"}


def host_rid() -> str:
    arch = "arm64" if platform.machine().lower() in ("arm64", "aarch64") else "x64"
    if sys.platform == "win32":
        return f"win-{arch}"
    return f"osx-{arch}" if sys.platform == "darwin" else f"linux-{arch}"


def run(cmd, env=None, cwd=ROOT):
    print("+", " ".join(cmd), flush=True)
    subprocess.run(cmd, check=True, env=env, cwd=cwd)


def vswhere_env() -> dict:
    """NativeAOT on Windows calls vswhere.exe to find the linker; put its folder on PATH."""
    env = dict(os.environ)
    inst = os.path.join(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)"), "Microsoft Visual Studio", "Installer")
    if os.path.isdir(inst):
        env["PATH"] = inst + os.pathsep + env.get("PATH", "")
    return env


def copy_licences(folder: str) -> None:
    """LGPL, the GPL it refers to, and the notices of the third-party code compiled into the library."""
    for name in ("LICENSE", "COPYING", "THIRD_PARTY_NOTICES.md"):
        shutil.copy2(os.path.join(ROOT, name), folder)
    zlib = os.path.join(folder, "licenses", "zlib.net")
    os.makedirs(zlib, exist_ok=True)
    shutil.copy2(os.path.join(ROOT, "src", "Zlib.net", "LICENSE"), zlib)


def import_lib(rid: str, native_dir: str) -> None:
    """Windows: s7plus_open.lib (import library for C / C++), written by the NativeAOT linker."""
    libs = glob.glob(os.path.join(ROOT, "src", "S7PlusOpen.Native", "bin", "Release", "*", rid, "native", "s7plus_open.lib"))
    if libs:
        shutil.copy2(max(libs, key=os.path.getmtime), native_dir)
    else:
        print("note: import library s7plus_open.lib not found")

def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--rid", default=host_rid())
    ap.add_argument("--skip-tests", action="store_true")
    ap.add_argument("--no-nuget", action="store_true")
    ap.add_argument("--no-native", action="store_true")
    ap.add_argument("--no-wheel", action="store_true")
    a = ap.parse_args()
    os.makedirs(OUT, exist_ok=True)

    if not a.no_nuget:
        run(["dotnet", "pack", "src/S7PlusOpen/S7PlusOpen.csproj", "-c", "Release", "-o", os.path.join(OUT, "nuget"), "-nologo"])

    native_dir = os.path.join(OUT, "native", a.rid)
    lib_name = LIB[a.rid.split("-")[0]]
    if not a.no_native:
        shutil.rmtree(native_dir, ignore_errors=True)
        run(["dotnet", "publish", "src/S7PlusOpen.Native/S7PlusOpen.Native.csproj", "-c", "Release", "-r", a.rid,
             "-o", native_dir, "-nologo"], env=vswhere_env() if sys.platform == "win32" else None)
        for f in glob.glob(os.path.join(native_dir, "*")):           # keep the library (and symbols of it) only
            name = os.path.basename(f)
            if not name.startswith(("s7plus_open", "libs7plus_open")):
                os.remove(f)
            elif not a.rid.startswith("win") and name.startswith("s7plus_open."):
                # NativeAOT names it like the assembly (s7plus_open.so); the usual name on Linux / macOS is lib*.so
                os.replace(f, os.path.join(native_dir, "lib" + name))
        if a.rid.startswith("win"):
            import_lib(a.rid, native_dir)
        shutil.copy2(os.path.join(ROOT, "include", "s7plus_open.h"), native_dir)
        shutil.copy2(os.path.join(ROOT, "include", "s7plus_open.hpp"), native_dir)
        copy_licences(native_dir)

    pkg = os.path.join(ROOT, "python", "src", "s7plus_open")
    if not a.no_wheel and os.path.isfile(os.path.join(native_dir, lib_name)):
        for old in glob.glob(os.path.join(pkg, "*s7plus_open.*")):
            if not old.endswith(".py"):
                os.remove(old)
        shutil.copy2(os.path.join(native_dir, lib_name), pkg)
        copy_licences(os.path.join(ROOT, "python"))                    # licence texts travel in the wheel
        shutil.rmtree(os.path.join(ROOT, "python", "build"), ignore_errors=True)
        run([sys.executable, "-m", "pip", "wheel", "--no-deps", "--no-build-isolation", "-w", os.path.join(OUT, "python"), "."],
            cwd=os.path.join(ROOT, "python"))
        os.remove(os.path.join(pkg, lib_name))                        # the source tree stays without binaries

    if not a.skip_tests:
        env = dict(os.environ)
        if sys.platform == "win32" and not env.get("S7PLUS_OPENSSL_DIR"):
            import _ssl                                                 # test with the OpenSSL of this Python
            env["S7PLUS_OPENSSL_DIR"] = os.path.dirname(_ssl.__file__)
        run(["dotnet", "run", "--project", "tests/FakePlcTests", "-c", "Release", "-f", "net8.0"], env=env)
        if sys.platform == "win32":                                     # .NET Framework, the part without TLS
            run(["dotnet", "run", "--project", "tests/FakePlcTests", "-c", "Release", "-f", "net472"], env=env)
        env = dict(os.environ, S7PLUS_OPEN_LIB=os.path.join(native_dir, lib_name))
        run([sys.executable, "-m", "pytest", "-q", "-p", "no:cacheprovider", "python/tests"], env=env)
    print("done:", OUT)
    return 0


if __name__ == "__main__":
    sys.exit(main())
