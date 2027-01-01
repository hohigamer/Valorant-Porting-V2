"""Block proprietary or unreviewed files from release packages and the repository.

  python tools/check_package.py dist      # check release artifacts in dist/
  python tools/check_package.py --repo    # check files git would publish
  python tools/check_package.py --game-key=FILE dist   # key built into this app ('' = none)

Release folders may only contain the app, the add-on zips, the license files
and SHA256SUMS.txt, and every checksum must match. The app must ship with
LICENSE.txt and THIRD-PARTY-NOTICES.txt, and every add-on zip with a license. Zip entries must not contain game files,
extracted game content, Oodle, native binaries, images, fonts or nested
archives, judged by content as well as by name. Every .blend must match a
reviewed SHA-256 below: Blender files can pack images, fonts and sounds, so a
changed .blend must be audited again (tests/blender/audit_blend.py) before its
new hash is added here.

The app is a .NET single-file bundle: its embedded files must match
BUNDLED_FILES, and every PNG or JPEG inside the apphost and our own assemblies
(OWN_ASSEMBLIES) must be a reviewed image (KoFi.png or a frame of the app icon). Third-party
assemblies are covered by THIRD-PARTY-NOTICES.md, not scanned here.
"""
from __future__ import annotations

import fnmatch
import functools
import hashlib
import re
import struct
import subprocess
import sys
import zipfile
import zlib
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]

# Reviewed Blender files: no packed images except original noise, no fonts, no sounds.
REVIEWED_BLENDS = {
    "VP_Materials.blend": "dbd0d4cbc9ba5d5a5d4e70b5273ffca941708f401b916cc2bb16a0e4c913c3b1",
    "valorant_rig/data/fortnite_porting_data.blend": "4d3c58488198d1c7bc0fa2fc881aa7403fe4d4a25598ab6a0815b4c8a2e598fe",
    "valorant_rig/data/legacy/fortnite_porting_data.blend": "9dfb818fe5b9d411234755d2ab459045ac1f23b8cf74b7d5583923c842cfd1f0",
}

RELEASE_FILES = (
    "ValorantPorting.exe",
    "ValorantPorting-Blender-*.zip",
    "ValorantPorting-Rig-*.zip",
    "LICENSE.txt",
    "THIRD-PARTY-NOTICES.txt",
    "SHA256SUMS.txt",
)
APP_LICENSE_FILES = ("LICENSE.txt", "THIRD-PARTY-NOTICES.txt")

FORBIDDEN_SUFFIXES = {
    # Unreal containers and assets
    ".pak", ".sig", ".utoc", ".ucas", ".uasset", ".uexp", ".ubulk", ".umap", ".usmap",
    # Extracted meshes, animations, textures, audio and scenes
    ".psk", ".pskx", ".psa", ".dds", ".tga", ".hdr", ".exr", ".wav", ".ogg", ".mp3",
    ".wem", ".bnk", ".fbx", ".gltf", ".glb", ".obj", ".usd", ".usda", ".usdc", ".usdz",
    # Fonts and native binaries need an explicit review
    ".ttf", ".otf", ".dll", ".exe", ".so", ".dylib",
    # Blender backups
    ".blend1",
}
FORBIDDEN_DIRS = {"assets", "exports", ".data", "mappings", "shootergame", "engine", "source", "local", "build", "dist"}
FORBIDDEN_NAMES = re.compile(r"(oodle|oo2core)", re.IGNORECASE)
# Source folders whose name is also a forbidden one: only their code files are allowed.
SOURCE_DIRS = {"app/ValorantPorting/Features/Assets"}
SOURCE_SUFFIXES = {".cs", ".xaml"}

