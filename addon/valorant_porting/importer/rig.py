"""Bone size and the Tasty rig applied to imported characters."""
import importlib.util
import sys
from math import isfinite
from pathlib import Path


def _is_tasty_rig(value):
    return value == 1 or (isinstance(value, str) and value.casefold() == "tasty")


def _bone_scale(settings, asset_type):
    # The Tasty rig derives its controls from the original bone tails, so it keeps them.
    if asset_type == "Character" and _is_tasty_rig(settings.get("RigType", 0)):
        return 1.0
    try:
        percent = float(settings.get("BoneSize", 100))
    except (TypeError, ValueError):
        return 1.0
    return min(max(percent, 10.0), 500.0) / 100.0 if isfinite(percent) else 1.0


def _apply_tasty_rig(armature):
    # This module lives in the importer subpackage: the rig sits next to it, in the add-on package.
    module_name = f"{__package__.rpartition('.')[0]}.valorant_rig"
    addon_dir = Path(__file__).resolve().parents[1]
    candidates = (addon_dir / "valorant_rig", addon_dir.parent / "valorant_rig")
    rig_dir = next((path for path in candidates if (path / "__init__.py").is_file()), None)
    if rig_dir is None:
        raise FileNotFoundError("The bundled Tasty rig files are missing.")

    # Blender keeps the nested package alive across extension reloads.
    # Refresh both the adapter and its builder when either file changes.
    revision = tuple((p, p.stat().st_mtime_ns) for p in sorted(rig_dir.glob("*.py")))
    module = sys.modules.get(module_name)
    if getattr(module, "_loaded_revision", None) != revision:
        for key in tuple(sys.modules):
            if key.startswith(module_name + "."):
                sys.modules.pop(key)
        spec = importlib.util.spec_from_file_location(
            module_name,
            rig_dir / "__init__.py",
            submodule_search_locations=[str(rig_dir)])
        if spec is None or spec.loader is None:
            raise ImportError(f"Could not load the Tasty rig from {rig_dir}.")
        module = importlib.util.module_from_spec(spec)
        sys.modules[module_name] = module
        try:
            spec.loader.exec_module(module)
            module._loaded_revision = revision
        except Exception:
            sys.modules.pop(module_name, None)
            raise

    module.apply_rig(armature)
