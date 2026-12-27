"""Import pipeline: meshes, textures, materials and attachments.

`run_import` is a generator. It yields (fraction, text) between steps so the
main-thread timer can let Blender redraw (progress bar) while a big asset loads.

Modules, in dependency order:
- rig: bone size and the Tasty rig
- options: scene options, the per-import context and the result sent back to the app
- assets: paths inside AssetsRoot, meshes and textures
- part_materials: materials of characters, weapons and props
- scene: target collection, attachment constraints, final selection
- spray, maps: the two asset types with their own scene layout
- parts: characters, weapons and props
- links: linked textures reloaded when the app writes them again
- pipeline: run_import, the entry point
"""
if "pipeline" in locals():
    # Add-on reload during development: refresh the submodules before rebinding the names below.
    import importlib

    for _module in (rig, options, assets, part_materials, scene, spray, maps, parts, links, pipeline):  # noqa: F821
        importlib.reload(_module)

from .. import materials
from ..io_import_scene_unreal_psa_psk_400 import pskimport, psaimport
from . import rig, options, assets, part_materials, scene, spray, maps, parts, links, pipeline
from .assets import import_mesh, import_texture, ensure_shaders, resolve_asset_path
from .links import _linked_images, _watches, refresh_links
from .options import DEFAULT_OPTIONS, ImportResult, _Context, options_from_scene
from .part_materials import MATERIAL_LAYOUT, _hidden_at_rest, import_material
from .pipeline import run_import
from .rig import _bone_scale
from .scene import prepare_collection

__all__ = [
    "DEFAULT_OPTIONS", "ImportResult", "MATERIAL_LAYOUT", "ensure_shaders", "import_material", "import_mesh",
    "import_texture", "materials", "options_from_scene", "prepare_collection", "psaimport", "pskimport",
    "refresh_links", "resolve_asset_path", "run_import",
]
