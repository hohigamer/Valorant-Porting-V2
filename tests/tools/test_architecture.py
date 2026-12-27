"""The app layers only reference downwards: app -> Infrastructure -> Core (docs/developer/architecture.md)."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[2]
APP = ROOT / "app"
LAYERS = {
    "ValorantPorting.Core": set(),
    "ValorantPorting.Infrastructure": {"ValorantPorting.Core"},
}
WPF_NAMESPACES = re.compile(r"^\s*(?:global\s+)?using\s+(?:static\s+)?System\.Windows\b", re.MULTILINE)


class ArchitectureTests(unittest.TestCase):
    def test_layers_reference_only_the_layers_below(self):
        for layer, allowed in LAYERS.items():
            project = (APP / layer / f"{layer}.csproj").read_text(encoding="utf-8-sig")
            references = {Path(p.replace("\\", "/")).stem
                          for p in re.findall(r'<ProjectReference\s+Include="([^"]+)"', project)}
            own = {r for r in references if r.startswith("ValorantPorting")}
            self.assertEqual(allowed, own, layer)

    def test_layers_do_not_use_wpf(self):
        for layer in LAYERS:
            folder = APP / layer
            project = (folder / f"{layer}.csproj").read_text(encoding="utf-8-sig")
            self.assertNotRegex(project, r"<UseWPF>\s*true", layer)
            self.assertNotRegex(project, r"<TargetFramework>[^<]*-windows", layer)
            for source in folder.rglob("*.cs"):
                if {"bin", "obj"} & set(source.relative_to(folder).parts):
                    continue
                self.assertIsNone(WPF_NAMESPACES.search(source.read_text(encoding="utf-8-sig")),
                                  source.relative_to(ROOT))


if __name__ == "__main__":
    unittest.main()
