#!/usr/bin/env python3
"""Verify a packaged Aurora Music release against windows-x64.json and dependencies.lock."""
import hashlib
import json
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parents[3]
RELEASE = ROOT.parent
DESKTOP = ROOT / "apps" / "windows"


def sha256(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    manifest_path = RELEASE / "windows-x64.json"
    if not manifest_path.is_file():
        print(f"missing {manifest_path}")
        return 1
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    version = manifest["version"]
    setup = RELEASE / f"Aurora-Music-{version}-windows-x64-setup.exe"
    portable = RELEASE / f"Aurora-Music-{version}-windows-x64-portable.zip"
    failures = []
    if not setup.is_file():
        failures.append(f"missing {setup.name}")
    else:
        digest = sha256(setup)
        if setup.stat().st_size != manifest["bytes"]:
            failures.append(f"setup size {setup.stat().st_size} != {manifest['bytes']}")
        if digest != manifest["sha256"]:
            failures.append(f"setup sha256 {digest} != {manifest['sha256']}")
    if not portable.is_file():
        failures.append(f"missing {portable.name}")

    lock = json.loads((DESKTOP / "native" / "dependencies.lock").read_text(encoding="utf-8"))
    for name, expected in lock["native"]["ffmpeg"]["artifacts"].items():
        path = DESKTOP / "packaging" / "native" / name
        if not path.is_file():
            failures.append(f"missing FFmpeg artifact {name}")
        elif sha256(path) != expected:
            failures.append(f"FFmpeg hash mismatch: {name}")
    soxr = lock["native"].get("soxr")
    if soxr:
        soxr_path = DESKTOP / "packaging" / "native" / soxr["artifact"]
        if not soxr_path.is_file():
            failures.append(f"missing libsoxr {soxr['artifact']}")
        elif sha256(soxr_path) != soxr["sha256"]:
            failures.append("libsoxr hash mismatch")
    for name in ("OPUS-LICENSE.txt", "FFMPEG-LICENSE.txt", "ASIO-LICENSE.txt", "SOXR-LICENSE.txt",
                 "MPV-LICENSE.txt", "MPV-SOURCE.txt", "LGPL-3.0.txt"):
        if not (DESKTOP / "native" / "third_party" / name).is_file():
            failures.append(f"missing license {name}")
    libmpv = lock["native"].get("libmpv")
    if libmpv:
        dll = DESKTOP / "mpv" / libmpv["artifact"]
        if not dll.is_file():
            failures.append(f"missing {libmpv['artifact']}")
        elif sha256(dll) != libmpv["sha256"]:
            failures.append("libmpv hash mismatch")

    if failures:
        for item in failures:
            print("FAIL", item)
        return 1
    print(f"OK version={version} setup={setup.stat().st_size} sha256={manifest['sha256']}")
    print(f"OK portable={portable.stat().st_size}")
    print("OK FFmpeg shared DLL hashes match dependencies.lock")
    print("OK libsoxr hash matches dependencies.lock")
    print("OK libmpv hash matches dependencies.lock")
    print("OK license files present")
    return 0


if __name__ == "__main__":
    sys.exit(main())
