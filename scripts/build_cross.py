#!/usr/bin/env python3
"""Build the Windows .NET Framework app and NSIS installer from Linux.

Requires an unpacked toolchain created by bootstrap_cross.py. No cross-build
toolchain is included in the end-user package or required on Windows.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]
REFERENCES = (
    "mscorlib", "System", "System.Core", "System.Drawing",
    "System.Runtime.Serialization", "System.Xml", "System.Windows.Forms",
    "System.Xaml", "WindowsBase", "PresentationCore", "PresentationFramework",
    "UIAutomationTypes", "UIAutomationProvider", "Accessibility", "Microsoft.CSharp",
)
NATIVE_DLLS = ("GuardStudy.Capture.dll", "GuardStudy.Ocr.dll")
PINNED_NATIVE_INPUTS = {
    "src/Vision/capture.cpp": "749401a10fde3f184139512335723a536d1fa7afb64063e74cbf2ca73ee1636d",
    "src/Vision/screen_ocr.cpp": "1e3e725a7f00901df2fba970f7037a0969b088f4e46665c252de31595b4e3b29",
    "portable/卫戍补课-多人观战-portable.zip": "045806d6d50c1f53fe103abf73f1ac86c50f71587bc1f11d0661a158b9ecc1a1",
}


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def run(command: list[str], log: Path, env: dict[str, str] | None = None) -> None:
    result = subprocess.run(command, cwd=ROOT, env=env, text=True,
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    log.write_text(result.stdout, encoding="utf-8")
    print(result.stdout, end="")
    if result.returncode:
        raise RuntimeError(f"Build step failed ({result.returncode}); see {log}")


def pe_machine(path: Path) -> str:
    raw = path.read_bytes()
    if raw[:2] != b"MZ":
        raise ValueError(f"Not a Windows executable: {path}")
    pe = struct.unpack_from("<I", raw, 0x3c)[0]
    if raw[pe:pe + 4] != b"PE\0\0":
        raise ValueError(f"Missing PE header: {path}")
    machine = struct.unpack_from("<H", raw, pe + 4)[0]
    return {0x8664: "AMD64", 0x014c: "I386"}.get(machine, hex(machine))


def nsis_quote(value: str) -> str:
    return value.replace("$", "$$").replace('"', '$\\"')


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--toolchain", type=Path, default=ROOT.parent / "toolchain")
    parser.add_argument("--output", type=Path, default=ROOT / "dist")
    parser.add_argument("--version", default="1.0.0")
    parser.add_argument("--skip-installer", action="store_true")
    args = parser.parse_args()
    if not re.fullmatch(r"\d+\.\d+\.\d+", args.version):
        parser.error("--version must have three numeric components")
    tc = args.toolchain.resolve()
    output = args.output.resolve()
    for pack_id in ("cet4", "cet6", "kaoyan", "ielts"):
        pack_root = ROOT / "wordlists/packs" / pack_id
        for name in ("manifest.json", "words.csv", "details.json"):
            if not (pack_root / name).is_file():
                raise RuntimeError(f"Required vocabulary pack file missing: {pack_id}/{name}")
    output.mkdir(parents=True, exist_ok=True)
    work = ROOT / ".local" / "cross-build"
    work.mkdir(parents=True, exist_ok=True)
    payload = output / f"GuardStudy-{args.version}"
    if payload.exists():
        if (payload / "data").exists() or (payload / "data-test").exists():
            raise RuntimeError("Refusing to replace a staging folder containing user data")
        shutil.rmtree(payload)
    payload.mkdir()

    dotnet = tc / "dotnet" / "dotnet"
    compiler = tc / "roslyn/tasks/netcore/bincore/csc.dll"
    refs = tc / "net48/build/.NETFramework/v4.8"
    for path in [dotnet, compiler, *(refs / f"{r}.dll" for r in REFERENCES)]:
        if not path.is_file():
            raise RuntimeError(f"Toolchain component missing: {path}; run bootstrap_cross.py")

    # Version attributes are generated outside src, keeping the Windows build intact.
    version_source = work / "BuildVersion.g.cs"
    version_source.write_text(
        "using System.Reflection;\n"
        '[assembly: AssemblyTitle("卫戍补课")]\n'
        '[assembly: AssemblyProduct("卫戍补课")]\n'
        '[assembly: AssemblyDescription("离线词库与游戏浮窗学习工具")]\n'
        f'[assembly: AssemblyVersion("{args.version}.0")]\n'
        f'[assembly: AssemblyFileVersion("{args.version}.0")]\n', encoding="utf-8")
    exe = payload / "卫戍补课.exe"
    command = [str(dotnet), str(compiler), "/noconfig", "/nostdlib+", "/nologo",
               "/utf8output", "/codepage:65001", "/langversion:latest",
               "/nullable:annotations", "/target:winexe", "/platform:x64",
               "/optimize+", "/deterministic+", "/unsafe+",
               f"/win32manifest:{ROOT / 'src/app.manifest'}", f"/out:{exe}",
               f"/pathmap:{ROOT}=/_/GuardStudy"]
    command += [f"/reference:{refs / (r + '.dll')}" for r in REFERENCES]
    command += [str(p) for p in sorted((ROOT / "src").rglob("*.cs"))]
    command.append(str(version_source))
    run(command, work / "compile.log")
    if pe_machine(exe) != "AMD64":
        raise RuntimeError("The application must be compiled for Windows x64")
    shutil.copy2(ROOT / "src/App.config", payload / "卫戍补课.exe.config")

    # Native source files are unchanged. Reuse only the two native DLLs from the
    # pinned upstream portable release; the managed executable is built above.
    upstream_zip = ROOT / "portable" / "卫戍补课-多人观战-portable.zip"
    for relative, expected_hash in PINNED_NATIVE_INPUTS.items():
        if sha256(ROOT / relative) != expected_hash:
            raise RuntimeError(f"Native build input changed: {relative}; rebuild native DLLs on Windows")
    native_records = []
    with zipfile.ZipFile(upstream_zip) as archive:
        for name in NATIVE_DLLS:
            destination = payload / name
            destination.write_bytes(archive.read(name))
            if pe_machine(destination) != "AMD64":
                raise RuntimeError(f"Unexpected native library architecture: {name}")
            native_records.append({"file": name, "sha256": sha256(destination),
                                   "architecture": "AMD64"})

    for name in ["wordlists", "replays"]:
        shutil.copytree(ROOT / name, payload / name)
    if (ROOT / "tests/fixtures").exists():
        shutil.copytree(ROOT / "tests/fixtures", payload / "tests/fixtures")
    shutil.copy2(ROOT / "README.md", payload / "README.md")
    shutil.copy2(ROOT / "RELEASE_NOTES.md", payload / "RELEASE_NOTES.md")
    shutil.copy2(ROOT / "installer/RunSelfTest.cmd", payload / "RunSelfTest.cmd")
    shutil.copytree(ROOT / "docs", payload / "docs")
    shutil.copy2(ROOT / "docs" / "USER_GUIDE.md", payload / "使用说明.md")
    (payload / "installer").mkdir()
    shutil.copy2(ROOT / "installer/README.md", payload / "installer/README.md")
    for required in ("RunSelfTest.cmd", "RELEASE_NOTES.md", "docs/USER_GUIDE.md",
                     "wordlists/legacy-sense-aliases.json"):
        if not (payload / required).is_file():
            raise RuntimeError(f"Release payload is incomplete: {required}")

    files = sorted(p for p in payload.rglob("*") if p.is_file())
    if any(p.relative_to(payload).parts[0] in {"data", "data-test"} for p in files):
        raise RuntimeError("User data must never be shipped in an installer")
    inventory = [{"path": p.relative_to(payload).as_posix(), "bytes": p.stat().st_size,
                  "sha256": sha256(p)} for p in files]
    (payload / "installed-files.json").write_text(
        json.dumps({"version": args.version, "files": inventory}, ensure_ascii=False, indent=2),
        encoding="utf-8")

    archive_path = output / f"GuardStudy-{args.version}-Portable.zip"
    with zipfile.ZipFile(archive_path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for p in sorted(payload.rglob("*")):
            if p.is_file():
                archive.write(p, f"GuardStudy-{args.version}/{p.relative_to(payload).as_posix()}")

    artifacts = [{"file": archive_path.name, "sha256": sha256(archive_path),
                  "bytes": archive_path.stat().st_size}]
    if not args.skip_installer:
        nsis = tc / "nsis/usr/bin/makensis"
        nsis_dir = tc / "nsis/usr/share/nsis"
        if not nsis.is_file():
            raise RuntimeError("NSIS missing; run bootstrap_cross.py or use --skip-installer")
        delete_lines = ["; Only installed program files are removed. User data is preserved."]
        for p in sorted(payload.rglob("*")):
            if p.is_file():
                rel = p.relative_to(payload).as_posix().replace("/", "\\")
                delete_lines.append(f'Delete "$INSTDIR\\{nsis_quote(rel)}"')
        for p in sorted((p for p in payload.rglob("*") if p.is_dir()),
                        key=lambda p: len(p.parts), reverse=True):
            rel = p.relative_to(payload).as_posix().replace("/", "\\")
            delete_lines.append(f'RMDir "$INSTDIR\\{nsis_quote(rel)}"')
        uninstall_include = work / "uninstall-files.nsh"
        uninstall_include.write_text("\n".join(delete_lines) + "\n", encoding="utf-8")
        installer = output / f"GuardStudy-{args.version}-Setup.exe"
        env = dict(os.environ, NSISDIR=str(nsis_dir))
        run([str(nsis), "-V3", "-INPUTCHARSET", "UTF8",
             f"-DPAYLOAD_DIR={payload}", f"-DOUTPUT_FILE={installer}",
             f"-DUNINSTALL_INCLUDE={uninstall_include}", f"-DPRODUCT_VERSION={args.version}",
             str(ROOT / "installer/GuardStudy.nsi")], work / "installer.log", env)
        artifacts.append({"file": installer.name, "sha256": sha256(installer),
                          "bytes": installer.stat().st_size,
                          "pe_machine": pe_machine(installer)})

    report = {
        "version": args.version,
        "target": "Windows x64, .NET Framework 4.8",
        "build_host": sys.platform,
        "compiler": "Microsoft.Net.Compilers.Toolset 4.12.0",
        "reference_assemblies": "Microsoft.NETFramework.ReferenceAssemblies.net48 1.0.3",
        "native_source_archive": {"path": upstream_zip.relative_to(ROOT).as_posix(),
                                  "sha256": sha256(upstream_zip)},
        "native_libraries": native_records,
        "application": {"file": exe.name, "sha256": sha256(exe), "pe_machine": pe_machine(exe)},
        "source_hashes": {p.relative_to(ROOT).as_posix(): sha256(p)
                          for p in sorted((ROOT / "src").rglob("*.cs"))},
        "artifacts": artifacts,
        "runtime_validation": "Compilation and PE inspection only; Windows UI/installer execution requires Windows.",
        "user_data_in_payload": False,
    }
    (output / "BUILD_REPORT.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
