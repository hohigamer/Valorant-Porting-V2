bl_info = {
    "name": "Valorant Porting",
    "author": "Natryzz, Hohigamer",
    "version": (1, 0, 0),
    "blender": (4, 0, 0),
    "location": "3D Viewport > Sidebar (N) > Valorant",
    "description": "Receives Valorant assets from the Valorant Porting app and builds them in Blender",
    "doc_url": "https://github.com/hohigamer/Valorant-Porting-V2",
    "category": "Import",
}

# Blender's extension loader removes bl_info before calling register().
_ADDON_VERSION = ".".join(map(str, bl_info["version"]))

if "bpy" in locals():
    import importlib

    from . import materials, principled, prop_material
    for _module in (utils, state, server, principled, materials, prop_material, importer, ui):
        importlib.reload(_module)
else:
    import bpy
    from . import utils, state, server, importer, ui

import queue
import traceback

from .utils import Log

_generator = None      # the import currently being processed (importer.run_import)
_current_name = ""
_job = None


def _clear_status():
    try:
        bpy.context.workspace.status_text_set(None)
    except Exception:
        pass
    return None


def _finish(result):
    server.instance.report(_job, "Failed" if result.errors else "Completed", 1,
                           "; ".join(result.errors) or result.summary())
    state.state.busy = False
    state.state.progress = 1.0
    state.state.last = result
    ui.record_history(result)

    message = f"Valorant Porting: {'failed' if result.errors else 'imported'} {result.name} ({result.summary()})"
    try:
        bpy.context.workspace.status_text_set(message)
        bpy.app.timers.register(_clear_status, first_interval=6.0)
    except Exception:
        pass
    try:
        bpy.ops.ed.undo_push(message=f"Import {result.name}")
    except Exception:
        pass
    ui.redraw()


def _fail(exc):
    global _generator
    server.instance.report(_job, "Failed", detail=exc)
    Log.error("Import failed:\n" + "".join(traceback.format_exception(type(exc), exc, exc.__traceback__)))
    _generator = None
    state.state.busy = False
    ui.record_history(name=_current_name, message=str(exc))
    ui.redraw()


def _tick():
    """Main-thread timer: drains the server queue and steps the running import."""
    global _generator, _current_name, _job
    try:
        if _generator is None:
            try:
                payload = server.instance.messages.get_nowait()
            except queue.Empty:
                return 0.1

            _job = payload.get("JobId")
            options = importer.options_from_scene(bpy.context.scene)
            _current_name = (payload.get("Data") or {}).get("Name") or "Import"
            state.state.assets_root = payload.get("AssetsRoot") or ""
            state.state.busy = True
            state.state.progress = 0.0
            state.state.text = f"Importing {_current_name}"
            _generator = importer.run_import(payload, options)

        try:
            fraction, text = next(_generator)
            server.instance.report(_job, "Importing", fraction, text)
            state.state.progress, state.state.text = fraction, text
            ui.redraw()
        except StopIteration as stop:
            _generator = None
            _finish(stop.value)
        except Exception as exc:
            _fail(exc)
        return 0.01
    except Exception as exc:
        server.instance.report(_job, "Failed", detail=exc)
        # Never raise out of a timer: Blender would unregister it and imports would stop for good.
        Log.error(traceback.format_exc())
        _generator = None
        state.state.busy = False
        return 0.5


def register():
    server.instance.version = _ADDON_VERSION
    server.instance.blender_version = ".".join(map(str, bpy.app.version))
    ui.register()

    prefs = ui.get_prefs()
    if prefs is None or prefs.auto_start:
        server.instance.start("127.0.0.1", ui.server_port())

    if not bpy.app.timers.is_registered(importer.refresh_links):
        bpy.app.timers.register(importer.refresh_links, first_interval=3, persistent=True)
    if not bpy.app.timers.is_registered(_tick):
        bpy.app.timers.register(_tick, first_interval=0.5, persistent=True)


def unregister():
    global _generator
    if bpy.app.timers.is_registered(importer.refresh_links):
        bpy.app.timers.unregister(importer.refresh_links)
    importer._watches.clear()
    if bpy.app.timers.is_registered(_tick):
        bpy.app.timers.unregister(_tick)
    _generator = None
    server.instance.stop()
    ui.unregister()