# Tracked binaries that were reviewed, pinned so a replaced image is reviewed again.
REVIEWED_REPO_BINARIES = {
    "app/ValorantPorting/ValorantPorting.ico": "429a673c45ea0b1d476ae94bb007dc4e656108b08117c8fa0fae2c93a3425ea7",
    "app/ValorantPorting/Resources/KoFi.png": "f3dd455f74cd3b02a526bb139cbfb432e25984b87122d814f7e6a99b689d7481",
    "docs/images/logo.png": "8b17f341fa2d0d2217e58110459104b90b086d016e406e8566aa8308d06b8c3a",
    "docs/images/home.png": "3f31c861e2e7ed98b80dc0009431a4205621ee54a8cdb742aca0648eca03b7e2",
    "docs/images/blender.png": "dbb17af50c2f5b3a8441049bbfda86a11c04d56a37e12e0992ee46032c64d2ca",
    "docs/images/settings.png": "f5642f3372c606af4acb2d5acdbcba717f7835844f4131cb9fd71eb2b77891a3",
    "docs/images/help.png": "2bb7d561f8bb45e34260f9c9263103a77e54bd0d68fbc4b2e0ebd31a99374668",
    "docs/images/queue.png": "f9038c0c084b1b61682da4dd568f5bfb54c1059478993e7d9e005fe9c18eddf9",
}
REPO_BINARY_SUFFIXES = {".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico", ".blend", ".zip", ".7z", ".rar"}
MAX_REPO_TEXT_BYTES = 2 * 1024 * 1024
MAX_ZIP_BYTES = 256 * 1024 * 1024

# Files inside the single-file app. A new dependency fails the check until it is
# added here and to THIRD-PARTY-NOTICES.md. Oodle.NET and OodleSharp are managed
# wrappers only; the Oodle library itself is downloaded at runtime.
OWN_ASSEMBLIES = {"ValorantPorting.dll", "ValorantPorting.Core.dll", "ValorantPorting.Infrastructure.dll"}
BUNDLED_FILES = OWN_ASSEMBLIES | {
    "ValorantPorting.deps.json", "ValorantPorting.runtimeconfig.json",
    "CUE4Parse.dll", "CUE4Parse-Conversion.dll", "CUE4Parse-Natives.dll",
    "AdonisUI.dll", "AdonisUI.ClassicTheme.dll", "AssetRipper.TextureDecoder.dll", "Berrysoft.XXTea.dll",
    "Blake3.dll", "BouncyCastle.Cryptography.dll", "CommunityToolkit.HighPerformance.dll",
    "CommunityToolkit.Mvvm.dll", "FixedMathSharp.dll", "Fmod5Sharp.dll", "GenericReader.dll",
    "IndexRange.dll", "K4os.Compression.LZ4.dll", "K4os.Compression.LZ4.Streams.dll", "K4os.Hash.xxHash.dll",
    "MemoryPack.Core.dll", "Microsoft.Bcl.Memory.dll", "NAudio.Core.dll", "Newtonsoft.Json.dll",
    "OffiUtils.dll", "OggVorbisEncoder.dll", "Oodle.NET.dll", "OodleSharp.dll", "Ookii.Dialogs.Wpf.dll",
    "Serilog.dll", "Serilog.Sinks.Console.dll", "Serilog.Sinks.File.dll", "SevenZip.dll",
    "SharpGLTF.Core.dll", "SharpGLTF.Runtime.dll", "SharpGLTF.Toolkit.dll", "SixLabors.ImageSharp.dll",
    "SkiaSharp.dll", "libSkiaSharp.dll", "SubstreamSharp.dll", "System.IO.Hashing.dll",
    "System.Numerics.Tensors.dll", "UE4Config.dll", "VGAudio.dll", "Zlib-ng.NET.dll", "ZstdSharp.dll",
}
BUNDLE_SIGNATURE = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")

# Content signatures, checked whatever the file is called.
ARCHIVE_MAGIC = (b"PK\x03\x04", b"PK\x05\x06", b"7z\xbc\xaf\x27\x1c", b"Rar!\x1a\x07", b"\x1f\x8b",
                 b"\xfd7zXZ\x00", b"BZh", b"\x28\xb5\x2f\xfd")
NATIVE_MAGIC = (b"MZ", b"\x7fELF", b"\xcf\xfa\xed\xfe", b"\xca\xfe\xba\xbe")
IMAGE_MAGIC = (b"\x89PNG", b"\xff\xd8\xff", b"GIF8", b"BM", b"DDS ", b"\x00\x00\x01\x00", b"#?RADIANCE",
               b"v/1\x01", b"\xabKTX")
FONT_MAGIC = (b"\x00\x01\x00\x00\x00", b"OTTO", b"wOFF", b"wOF2", b"ttcf")
UNREAL_MAGIC = (b"\xc1\x83\x2a\x9e", b"\xe1\x12\x6f\x5a")  # .uasset and .pak / .utoc
BLEND_MAGIC = b"BLENDER"
PNG_START = b"\x89PNG\r\n\x1a\n"
PNG_END = b"IEND\xaeB`\x82"
JPEG_START = re.compile(rb"\xff\xd8\xff[\xe0\xe1].{2}(?:JFIF|Exif)\x00", re.DOTALL)


