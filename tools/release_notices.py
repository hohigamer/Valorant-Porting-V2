"""Write the license files that ship next to the app in a release.

Creates <output-dir>/LICENSE.txt (the project license) and
<output-dir>/THIRD-PARTY-NOTICES.txt: THIRD-PARTY-NOTICES.md, the copyright
notice and license of every NuGet package and native library bundled in
ValorantPorting.exe, and CUE4Parse's own license and NOTICE.

The package list comes from the app's restore output (obj/project.assets.json),
so run it after building the app. A bundled package whose license is not one
of the reviewed licenses below, or that has no copyright notice, fails the
build: review it and add it to OVERRIDES.

Usage: python tools/release_notices.py <output-dir>
"""
from __future__ import annotations

import json
import os
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "app/ValorantPorting/obj/project.assets.json"
CUE4PARSE = ROOT / "external/CUE4Parse"
NATIVES = CUE4PARSE / "CUE4Parse-Natives"
RID = "win-x64"

LICENSE_TEXTS = {
    "MIT": ROOT / "licenses/MIT.txt",
    "BSD-2-Clause": ROOT / "licenses/BSD-2-Clause.txt",
    "BSD-3-Clause": ROOT / "licenses/BSD-3-Clause.txt",
    "Apache-2.0": CUE4PARSE / "LICENSE",
}

# Reviewed against each project's repository where the package metadata is incomplete.
OVERRIDES = {
    "Blake3": ("BSD-2-Clause", "Copyright (c) 2020, Alexandre Mutel"),
    "Fmod5Sharp": ("MIT", "Copyright (c) 2021 Sam Byass"),
    "K4os.Compression.LZ4": ("MIT", "Copyright (c) 2017 Milosz Krajewski"),
    "K4os.Compression.LZ4.Streams": ("MIT", "Copyright (c) 2017 Milosz Krajewski"),
    "K4os.Hash.xxHash": ("MIT", "Copyright (c) 2017 Milosz Krajewski"),
    "OggVorbisEncoder": ("MIT", "Copyright (c) 2016 Steve Lillis"),
    "Ookii.Dialogs.Wpf": ("BSD-3-Clause", "Copyright (c) C. Augusto Proiete 2018-2021\nCopyright (c) Sven Groot 2009-2018"),
    "Serilog.Sinks.Console": ("Apache-2.0", "Copyright (c) Serilog Contributors"),
    "Serilog.Sinks.File": ("Apache-2.0", "Copyright (c) Serilog Contributors"),
    "VGAudio": ("MIT", "Copyright (c) 2016 Alex Barney"),
}

# Native code embedded in the executable: CUE4Parse-Natives (built from source)
# and the helper DLLs embedded in CUE4Parse-Conversion.
NATIVE = (
    ("ACL", "MIT", NATIVES / "ACL/external/acl/LICENSE", None),
    ("Alembic", "BSD-3-Clause", NATIVES / "Alembic/external/Alembic/LICENSE.txt", None),
    ("Imath", "BSD-3-Clause", NATIVES / "Alembic/external/Imath/LICENSE.md", None),
    ("UsmapGen", "MIT", NATIVES / "UsmapGen/external/UsmapGen/LICENSE", None),
    ("tegra_swizzle", "MIT", None, "Copyright (c) 2021 SMG"),
    ("crunch", "Zlib", None, "Copyright (c) 2010-2016 Richard Geldreich, Jr. and Binomial LLC (license text in the CUE4Parse NOTICE below)"),
)


def _packages() -> list[tuple[str, str]]:
    if not ASSETS.exists():
        raise SystemExit(f"{ASSETS} is missing: build the app first.")
    targets = json.loads(ASSETS.read_text(encoding="utf-8"))["targets"]
    target = next(v for k, v in targets.items() if k.endswith("/" + RID))
    found = []
    for key, info in target.items():
        if info.get("type") != "package":
            continue
        files = [f for f in {**info.get("runtime", {}), **info.get("native", {})} if not f.endswith("_._")]
        files += [f for f, meta in info.get("runtimeTargets", {}).items() if meta.get("rid") == RID]
        if files:
            name, version = key.split("/")
            found.append((name, version))
    return sorted(found, key=lambda p: p[0].lower())


