#!/usr/bin/env python3
"""Download pinned official cross-build tools to a local folder (Linux x64).

Only the compiler/build host needs these tools. Windows users install the
prebuilt Setup.exe and do not need Python, Roslyn, NSIS, or this toolchain.
"""
from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from pathlib import Path
import subprocess
import tarfile
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]
PACKAGES = [
    {
        "file": "dotnet-runtime-8.0.34-linux-x64.tar.gz",
        "url": "https://builds.dotnet.microsoft.com/dotnet/Runtime/8.0.34/dotnet-runtime-8.0.34-linux-x64.tar.gz",
        "sha256": "eeeccf584ed7f114294eb8feec068f995573c9c2fe058294b5f46df46bbbd10c",
        "kind": "tar", "target": "dotnet",
    },
    {
        "file": "roslyn-4.12.0.nupkg",
        "url": "https://api.nuget.org/v3-flatcontainer/microsoft.net.compilers.toolset/4.12.0/microsoft.net.compilers.toolset.4.12.0.nupkg",
        "sha256": "fe24ef31a6ffcb7c49383d2fd362763dee291ad9b9d98cc0c19ef80203b99ebc",
        "kind": "zip", "target": "roslyn",
    },
    {
        "file": "net48-1.0.3.nupkg",
        "url": "https://api.nuget.org/v3-flatcontainer/microsoft.netframework.referenceassemblies.net48/1.0.3/microsoft.netframework.referenceassemblies.net48.1.0.3.nupkg",
        "sha256": "8a7e348538e7eb91351696911689f49e3d4f63f8bab517432bbe159b8b1104a2",
        "kind": "zip", "target": "net48",
    },
    {
        "file": "nsis_3.11-1_amd64.deb",
        "url": "https://deb.debian.org/debian/pool/main/n/nsis/nsis_3.11-1_amd64.deb",
        "sha256": "e6eb6ffb70f0df09e95dedb2d2cf55ad3c2679f7c2ae357d0c00cc4c83178690",
        "kind": "deb", "target": "nsis",
    },
    {
        "file": "nsis-common_3.11-1_all.deb",
        "url": "https://deb.debian.org/debian/pool/main/n/nsis/nsis-common_3.11-1_all.deb",
        "sha256": "103a3284c1a5356efa0aba90fdfc391c3cde8e7df8726377cef0f98471584047",
        "kind": "deb", "target": "nsis",
    },
]


def fetch(package: dict[str, str], downloads: Path) -> Path:
    destination = downloads / package["file"]
    if not destination.exists():
        temporary = destination.with_suffix(destination.suffix + ".part")
        with urllib.request.urlopen(package["url"], timeout=120) as response:
            with temporary.open("wb") as output:
                while chunk := response.read(1024 * 1024):
                    output.write(chunk)
        temporary.replace(destination)
    actual = hashlib.sha256(destination.read_bytes()).hexdigest()
    if actual != package["sha256"]:
        raise RuntimeError(f"Checksum mismatch for {destination}; download not extracted")
    print(f"Verified {destination.name}")
    return destination


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--toolchain", type=Path, default=ROOT.parent / "toolchain")
    args = parser.parse_args()
    destination = args.toolchain.resolve()
    downloads = destination / "downloads"
    downloads.mkdir(parents=True, exist_ok=True)
    with ThreadPoolExecutor(max_workers=5) as pool:
        archives = list(pool.map(lambda p: fetch(p, downloads), PACKAGES))
    for package, archive in zip(PACKAGES, archives):
        target = destination / package["target"]
        target.mkdir(parents=True, exist_ok=True)
        if package["kind"] == "tar":
            with tarfile.open(archive) as content:
                content.extractall(target, filter="data")
        elif package["kind"] == "zip":
            with zipfile.ZipFile(archive) as content:
                content.extractall(target)
        else:
            subprocess.run(["dpkg-deb", "-x", str(archive), str(target)], check=True)
    (destination / "toolchain-lock.json").write_text(
        json.dumps(PACKAGES, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"Toolchain prepared at {destination}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