def _sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _entry_problem(name: str) -> str | None:
    path = PurePosixPath(name)
    suffix = path.suffix.lower()
    if suffix in FORBIDDEN_SUFFIXES:
        return f"forbidden file type {suffix}"
    if FORBIDDEN_NAMES.search(path.name):
        return "Oodle binary"
    if any(part.lower() in FORBIDDEN_DIRS for part in path.parts[:-1]) and not (
            str(path.parent) in SOURCE_DIRS and suffix in SOURCE_SUFFIXES):
        return "forbidden folder"
    return None


# A 256-bit AES key written the way Unreal tools expect it. The game key is only compiled into the app,
# as raw bytes: it must never appear as text in the repository, the add-ons or the notices
# (docs/developer/building.md).
AES_KEY = re.compile(rb"0x[0-9A-Fa-f]{64}(?![0-9A-Fa-f])")
AES_KEY_UTF16 = re.compile(rb"0\x00x\x00(?:[0-9A-Fa-f]\x00){64}")
GAME_KEY_FILE = ROOT / "valorant-aes.key"


@functools.cache
def known_game_key() -> bytes | None:
    """The game key compiled into the build being checked, if any (valorant-aes.key, or --game-key)."""
    text = GAME_KEY_FILE.read_text(encoding="utf-8") if GAME_KEY_FILE and GAME_KEY_FILE.is_file() else ""
    digits = re.sub(r"^\s*0[xX]|\s", "", text)
    return bytes.fromhex(digits) if re.fullmatch(r"[0-9A-Fa-f]{64}", digits) else None


def _has_aes_key(data: bytes) -> bool:
    if AES_KEY.search(data) or AES_KEY_UTF16.search(data):
        return True
    key = known_game_key()
    if key is None:
        return False
    # The known key also counts without its 0x prefix, in either case, or as a list of bytes in source code.
    lowered = data.lower()
    hex_key = key.hex().encode()
    return (hex_key in lowered or key.hex().encode("utf-16-le") in lowered
            or hex_key in re.sub(rb"0x|[\s,]", b"", lowered))


def _content_problem(data: bytes) -> str | None:
    if _has_aes_key(data):
        return "AES key"
    head = data[:16]
    # A zstd-compressed .blend starts with the zstd magic: blends are judged by hash first.
    if head.startswith(BLEND_MAGIC):
        return "unreviewed .blend"
    if head.startswith(UNREAL_MAGIC):
        return "Unreal asset"
    if head.startswith(ARCHIVE_MAGIC):
        return "nested archive"
    if head.startswith(NATIVE_MAGIC):
        return "native binary"
    if head.startswith(FONT_MAGIC):
        return "font"
    if head.startswith(IMAGE_MAGIC):
        return "unreviewed image"
    return None


def _blend_problem(name: str, data: bytes) -> str | None:
    key = next((k for k in REVIEWED_BLENDS if name == k or name.endswith("/" + k)), None)
    if key is None:
        return "unreviewed .blend"
    if _sha256(data) != REVIEWED_BLENDS[key]:
        return "changed .blend (audit it, then update REVIEWED_BLENDS)"
    return None


def _unsafe_path(name: str) -> bool:
    path = PurePosixPath(name)
    return name.startswith("/") or "\\" in name or ":" in name or ".." in path.parts


def check_zip(archive: Path) -> list[str]:
    errors = []
    seen = set()
    total = 0
    with zipfile.ZipFile(archive) as package:
        for entry in package.infolist():
            name = entry.filename
            if _unsafe_path(name):
                errors.append(f"{archive.name}: {name}: unsafe path")
                continue
            if name.lower() in seen:
                errors.append(f"{archive.name}: {name}: duplicate entry")
            seen.add(name.lower())
            if entry.is_dir():
                continue
            total += entry.file_size
            if total > MAX_ZIP_BYTES:
                errors.append(f"{archive.name}: archive expands beyond {MAX_ZIP_BYTES} bytes")
                break
            problem = _entry_problem(name)
            if problem is None:
                data = package.read(entry)
                if name.lower().endswith(".blend") or data.startswith(BLEND_MAGIC):
                    problem = _blend_problem(name, data)
                else:
                    problem = _content_problem(data)
                    if problem is None and PurePosixPath(name).suffix.lower() in REPO_BINARY_SUFFIXES:
                        problem = "unreviewed binary file"
            if problem:
                errors.append(f"{archive.name}: {name}: {problem}")
        if not any(PurePosixPath(n).name.startswith("license") for n in seen):
            errors.append(f"{archive.name}: no license file")
    return errors


