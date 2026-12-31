"""Run with Python and a Blender executable path after tools/build.ps1 -AddonOnly.

Installs the packaged zips from dist/ with Blender's own operators, in a throwaway user folder:
the add-on as an extension on Blender 4.2 and newer and as a legacy add-on on 4.0 and 4.1,
then the standalone rig on 4.2 and newer.
"""
import os
from pathlib import Path
import subprocess
import sys
import tempfile

# Blender removes bl_info when enabling an extension. A plain Python
# import followed by register() cannot exercise that behavior.
SCRIPT = """
import bpy, sys, os
from pathlib import Path
addon_zip, rig_zip, version = sys.argv[-3:]
user = Path(os.environ["BLENDER_USER_RESOURCES"]).resolve()
if bpy.app.version >= (4, 2, 0):
    name = "bl_ext.user_default.valorant_porting"
    assert bpy.ops.extensions.package_install_files(filepath=addon_zip, repo="user_default") == {"FINISHED"}
else:
    name = "valorant_porting"
    assert bpy.ops.preferences.addon_install(filepath=addon_zip) == {"FINISHED"}
for _ in range(2):
    assert bpy.ops.preferences.addon_enable(module=name) == {"FINISHED"}
    addon = sys.modules[name]
    assert Path(addon.__file__).resolve().is_relative_to(user)
    assert addon.server.instance.version == version
    assert bpy.app.timers.is_registered(addon._tick)
    assert hasattr(bpy.types, "VP_PT_main")
    assert bpy.ops.preferences.addon_disable(module=name) == {"FINISHED"}
    assert not bpy.app.timers.is_registered(addon._tick)
    assert not hasattr(bpy.types, "VP_PT_main")
print("PASS add-on", "extension" if "." in name else "legacy add-on", version, "on Blender", bpy.app.version_string)
if bpy.app.version >= (4, 2, 0):
    assert bpy.ops.preferences.addon_install(filepath=rig_zip) == {"FINISHED"}
    assert bpy.ops.preferences.addon_enable(module="valorant_rig") == {"FINISHED"}
    assert Path(sys.modules["valorant_rig"].__file__).resolve().is_relative_to(user)
    assert bpy.ops.preferences.addon_disable(module="valorant_rig") == {"FINISHED"}
    print("PASS rig on Blender", bpy.app.version_string)
"""


def check(blender):
    root = Path(__file__).resolve().parents[2]
    version = (root / "VERSION").read_text().strip()
    addon_zip = root / "dist" / f"ValorantPorting-Blender-{version}.zip"
    rig_zip = next((root / "dist").glob("ValorantPorting-Rig-*.zip"))
    with tempfile.TemporaryDirectory(prefix="vp-install-") as folder:
        env = dict(os.environ, BLENDER_USER_RESOURCES=folder)
        subprocess.run([blender, "--background", "--factory-startup",
                        "--python-exit-code", "1", "--python-expr", SCRIPT,
                        "--", str(addon_zip), str(rig_zip), version], check=True, env=env)


if __name__ == "__main__":
    check(sys.argv[1] if len(sys.argv) > 1 else "blender")
