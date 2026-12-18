"""Pinned downloads must follow the submodules they depend on."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
OODLE_HELPER = ROOT / "external/CUE4Parse/CUE4Parse/Compression/OodleHelper.cs"


class PinTests(unittest.TestCase):
    @unittest.skipUnless(OODLE_HELPER.is_file(), "CUE4Parse submodule not checked out")
    def test_oodle_hash_matches_the_cue4parse_release(self):
        # The app only keeps an Oodle download whose SHA-256 it knows; a CUE4Parse
        # update that moves to another OodleUE release must update that hash too.
        release = re.search(r'RELEASE_URL\s*=\s*".*/download/([^"/]+)"', OODLE_HELPER.read_text(encoding="utf-8"))
        viewmodel = (ROOT / "app/ValorantPorting/ViewModels/CUE4ParseViewModel.cs").read_text(encoding="utf-8")
        self.assertIsNotNone(release)
        self.assertIn(f"OodleUE release {release.group(1)}", viewmodel)


if __name__ == "__main__":
    unittest.main()