def _read_name(data: bytes, offset: int) -> tuple[str, int]:
    length = shift = 0
    while True:
        byte = data[offset]
        offset += 1
        length |= (byte & 0x7F) << shift
        shift += 7
        if byte < 0x80:
            return data[offset:offset + length].decode("utf-8"), offset + length


def bundle_entries(data: bytes) -> tuple[int, list[tuple[str, bytes]]]:
    """Return the apphost size and the (name, content) pairs of a .NET single-file bundle."""
    marker = data.find(BUNDLE_SIGNATURE)
    if marker < 8 or data.find(BUNDLE_SIGNATURE, marker + 1) != -1:
        raise ValueError("not a .NET single-file bundle")
    offset = struct.unpack_from("<q", data, marker - 8)[0]
    major, _minor, count = struct.unpack_from("<IIi", data, offset)
    if major < 6:
        raise ValueError(f"unsupported bundle version {major}")
    _bundle_id, offset = _read_name(data, offset + 12)
    offset += 40  # deps.json and runtimeconfig.json locations, flags
    entries, apphost = [], len(data)
    for _ in range(count):
        start, size, compressed = struct.unpack_from("<qqq", data, offset)
        name, offset = _read_name(data, offset + 25)
        blob = data[start:start + (compressed or size)]
        # .NET compresses bundle entries with DeflateStream (raw deflate).
        entries.append((name, zlib.decompress(blob, -15) if compressed else blob))
        apphost = min(apphost, start)
    return apphost, entries


def embedded_images(data: bytes) -> list[str]:
    """SHA-256 of every PNG stream, plus a marker for each JFIF/Exif JPEG header."""
    found = []
    for match in re.finditer(re.escape(PNG_START), data):
        end = data.find(PNG_END, match.start())
        found.append(_sha256(data[match.start():end + len(PNG_END)]) if end != -1 else "truncated PNG")
    found += ["JPEG" for _ in JPEG_START.finditer(data)]
    return found


def reviewed_images() -> set[str]:
    """KoFi.png and the PNG frames of the app icon, read from the pinned repository files."""
    hashes = {REVIEWED_REPO_BINARIES["app/ValorantPorting/Resources/KoFi.png"]}
    icon = (ROOT / "app/ValorantPorting/ValorantPorting.ico").read_bytes()
    if _sha256(icon) != REVIEWED_REPO_BINARIES["app/ValorantPorting/ValorantPorting.ico"]:
        raise ValueError("ValorantPorting.ico changed: review it, then update REVIEWED_REPO_BINARIES")
    for index in range(struct.unpack_from("<H", icon, 4)[0]):
        size, offset = struct.unpack_from("<II", icon, 6 + 16 * index + 8)
        hashes.add(_sha256(icon[offset:offset + size]))
    return hashes


def check_app(path: Path, addon: Path | None = None) -> list[str]:
    """addon: the released add-on zip, the only archive the app may embed (byte for byte)."""
    data = path.read_bytes()
    try:
        apphost_size, entries = bundle_entries(data)
    except (ValueError, struct.error, zlib.error, UnicodeDecodeError) as error:
        return [f"{path.name}: {error}"]
    errors = []
    names = [name for name, _ in entries]
    for name in sorted(set(names) - BUNDLED_FILES):
        errors.append(f"{path.name}: {name}: unexpected bundled file (review it, then update BUNDLED_FILES)")
    if "ValorantPorting.dll" not in names:
        errors.append(f"{path.name}: ValorantPorting.dll is missing from the bundle")
    elif (key := known_game_key()) is not None and not any(key in blob for name, blob in entries if name == "ValorantPorting.dll"):
        errors.append(f"{path.name}: built without the game AES key (see docs/developer/building.md)")
    allowed = reviewed_images()
    own = [("apphost", data[:apphost_size])] + [e for e in entries if e[0] in OWN_ASSEMBLIES]
    for name, blob in own:
        # Only our own code: CUE4Parse.dll keeps the keys upstream hardcodes for other games.
        if _has_aes_key(blob):
            errors.append(f"{path.name}: {name}: contains an AES key")
        for image in embedded_images(blob):
            if image not in allowed:
                errors.append(f"{path.name}: {name}: unreviewed embedded image {image[:16]}")
    dll = b"".join(blob for name, blob in entries if name == "ValorantPorting.dll")
    package = addon.read_bytes() if addon else b""
    if package and package not in dll:
        errors.append(f"{path.name}: does not embed {addon.name}")
    elif dll.count(b"PK\x05\x06") != package.count(b"PK\x05\x06"):
        errors.append(f"{path.name}: ValorantPorting.dll: unreviewed embedded archive")
    for name, blob in own[1:]:
        if name != "ValorantPorting.dll" and b"PK\x05\x06" in blob:
            errors.append(f"{path.name}: {name}: unreviewed embedded archive")
    return errors


