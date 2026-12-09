#!/usr/bin/env python3
"""Compile and run the platform-independent Core acceptance suite with .NET 8.

Requires a .NET 8 runtime and Microsoft's Roslyn compiler (csc.dll). No SDK,
Windows desktop libraries, network access, or NuGet restore is used by this script.

Example:
  python scripts/test_core_cross.py --toolchain-root ../toolchain
  python scripts/test_core_cross.py --dotnet /path/to/dotnet --csc /path/to/csc.dll

This is a core-logic check, not a Windows WPF/game capture acceptance run.
"""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import uuid


def runtime_key(version: str) -> tuple[int, ...]:
    return tuple(int(part) for part in version.split("-")[0].split("."))


def main() -> int:
    project = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--toolchain-root", type=Path, default=project.parent / "toolchain")
    parser.add_argument("--dotnet", type=Path, help="Path to the .NET host")
    parser.add_argument("--csc", type=Path, help="Path to Roslyn netcore csc.dll")
    parser.add_argument("--runtime-version", help="An installed Microsoft.NETCore.App 8.x version")
    parser.add_argument("--output", type=Path, default=project / "test-results" / "core-v1.txt")
    args = parser.parse_args()
    host_name = "dotnet.exe" if os.name == "nt" else "dotnet"
    bundled_dotnet = args.toolchain_root / "dotnet" / host_name
    dotnet = args.dotnet or (bundled_dotnet if bundled_dotnet.is_file() else Path(shutil.which("dotnet") or bundled_dotnet))
    compiler = args.csc or args.toolchain_root / "roslyn" / "tasks" / "netcore" / "bincore" / "csc.dll"
    report = [
        "卫戍补课 v1 — Core acceptance",
        "UTC: " + datetime.now(timezone.utc).isoformat(),
        "Host: " + platform.platform(),
        "Scope: platform-independent Core + data/import/state tests, using .NET 8.",
        "This is NOT Windows WPF, native OCR/capture, installer UI, or live-game acceptance.",
        "此结果不代表已完成 Windows 浮窗、OCR、游戏联动或安装器界面实机验收。",
        "",
    ]
    status = 1
    try:
        if not dotnet.is_file():
            raise RuntimeError(".NET host not found; pass --dotnet or --toolchain-root.")
        if not compiler.is_file():
            raise RuntimeError("Roslyn csc.dll not found; pass --csc or --toolchain-root.")
        dotnet, compiler = dotnet.resolve(), compiler.resolve()
        environment = os.environ.copy()
        environment["DOTNET_CLI_HOME"] = str(project / ".local" / "dotnet-home")
        environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1"
        runtimes = subprocess.run([str(dotnet), "--list-runtimes"], check=True, text=True,
                                  encoding="utf-8", capture_output=True, env=environment).stdout
        matches = re.findall(r"^Microsoft\.NETCore\.App\s+(8\.[\w.+-]+)\s+\[([^\]]+)\]", runtimes, re.MULTILINE)
        if args.runtime_version:
            matches = [item for item in matches if item[0] == args.runtime_version]
        if not matches:
            raise RuntimeError("An installed Microsoft.NETCore.App 8.x runtime is required.")
        version, runtime_base = max(matches, key=lambda item: runtime_key(item[0]))
        references = Path(runtime_base) / version
        build = project / ".local" / "core-cross"
        build.mkdir(parents=True, exist_ok=True)
        response = build / "references.rsp"
        assemblies = sorted(references.glob("*.dll"))
        if not assemblies:
            raise RuntimeError("The selected runtime contains no referenceable assemblies.")
        response.write_text("\n".join('/reference:"' + str(path) + '"' for path in assemblies) + "\n", encoding="utf-8")
        runner = build / "CoreRunner.dll"
        sources = [project / relative for relative in [
            "src/Core/Vocabulary.cs", "src/Core/StudyEngine.cs", "src/Acceptance/CoreChecks.cs",
            "src/Acceptance/VocabularyPackChecks.cs", "tests/CoreRunner.cs",
        ]]
        report.append("Runtime: Microsoft.NETCore.App " + version)
        for source in sources:
            report.append("Source SHA256 " + source.relative_to(project).as_posix() + ": " + hashlib.sha256(source.read_bytes()).hexdigest())
        command = [str(dotnet), str(compiler), "/noconfig", "/nostdlib+", "/nologo", "/target:exe",
                   "/langversion:latest", "/nullable:annotations", "/optimize+", "/out:" + str(runner),
                   "@" + str(response)] + [str(source) for source in sources]
        compiled = subprocess.run(command, cwd=project, text=True, encoding="utf-8", errors="replace",
                                  stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=environment)
        report.append("\nCompile exit code: " + str(compiled.returncode))
        if compiled.stdout:
            report.append(compiled.stdout.rstrip())
        if compiled.returncode != 0:
            raise RuntimeError("Core runner compilation failed.")
        (build / "CoreRunner.runtimeconfig.json").write_text(json.dumps({
            "runtimeOptions": {"tfm": "net8.0", "framework": {"name": "Microsoft.NETCore.App", "version": version}}
        }), encoding="utf-8")
        run_directory = build / ("run-" + uuid.uuid4().hex)
        executed = subprocess.run([str(dotnet), str(runner), str(project), str(run_directory)], cwd=project,
                                  text=True, encoding="utf-8", errors="replace", stdout=subprocess.PIPE,
                                  stderr=subprocess.STDOUT, env=environment)
        report.extend(["", executed.stdout.rstrip(), "", "Run exit code: " + str(executed.returncode)])
        status = executed.returncode
    except (OSError, RuntimeError, subprocess.SubprocessError) as error:
        report.append("ERROR: " + str(error))
    report.append("RESULT: PASS" if status == 0 else "RESULT: FAIL")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    text = "\n".join(report) + "\n"
    args.output.write_text(text, encoding="utf-8")
    print(text, end="")
    print("Report: " + str(args.output))
    return status


if __name__ == "__main__":
    raise SystemExit(main())
