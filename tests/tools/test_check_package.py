"""Leak check and packaging tests; run with python -m unittest discover -s tests/tools -p "test_*.py"."""
import hashlib
import importlib.util
from unittest import mock
from pathlib import Path
import struct
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[2]


def load(name):
    spec = importlib.util.spec_from_file_location(name, ROOT / "tools" / f"{name}.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


check = load("check_package")
packager = load("package_addons")


class LeakCheckTests(unittest.TestCase):
    def setUp(self):
        self.folder = Path(tempfile.mkdtemp(prefix="vp-leak-"))
        # Ignore the game key of this machine: tests that need one write their own key file.
        patch = mock.patch.object(check, "GAME_KEY_FILE", self.folder / "missing.key")
        patch.start()
        self.addCleanup(patch.stop)
        check.known_game_key.cache_clear()
        self.addCleanup(check.known_game_key.cache_clear)

    def tearDown(self):
        for path in sorted(self.folder.rglob("*"), reverse=True):
            path.rmdir() if path.is_dir() else path.unlink()
        self.folder.rmdir()

    @staticmethod
    def write_sums(folder):
        lines = [f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}"
                 for p in sorted(folder.iterdir()) if p.name != "SHA256SUMS.txt"]
        (folder / "SHA256SUMS.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")

    @staticmethod
    def bundle(names, apphost=b"", dll=b"", core=b"{}", infra=b"{}"):
        """A minimal .NET single-file bundle (v6) with the given entry names."""
        body = bytearray(b"MZ" + apphost + bytes(8) + check.BUNDLE_SIGNATURE)
        blobs = {name: {"ValorantPorting.dll": dll, "ValorantPorting.Core.dll": core,
                         "ValorantPorting.Infrastructure.dll": infra}.get(name, b"{}") for name in names}
        starts = {}
        for name in names:
            starts[name] = len(body)
            body += blobs[name]
        header = len(body)
        body += struct.pack("<IIi", 6, 0, len(names)) + bytes([2]) + b"id" + bytes(40)
        for name in names:
            body += struct.pack("<qqqB", starts[name], len(blobs[name]), 0, 1) + bytes([len(name)]) + name.encode()
        marker = body.find(check.BUNDLE_SIGNATURE)
        body[marker - 8:marker] = struct.pack("<q", header)
        return bytes(body)

    def zip_with(self, entries, name="ValorantPorting-Blender-1.0.0.zip", license=True):
        if license:
            entries = {"valorant_porting/LICENSE": "GNU GENERAL PUBLIC LICENSE", **entries}
        with zipfile.ZipFile(self.folder / name, "w") as package:
            for entry, data in entries.items():
                package.writestr(entry, data)

    def test_rejects_game_files_and_oodle(self):
        self.zip_with({
            "valorant_porting/__init__.py": "",
            "valorant_porting/Assets/T_Agent_DF.png": "x",
            "valorant_porting/mesh.psk": "x",
            "valorant_porting/oo2core_9_win64.dll": "x",
            "valorant_porting/ShooterGame/Content/a.uasset": "x",
        })
        errors = check.check_release(self.folder)
        self.assertEqual(4, len(errors), errors)

    def test_assets_page_source_is_the_only_allowed_assets_folder(self):
        self.assertIsNone(check._entry_problem("app/ValorantPorting/Features/Assets/AssetsPage.xaml.cs"))
        self.assertIsNone(check._entry_problem("app/ValorantPorting/Features/Assets/AssetsPage.xaml"))
        self.assertEqual("forbidden folder", check._entry_problem("app/ValorantPorting/Features/Assets/T_Agent_DF.png"))
        self.assertEqual("forbidden folder", check._entry_problem("app/ValorantPorting/Features/Assets/Sub/A.cs"))
        self.assertEqual("forbidden folder", check._entry_problem("addon/Features/Assets/a.cs"))

    def test_rejects_aes_keys(self):
        key = "0x" + "4B" * 32
        self.assertEqual("AES key", check._content_problem(f'mainKey = "{key}";'.encode()))
        self.assertEqual("AES key", check._content_problem(key.encode("utf-16-le")))
        # SHA-256 pins are not keys.
        self.assertIsNone(check._content_problem(("ab" * 32).encode()))
        self.zip_with({"valorant_porting/__init__.py": "", "valorant_porting/keys.py": f"KEY = '{key}'"})
        self.assertTrue(any("AES key" in e for e in check.check_release(self.folder)))

    def test_rejects_known_game_key_in_any_form(self):
        key = bytes(range(32))
        key_file = self.folder / "game.key"
        key_file.write_text("0x" + key.hex().upper() + "\n", encoding="utf-8")
        check.known_game_key.cache_clear()
        try:
            with mock.patch.object(check, "GAME_KEY_FILE", key_file):
                self.assertEqual(key, check.known_game_key())
                self.assertEqual("AES key", check._content_problem(key.hex().upper().encode()))
                self.assertEqual("AES key", check._content_problem(key.hex().encode("utf-16-le")))
                self.assertEqual("AES key", check._content_problem(
                    ("Bytes => [" + "".join(f"0x{b:02X}," for b in key) + "];").encode()))
                # Raw bytes are how the app embeds the key; they are not text.
                self.assertIsNone(check._content_problem(b"\x01" + key))
        finally:
            check.known_game_key.cache_clear()

    def test_rejects_unreviewed_and_changed_blends(self):
        self.zip_with({"valorant_porting/VP_Materials.blend": b"changed",
                       "valorant_porting/Agent.blend": b"x"})
        errors = check.check_release(self.folder)
        self.assertTrue(any("changed .blend" in e for e in errors), errors)
        self.assertTrue(any("unreviewed .blend" in e for e in errors), errors)

    def test_rejects_unexpected_release_files(self):
        (self.folder / "oodle-data-shared.dll").write_bytes(b"x")
        (self.folder / "ReleaseArt.png").write_bytes(b"x")
        self.assertEqual(2, len(check.check_release(self.folder)))

    def test_packaged_addons_pass_and_are_reproducible(self):
        first = packager.package(self.folder / "a")
        second = packager.package(self.folder / "b")
        for one, two in zip(first, second):
            self.assertEqual(one.name, two.name)
            self.assertEqual(one.read_bytes(), two.read_bytes())
        self.write_sums(self.folder / "a")
        self.assertEqual([], check.check_release(self.folder / "a"))
        with zipfile.ZipFile(first[0]) as package:
            names = package.namelist()
        self.assertIn("valorant_porting/blender_manifest.toml", names)
        self.assertIn("valorant_porting/valorant_rig/data/legacy/fortnite_porting_data.blend", names)
        self.assertFalse(any("__pycache__" in n or n.endswith(".pyc") for n in names))

    def test_rejects_disguised_content_and_unsafe_paths(self):
        self.zip_with({
            "valorant_porting/notes.txt": b"PK\x03\x04 nested zip",
            "valorant_porting/helper.py": b"MZ\x90\x00 native binary",
            "valorant_porting/icon": b"\x89PNG\r\n\x1a\n image",
            "valorant_porting/font.bin": b"OTTO font",
            "valorant_porting/../escape.py": b"",
            "valorant_porting/scene.data": b"BLENDER-v400",
        })
        errors = check.check_release(self.folder)
        for expected in ("nested archive", "native binary", "unreviewed image", "font", "unsafe path",
                         "unreviewed .blend"):
            self.assertTrue(any(expected in e for e in errors), (expected, errors))

    def test_checksums_must_match(self):
        self.zip_with({"valorant_porting/__init__.py": ""})
        self.write_sums(self.folder)
        self.assertEqual([], check.check_release(self.folder))
        self.zip_with({"valorant_porting/__init__.py": "changed"})
        self.assertTrue(any("checksum" in e for e in check.check_release(self.folder)))

    def test_requires_license_files(self):
        self.zip_with({"valorant_porting/__init__.py": "bl_info = {}"}, license=False)
        self.write_sums(self.folder)
        self.assertIn("ValorantPorting-Blender-1.0.0.zip: no license file", check.check_release(self.folder))

        self.zip_with({"valorant_porting/__init__.py": "bl_info = {}"})
        addon = (self.folder / "ValorantPorting-Blender-1.0.0.zip").read_bytes()
        (self.folder / "ValorantPorting.exe").write_bytes(self.bundle(["ValorantPorting.dll"], dll=addon))
        self.write_sums(self.folder)
        errors = check.check_release(self.folder)
        self.assertIn("LICENSE.txt: missing next to ValorantPorting.exe", errors)
        self.assertIn("THIRD-PARTY-NOTICES.txt: missing next to ValorantPorting.exe", errors)

        (self.folder / "LICENSE.txt").write_text("GNU GENERAL PUBLIC LICENSE", encoding="utf-8")
        (self.folder / "THIRD-PARTY-NOTICES.txt").write_text("Third-party notices", encoding="utf-8")
        self.write_sums(self.folder)
        self.assertEqual([], check.check_release(self.folder))

    def test_app_bundle_allowlist_and_embedded_images(self):
        icon = (ROOT / "app/ValorantPorting/ValorantPorting.ico").read_bytes()
        count = struct.unpack_from("<H", icon, 4)[0]
        size, offset = struct.unpack_from("<II", icon, 6 + 16 * (count - 1) + 8)
        frame = icon[offset:offset + size]
        kofi = (ROOT / "app/ValorantPorting/Resources/KoFi.png").read_bytes()
        app = self.folder / "ValorantPorting.exe"

        app.write_bytes(self.bundle(["ValorantPorting.dll", "Newtonsoft.Json.dll"], apphost=frame, dll=kofi))
        self.assertEqual([], check.check_app(app))

        app.write_bytes(self.bundle(["ValorantPorting.dll", "oo2core_9_win64.dll"]))
        self.assertTrue(any("unexpected bundled file" in e for e in check.check_app(app)))

        foreign = b"\x89PNG\r\n\x1a\n" + b"game texture" + b"IEND\xaeB`\x82"
        app.write_bytes(self.bundle(["ValorantPorting.dll"], dll=foreign))
        self.assertTrue(any("unreviewed embedded image" in e for e in check.check_app(app)))
        app.write_bytes(self.bundle(["ValorantPorting.dll"], apphost=b"\xff\xd8\xff\xe0\x00\x10JFIF\x00"))
        self.assertTrue(any("unreviewed embedded image" in e for e in check.check_app(app)))
        # Our other assemblies are scanned like the app itself.
        app.write_bytes(self.bundle(["ValorantPorting.dll", "ValorantPorting.Core.dll"], core=foreign))
        self.assertTrue(any("ValorantPorting.Core.dll: unreviewed embedded image" in e for e in check.check_app(app)))
        app.write_bytes(self.bundle(["ValorantPorting.dll", "ValorantPorting.Infrastructure.dll"], infra=foreign))
        self.assertTrue(any("ValorantPorting.Infrastructure.dll: unreviewed embedded image" in e for e in check.check_app(app)))

        app.write_bytes(b"MZ not a bundle")
        self.assertTrue(check.check_app(app))

    def test_app_embeds_exactly_the_released_addon(self):
        self.zip_with({"valorant_porting/__init__.py": ""})
        addon = self.folder / "ValorantPorting-Blender-1.0.0.zip"
        app = self.folder / "ValorantPorting.exe"
        app.write_bytes(self.bundle(["ValorantPorting.dll"], dll=addon.read_bytes()))
        self.assertEqual([], check.check_app(app, addon))
        # An archive in a build shipped without its add-on zip.
        self.assertTrue(any("unreviewed embedded archive" in e for e in check.check_app(app)))
        # The released zip changed after the build.
        self.zip_with({"valorant_porting/__init__.py": "changed"})
        self.assertTrue(any("does not embed" in e for e in check.check_app(app, addon)))
        # A second archive next to the add-on.
        app.write_bytes(self.bundle(["ValorantPorting.dll"], dll=addon.read_bytes() * 2))
        self.assertTrue(any("unreviewed embedded archive" in e for e in check.check_app(app, addon)))
        # The add-on belongs in the app assembly only.
        app.write_bytes(self.bundle(["ValorantPorting.dll", "ValorantPorting.Core.dll"], dll=addon.read_bytes(), core=addon.read_bytes()))
        self.assertTrue(any("ValorantPorting.Core.dll: unreviewed embedded archive" in e for e in check.check_app(app, addon)))
        app.write_bytes(self.bundle(["ValorantPorting.dll", "ValorantPorting.Infrastructure.dll"], dll=addon.read_bytes(),
                                    infra=addon.read_bytes()))
        self.assertTrue(any("ValorantPorting.Infrastructure.dll: unreviewed embedded archive" in e
                            for e in check.check_app(app, addon)))

    @unittest.skipUnless((ROOT / "dist" / "ValorantPorting.exe").is_file(), "no local build in dist/")
    def test_built_app_passes(self):
        dist = ROOT / "dist"
        addons = sorted(dist.glob("ValorantPorting-Blender-*.zip"))
        self.assertEqual([], check.check_app(dist / "ValorantPorting.exe", addons[0] if addons else None))


if __name__ == "__main__":
    unittest.main()