def _nuspec(name: str, version: str) -> tuple[Path, str]:
    home = Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages")
    folder = home / name.lower() / version.lower()
    return folder, (folder / f"{name.lower()}.nuspec").read_text(encoding="utf-8-sig")


def _tag(xml: str, tag: str) -> str | None:
    match = re.search(rf"<{tag}(?:\s[^>]*)?>([^<]*)</{tag}>", xml)
    return match.group(1).strip() if match and match.group(1).strip() else None


def _package_notice(name: str, version: str) -> tuple[str, str]:
    folder, xml = _nuspec(name, version)
    kind = re.search(r'<license type="(\w+)"', xml)
    license_value = _tag(xml, "license")
    if kind and kind.group(1) == "file":
        # The package ships its own license text, with its copyright notice.
        return "file", (folder / license_value).read_text(encoding="utf-8-sig").strip()
    expression, copyright_line = OVERRIDES.get(name, (license_value, _tag(xml, "copyright")))
    if name not in OVERRIDES and expression is None:
        raise SystemExit(f"{name} {version}: no license expression. Review it and add it to OVERRIDES.")
    if expression not in LICENSE_TEXTS:
        raise SystemExit(f"{name} {version}: license {expression!r} is not reviewed. Add its text and review compatibility.")
    if not copyright_line:
        raise SystemExit(f"{name} {version}: no copyright notice. Review it and add it to OVERRIDES.")
    return expression, copyright_line


def _section(title: str) -> str:
    return f"\n\n{'=' * 79}\n{title}\n{'=' * 79}\n\n"


def notices() -> str:
    parts = [(ROOT / "THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8").strip()]
    used = {"Apache-2.0"}

    parts.append(_section(f"NuGet packages bundled in ValorantPorting.exe ({RID})"))
    embedded_texts = []
    for name, version in _packages():
        expression, notice = _package_notice(name, version)
        if expression == "file":
            parts.append(f"{name} {version}: license text below\n")
            embedded_texts.append(f"--- {name} {version} ---\n\n{notice}\n")
        else:
            used.add(expression)
            parts.append(f"{name} {version}: {expression}\n  " + notice.replace("\n", "\n  ") + "\n")

    parts.append(_section("Native libraries embedded in ValorantPorting.exe"))
    for name, expression, path, notice in NATIVE:
        if path is not None:
            parts.append(f"--- {name}: {expression} ---\n\n{path.read_text(encoding='utf-8-sig').strip()}\n\n")
        else:
            if expression in LICENSE_TEXTS:
                used.add(expression)
            parts.append(f"--- {name}: {expression} ---\n\n{notice}\n\n")

    if embedded_texts:
        parts.append(_section("Package license texts"))
        parts.extend(text + "\n" for text in embedded_texts)

    for expression in sorted(used):
        parts.append(_section(f"{expression} license text"))
        parts.append(LICENSE_TEXTS[expression].read_text(encoding="utf-8").strip() + "\n")

    parts.append(_section("CUE4Parse NOTICE"))
    parts.append((CUE4PARSE / "NOTICE").read_text(encoding="utf-8-sig").strip() + "\n")
    return "".join(parts).replace("\r\n", "\n")


def write(out: Path) -> list[Path]:
    out.mkdir(parents=True, exist_ok=True)
    license_file = out / "LICENSE.txt"
    license_file.write_bytes((ROOT / "LICENSE").read_bytes().replace(b"\r\n", b"\n").replace(b"\n", b"\r\n"))
    notices_file = out / "THIRD-PARTY-NOTICES.txt"
    notices_file.write_bytes(notices().replace("\n", "\r\n").encode("utf-8"))
    for path in (license_file, notices_file):
        print(f"Wrote {path}")
    return [license_file, notices_file]


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    write(Path(sys.argv[1]))
