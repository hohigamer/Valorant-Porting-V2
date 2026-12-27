"""Import options read from the scene, the per-import context and the result reported to the app."""
from types import SimpleNamespace

from .rig import _bone_scale


DEFAULT_OPTIONS = dict(
    reorient_mode="AUTO",
    collection_mode="REUSE",
    import_textures=True,
    build_materials=True,
    rebuild_materials=False,
    bone_display="KEEP",
    bones_in_front=False,
    select_imported=True,
)


def options_from_scene(scene):
    values = dict(DEFAULT_OPTIONS)
    settings = getattr(scene, "valorant_porting", None) if scene else None
    if settings is not None:
        for key in values:
            values[key] = getattr(settings, key, values[key])
    return SimpleNamespace(**values)


class ImportResult:
    def __init__(self, name, asset_type):
        self.name = name
        self.asset_type = asset_type
        self.collection = ""
        self.meshes = 0
        self.motion = None
        self.materials_built = 0
        self.materials_reused = 0
        self.textures_loaded = 0
        self.missing_textures = []
        self.warnings = []
        self.errors = []
        self.seconds = 0.0

    @property
    def status(self):
        if self.meshes == 0 and not self.motion:
            return "ERROR" if self.errors else "WARN"
        if self.errors or self.warnings or self.missing_textures:
            return "WARN"
        return "OK"

    def summary(self):
        if self.motion:
            return self.motion
        parts = [f"{self.meshes} mesh(es)", f"{self.materials_built} material(s)"]
        if self.materials_reused:
            parts.append(f"{self.materials_reused} reused")
        if self.missing_textures:
            parts.append(f"{len(self.missing_textures)} missing texture(s)")
        if self.errors:
            parts.append(f"{len(self.errors)} error(s)")
        return ", ".join(parts) + f" in {self.seconds:.1f}s"


class _Context:
    def __init__(self, payload, opts, result):
        self.assets_root = payload.get("AssetsRoot") or ""
        settings = payload.get("Settings") or {}
        mode = opts.reorient_mode
        self.reorient = bool(settings.get("ReorientBones")) if mode == "AUTO" else mode == "ON"
        self.payload_settings = settings
        self.bone_scale = _bone_scale(settings, (payload.get("Data") or {}).get("Type"))
        self.opts = opts
        self.result = result
        self.total = 1
        self.done = 0

    def step(self, text):
        self.done += 1
        return min(self.done / max(self.total, 1), 0.99), text