def check_sums(folder: Path, files: list[Path]) -> list[str]:
    sums = folder / "SHA256SUMS.txt"
    if not sums.is_file():
        return ["SHA256SUMS.txt is missing"]
    listed = {}
    for line in sums.read_text(encoding="utf-8").splitlines():
        digest, _, name = line.partition("  ")
        listed[name.strip()] = digest.strip().lower()
    errors = []
    for path in files:
        if path.name == sums.name:
            continue
        if path.name not in listed:
            errors.append(f"{path.name}: missing from SHA256SUMS.txt")
        elif listed.pop(path.name) != _sha256(path.read_bytes()):
            errors.append(f"{path.name}: checksum does not match SHA256SUMS.txt")
    errors += [f"{name}: listed in SHA256SUMS.txt but missing" for name in listed]
    return errors


def check_release(folder: Path) -> list[str]:
    errors = []
    files = sorted(p for p in folder.rglob("*") if p.is_file())
    if not files:
        return [f"{folder} contains no release files"]
    for path in files:
        rel = path.relative_to(folder).as_posix()
        if not any(fnmatch.fnmatchcase(rel, pattern) for pattern in RELEASE_FILES):
            errors.append(f"{rel}: not an allowed release file")
        elif path.suffix == ".zip":
            errors.extend(check_zip(path))
        elif path.suffix == ".exe":
            addons = sorted(path.parent.glob("ValorantPorting-Blender-*.zip"))
            errors.extend(check_app(path, addons[0] if addons else None))
            errors += [f"{name}: missing next to {path.name}" for name in APP_LICENSE_FILES
                       if not (path.parent / name).is_file()]
        elif path.suffix == ".txt" and (problem := _content_problem(path.read_bytes())):
            errors.append(f"{rel}: {problem}")
    if not errors:
        errors.extend(check_sums(folder, [p for p in files if p.parent == folder]))
    return errors


def check_repo() -> list[str]:
    listed = subprocess.run(
        ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
        cwd=ROOT, check=True, capture_output=True).stdout.decode("utf-8").split("\0")
    errors = []
    for name in filter(None, listed):
        path = ROOT / name
        if not path.is_file():
            continue  # deleted in the working tree, or a submodule
        suffix = PurePosixPath(name).suffix.lower()
        problem = _entry_problem(name)
        if problem is None:
            data = path.read_bytes()
            if suffix == ".blend" or data.startswith(BLEND_MAGIC):
                problem = _blend_problem(name, data)
            elif name in REVIEWED_REPO_BINARIES:
                if _sha256(data) != REVIEWED_REPO_BINARIES[name]:
                    problem = "changed binary (review it, then update REVIEWED_REPO_BINARIES)"
            elif suffix in REPO_BINARY_SUFFIXES or b"\0" in data[:8192]:
                problem = _content_problem(data) or "unreviewed binary file"
            elif (problem := _content_problem(data)) is None and len(data) > MAX_REPO_TEXT_BYTES:
                problem = "unexpectedly large file"
        if problem:
            errors.append(f"{name}: {problem}")
    return errors


def main(argv: list[str]) -> int:
    global GAME_KEY_FILE
    if argv and argv[0].startswith("--game-key="):
        # The key file of the variant being checked (tools/build.ps1 -Variant), or none.
        value = argv.pop(0).split("=", 1)[1]
        GAME_KEY_FILE = Path(value).resolve() if value else None
    if argv == ["--repo"]:
        errors = check_repo()
        scope = "repository"
    elif len(argv) == 1:
        errors = check_release(Path(argv[0]).resolve())
        scope = argv[0]
    else:
        print(__doc__)
        return 2
    for error in errors:
        print("LEAK CHECK:", error, file=sys.stderr)
    print(f"{scope}: {'FAILED' if errors else 'OK'} ({len(errors)} problem(s))")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
