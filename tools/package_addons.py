"""Package the Blender add-ons from an explicit allowlist into reproducible zips.

Only the files listed below are packaged. Any other file found in an add-on
folder (except caches) fails the build, so new files must be reviewed and
added here on purpose. Archives are byte-for-byte reproducible: entries are
sorted and carry a fixed timestamp.

Usage: python tools/package_addons.py <output-dir>
"""
from __future__ import annotations

import ast
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FIXED_TIME = (2020, 1, 1, 0, 0, 0)
IGNORED_DIRS = {"__pycache__"}
IGNORED_SUFFIXES = {".pyc", ".pyo", ".blend1"}

PORTING_FILES = (
    "__init__.py",
    "animation.py",
    "blender_manifest.toml",
    "importer/__init__.py",
    "importer/assets.py",
    "importer/links.py",
    "importer/maps.py",
    "importer/options.py",
    "importer/part_materials.py",
    "importer/parts.py",
    "importer/pipeline.py",
    "importer/rig.py",
    "importer/scene.py",
    "importer/spray.py",
    "io_import_scene_unreal_psa_psk_400.py",
    "materials.py",
    "principled.py",
    "prop_material.py",
    "server.py",
    "spray_geometry.py",
    "state.py",
    "ui.py",
    "utils.py",
    "VP_Materials.blend",
)

RIG_FILES = (
    "__init__.py",
    "LICENSE-FortnitePorting",
    "tasty_context.py",
    "tasty_op.py",
    "data/fortnite_porting_data.blend",
    "data/legacy/fortnite_porting_data.blend",
)


def _bl_version(init: Path) -> str:
    for node in ast.walk(ast.parse(init.read_text(encoding="utf-8"))):
        if isinstance(node, ast.Assign) and any(getattr(t, "id", None) == "bl_info" for t in node.targets):
            info = ast.literal_eval(node.value)
            return ".".join(map(str, info["version"]))
    raise ValueError(f"No bl_info in {init}")


def _check_folder(folder: Path, allowed: tuple[str, ...]) -> None:
    present = set()
    for path in folder.rglob("*"):
        rel = path.relative_to(folder)
        if any(part in IGNORED_DIRS for part in rel.parts) or path.is_dir():
            continue
        if path.suffix in IGNORED_SUFFIXES:
            continue
        present.add(rel.as_posix())
    missing = sorted(set(allowed) - present)
    unlisted = sorted(present - set(allowed))
    if missing:
        raise SystemExit(f"Missing packaged files in {folder}: {missing}")
    if unlisted:
        raise SystemExit(f"Files not in the package allowlist ({folder}): {unlisted}\n"
                         "Review them and add them to tools/package_addons.py if they are redistributable.")


def _write_zip(archive: Path, entries: list[tuple[str, Path]]) -> None:
    archive.unlink(missing_ok=True)
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as package:
        for name, source in sorted(entries):
            info = zipfile.ZipInfo(name, FIXED_TIME)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            data = source.read_bytes()
            # Git may check text out with CRLF on Windows: zip the same bytes on every machine.
            if source.suffix != ".blend":
                data = data.replace(b"\r\n", b"\n")
            package.writestr(info, data)
    print(f"Packaged {archive}")


# The project license and third-party notices, shipped in both zips.
LEGAL_FILES = ("LICENSE", "THIRD-PARTY-NOTICES.md")


def package(out: Path) -> list[Path]:
    porting = ROOT / "addon" / "valorant_porting"
    rig = ROOT / "addon" / "valorant_rig"
    _check_folder(porting, PORTING_FILES)
    _check_folder(rig, RIG_FILES)
    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    rig_version = _bl_version(rig / "__init__.py")
    out.mkdir(parents=True, exist_ok=True)

    # The main package bundles the rig so the importer can apply it directly.
    main = [(f"valorant_porting/{f}", porting / f) for f in PORTING_FILES]
    main += [(f"valorant_porting/valorant_rig/{f}", rig / f) for f in RIG_FILES]
    main += [(f"valorant_porting/{f}", ROOT / f) for f in LEGAL_FILES]
    main_zip = out / f"ValorantPorting-Blender-{version}.zip"
    _write_zip(main_zip, main)

    rig_zip = out / f"ValorantPorting-Rig-{rig_version}.zip"
    _write_zip(rig_zip, [(f"valorant_rig/{f}", rig / f) for f in RIG_FILES]
               + [(f"valorant_rig/{f}", ROOT / f) for f in LEGAL_FILES])
    return [main_zip, rig_zip]


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    package(Path(sys.argv[1]).resolve())
