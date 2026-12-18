"""Run with Python and a Blender executable path after tools/build.ps1 -AddonOnly."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile


def check(blender):
    root = Path(__file__).resolve().parents[2]
    version = (root / "VERSION").read_text().strip()
    archive = root / "dist" / f"ValorantPorting-Blender-{version}.zip"
    with tempfile.TemporaryDirectory(prefix="vp-extension-") as folder:
        extensions = Path(folder, "extensions")
        repo = extensions / "user_default"
        with zipfile.ZipFile(archive) as package:
            package.extractall(repo)
        env = dict(os.environ, BLENDER_USER_RESOURCES=folder,
                   BLENDER_USER_CONFIG=str(Path(folder, "config")),
                   BLENDER_USER_EXTENSIONS=str(extensions))
        # Blender removes bl_info when enabling an extension. A plain Python
        # import followed by register() cannot exercise that behavior.
        script = """
import bpy, sys, os
from pathlib import Path
name = "bl_ext.user_default.valorant_porting"
for _ in range(2):
    assert bpy.ops.preferences.addon_enable(module=name) == {"FINISHED"}
    addon = sys.modules[name]
    assert Path(addon.__file__).resolve().is_relative_to(Path(os.environ["BLENDER_USER_EXTENSIONS"]).resolve())
    assert addon.server.instance.version == sys.argv[-1]
    assert bpy.app.timers.is_registered(addon._tick)
    assert bpy.ops.preferences.addon_disable(module=name) == {"FINISHED"}
    assert not bpy.app.timers.is_registered(addon._tick)
print("PASS extension registration", sys.argv[-1])
"""
        subprocess.run([blender, "--background", "--factory-startup",
                        "--python-exit-code", "1", "--python-expr", script,
                        "--", version], check=True, env=env)


if __name__ == "__main__":
    check(sys.argv[1] if len(sys.argv) > 1 else "blender")
