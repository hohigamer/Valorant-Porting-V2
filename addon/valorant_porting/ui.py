"""Properties, preferences, operators and the sidebar panel."""
import os
import socket
import time

import bpy
from bpy.props import (BoolProperty, CollectionProperty, EnumProperty, IntProperty,
                       PointerProperty, StringProperty)
from bpy.types import AddonPreferences, Operator, Panel, PropertyGroup

from . import server
from .state import state
from .utils import Log

DEFAULT_PORT = 24283
HISTORY_LIMIT = 20

_valid_icons = None


def _icon(name):
    """Return `name` if this Blender version has that icon, else 'NONE'."""
    global _valid_icons
    if _valid_icons is None:
        try:
            _valid_icons = set(bpy.types.UILayout.bl_rna.functions["label"]
                               .parameters["icon"].enum_items.keys())
        except Exception:
            _valid_icons = False
    if _valid_icons is False:
        return name
    return name if name in _valid_icons else "NONE"


def get_prefs():
    try:
        return bpy.context.preferences.addons[__package__].preferences
    except Exception:
        return None


def server_port():
    prefs = get_prefs()
    return prefs.port if prefs is not None else DEFAULT_PORT


def redraw():
    try:
        for window in bpy.context.window_manager.windows:
            for area in window.screen.areas:
                if area.type == "VIEW_3D":
                    area.tag_redraw()
    except Exception:
        pass


# ------------------------------------------------------------------ properties
class VP_Settings(PropertyGroup):
    reorient_mode: EnumProperty(
        name="Reorient Bones",
        description="Rotate imported bones to point along their children",
        items=[("AUTO", "Auto", "Use the setting sent by the Valorant Porting app"),
               ("ON", "Always", "Always reorient bones"),
               ("OFF", "Never", "Never reorient bones")],
        default="AUTO")
    collection_mode: EnumProperty(
        name="If Collection Exists",
        description="What to do when a collection with the asset's name already exists",
        items=[("REUSE", "Add to Existing", "Import into the existing collection"),
               ("UNIQUE", "Make New", "Create a new numbered collection"),
               ("REPLACE", "Replace", "Delete the old collection contents first")],
        default="REUSE")
    import_textures: BoolProperty(
        name="Import Textures",
        description="Load texture images. Turn off for a fast, untextured import",
        default=True)
    build_materials: BoolProperty(
        name="Build Materials",
        description="Create the Valorant shader setup for each material slot",
        default=True)
    rebuild_materials: BoolProperty(
        name="Rebuild Existing Materials",
        description="Rebuild materials that were already created by an earlier import",
        default=False)
    bone_display: EnumProperty(
        name="Bone Display",
        items=[("KEEP", "Keep", "Leave the display type as imported"),
               ("STICK", "Stick", "Thin sticks, easier to read on busy rigs"),
               ("OCTAHEDRAL", "Octahedral", "Classic octahedral bones")],
        default="KEEP")
    bones_in_front: BoolProperty(
        name="Bones In Front",
        description="Draw armatures in front of the mesh",
        default=False)
    select_imported: BoolProperty(name="Select Imported", default=True)


class VP_HistoryItem(PropertyGroup):
    name: StringProperty()
    asset_type: StringProperty()
    collection: StringProperty()
    summary: StringProperty()
    status: StringProperty(default="OK")
    stamp: StringProperty()


def record_history(result=None, name="", message=""):
    wm = bpy.context.window_manager
    wm.vp_history.add()
    wm.vp_history.move(len(wm.vp_history) - 1, 0)
    item = wm.vp_history[0]
    item.stamp = time.strftime("%H:%M")
    if result is not None:
        item.name = result.name
        item.asset_type = result.asset_type or ""
        item.collection = result.collection
        item.summary = result.summary()
        item.status = result.status
    else:
        item.name = name or "Import"
        item.summary = message
        item.status = "ERROR"
    while len(wm.vp_history) > HISTORY_LIMIT:
        wm.vp_history.remove(len(wm.vp_history) - 1)


# ----------------------------------------------------------------- preferences
class VP_Preferences(AddonPreferences):
    bl_idname = __package__

    port: IntProperty(
        name="Port",
        description="Preferred UDP port. Other windows automatically use a free port",
        default=DEFAULT_PORT, min=1024, max=65535)
    auto_start: BoolProperty(
        name="Start Server Automatically",
        description="Start listening as soon as Blender starts",
        default=True)

    def draw(self, context):
        layout = self.layout
        layout.prop(self, "auto_start")
        row = layout.row()
        row.prop(self, "port")
        row.operator("valorant_porting.restart_server", text="Apply", icon=_icon("FILE_REFRESH"))
        layout.label(text="Registered versions report their active port automatically.",
                     icon=_icon("INFO"))


# ------------------------------------------------------------------- operators
class VP_OT_start_server(Operator):
    bl_idname = "valorant_porting.start_server"
    bl_label = "Start Server"
    bl_description = "Start listening for assets sent from the Valorant Porting app"

    def execute(self, context):
        if server.instance.start("127.0.0.1", server_port()):
            self.report({"INFO"}, f"Listening on port {server.instance.port}")
        else:
            self.report({"ERROR"}, server.instance.error)
        redraw()
        return {"FINISHED"}


class VP_OT_stop_server(Operator):
    bl_idname = "valorant_porting.stop_server"
    bl_label = "Stop Server"
    bl_description = "Stop listening for assets"

    def execute(self, context):
        server.instance.stop()
        redraw()
        return {"FINISHED"}


class VP_OT_restart_server(Operator):
    bl_idname = "valorant_porting.restart_server"
    bl_label = "Restart Server"
    bl_description = "Restart the server (applies a changed port)"

    def execute(self, context):
        server.instance.stop()
        if server.instance.start("127.0.0.1", server_port()):
            self.report({"INFO"}, f"Listening on port {server.instance.port}")
        else:
            self.report({"ERROR"}, server.instance.error)
        redraw()
        return {"FINISHED"}


class VP_OT_test_connection(Operator):
    bl_idname = "valorant_porting.test_connection"
    bl_label = "Test Connection"
    bl_description = "Send a ping to the server to check it is reachable"

    def execute(self, context):
        inst = server.instance
        if not inst.running:
            self.report({"WARNING"}, "The server is not running")
            return {"CANCELLED"}
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
            probe.settimeout(1.0)
            try:
                probe.sendto(server.PING.encode("ascii"), (inst.host, inst.port))
                reply, _addr = probe.recvfrom(64)
            except OSError:
                self.report({"ERROR"}, "No answer from the server")
                return {"CANCELLED"}
        if reply.decode("ascii", errors="replace") == server.PING:
            self.report({"INFO"}, "Server is reachable")
            return {"FINISHED"}
        self.report({"ERROR"}, "Unexpected answer from the server")
        return {"CANCELLED"}


class VP_OT_select_import(Operator):
    bl_idname = "valorant_porting.select_import"
    bl_label = "Select Import"
    bl_description = "Select the objects of this import"
    bl_options = {"REGISTER", "UNDO"}

    collection: StringProperty()
    frame: BoolProperty(default=False)

    def execute(self, context):
        coll = bpy.data.collections.get(self.collection)
        if coll is None:
            self.report({"WARNING"}, f"Collection '{self.collection}' no longer exists")
            return {"CANCELLED"}
        for obj in context.view_layer.objects:
            obj.select_set(False)
        first = None
        for obj in coll.all_objects:
            try:
                obj.select_set(True)
            except RuntimeError:
                continue
            first = first or obj
        if first is not None:
            context.view_layer.objects.active = first
        if self.frame and first is not None:
            try:
                bpy.ops.view3d.view_selected(use_all_regions=False)
            except RuntimeError:
                pass
        return {"FINISHED"}


class VP_OT_clear_history(Operator):
    bl_idname = "valorant_porting.clear_history"
    bl_label = "Clear History"

    def execute(self, context):
        context.window_manager.vp_history.clear()
        return {"FINISHED"}


class VP_OT_cleanup_unused(Operator):
    bl_idname = "valorant_porting.cleanup_unused"
    bl_label = "Clean Up Unused Data"
    bl_description = "Remove meshes, materials, images and node groups that nothing uses any more"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        removed = 0
        for _pass in range(3):  # freeing one block can orphan the next
            changed = 0
            for block in (bpy.data.meshes, bpy.data.armatures, bpy.data.materials,
                          bpy.data.images, bpy.data.node_groups):
                for item in list(block):
                    if item.users == 0 and not item.use_fake_user:
                        block.remove(item)
                        changed += 1
            removed += changed
            if not changed:
                break
        self.report({"INFO"}, f"Removed {removed} unused data-block(s)")
        return {"FINISHED"}


class VP_OT_copy_log(Operator):
    bl_idname = "valorant_porting.copy_log"
    bl_label = "Copy Log"
    bl_description = "Copy the addon log to the clipboard (handy for bug reports)"

    def execute(self, context):
        context.window_manager.clipboard = Log.as_text()
        self.report({"INFO"}, "Log copied to clipboard")
        return {"FINISHED"}


def _assets_folder():
    # Before the first import, use the app's default folder (%APPDATA%\ValorantPorting\Assets).
    folder = state.assets_root or os.path.join(os.getenv("APPDATA") or "", "ValorantPorting", "Assets")
    return folder if os.path.isdir(folder) else ""


class VP_OT_open_assets(Operator):
    bl_idname = "valorant_porting.open_assets"
    bl_label = "Open Assets Folder"
    bl_description = "Open the folder the app exports meshes and textures to"

    @classmethod
    def poll(cls, context):
        return bool(_assets_folder())

    def execute(self, context):
        bpy.ops.wm.path_open(filepath=_assets_folder())
        return {"FINISHED"}


# ---------------------------------------------------------------------- panels
class VP_PT_main(Panel):
    bl_idname = "VP_PT_main"
    bl_label = "Valorant Porting"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Valorant"

    def draw(self, context):
        layout = self.layout
        srv = server.instance

        box = layout.box()
        row = box.row()
        if srv.running:
            row.label(text=f"Listening on port {srv.port}", icon=_icon("CHECKMARK"))
        elif srv.error:
            row.alert = True
            row.label(text=srv.error, icon=_icon("ERROR"))
        else:
            row.label(text="Server stopped", icon=_icon("CANCEL"))

        row = box.row(align=True)
        if srv.running:
            row.operator("valorant_porting.stop_server", text="Stop", icon=_icon("PAUSE"))
            row.operator("valorant_porting.test_connection", text="Test", icon=_icon("FILE_REFRESH"))
        else:
            row.operator("valorant_porting.start_server", text="Start", icon=_icon("PLAY"))

        if state.busy:
            if hasattr(layout, "progress"):
                box.progress(factor=state.progress, type="BAR", text=state.text)
            else:
                box.label(text=f"{state.text} ({int(state.progress * 100)}%)", icon=_icon("TIME"))

        last = state.last
        box = layout.box()
        if last is None:
            box.label(text="Waiting for an asset...", icon=_icon("IMPORT"))
            box.label(text="Pick one in the app and press Send to Blender.")
        else:
            icon = {"OK": "CHECKMARK", "WARN": "ERROR", "ERROR": "CANCEL"}.get(last.status, "INFO")
            box.label(text=last.name, icon=_icon(icon))
            col = box.column(align=True)
            col.label(text=f"{last.meshes} mesh(es), {last.materials_built + last.materials_reused} material(s)")
            col.label(text=f"{last.textures_loaded} texture(s) loaded in {last.seconds:.1f}s")
            if last.missing_textures:
                col.alert = True
                col.label(text=f"{len(last.missing_textures)} missing texture(s)", icon=_icon("ERROR"))
            if last.errors:
                col.alert = True
                col.label(text=f"{len(last.errors)} error(s) - see Log", icon=_icon("ERROR"))
            row = box.row(align=True)
            op = row.operator("valorant_porting.select_import", text="Select", icon=_icon("RESTRICT_SELECT_OFF"))
            op.collection, op.frame = last.collection, False
            op = row.operator("valorant_porting.select_import", text="Frame", icon=_icon("VIEWZOOM"))
            op.collection, op.frame = last.collection, True

        armature = context.active_object
        if armature is not None and armature.type == "ARMATURE" and armature.get("vp_tasty_rig_applied"):
            if armature.data.get("is_tasty"):
                from .valorant_rig.tasty_op import TASTY_PT_RigSettings
                TASTY_PT_RigSettings.draw(self, context)
            elif "vp_ik_fk" in armature:
                layout.prop(armature, '["vp_ik_fk"]', text="FK / IK", slider=True)
            box = layout.box()
            if armature.get("vp_tasty_revision") == 2:
                box.label(text="Tasty Rig v2", icon='ARMATURE_DATA')
            for group in armature.data.collections_all:
                box.prop(group, "is_visible", text=group.name, toggle=True)
            box.prop(context.space_data.overlay, "show_relationship_lines", text="Relationship Lines")


class VP_PT_options(Panel):
    bl_idname = "VP_PT_options"
    bl_label = "Import Options"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Valorant"
    bl_parent_id = "VP_PT_main"

    def draw(self, context):
        layout = self.layout
        layout.use_property_split = True
        layout.use_property_decorate = False
        s = context.scene.valorant_porting

        col = layout.column(heading="Materials")
        col.prop(s, "import_textures")
        col.prop(s, "build_materials")
        sub = col.column()
        sub.active = s.build_materials
        sub.prop(s, "rebuild_materials")

        layout.separator()
        layout.prop(s, "collection_mode")
        layout.prop(s, "reorient_mode")
        layout.prop(s, "bone_display")
        layout.prop(s, "bones_in_front")

        layout.separator()
        col = layout.column(heading="After Import")
        col.prop(s, "select_imported")


class VP_PT_history(Panel):
    bl_idname = "VP_PT_history"
    bl_label = "History"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Valorant"
    bl_parent_id = "VP_PT_main"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        layout = self.layout
        history = context.window_manager.vp_history
        if not len(history):
            layout.label(text="No imports yet")
            return
        for item in history:
            row = layout.row(align=True)
            icon = {"OK": "CHECKMARK", "WARN": "ERROR", "ERROR": "CANCEL"}.get(item.status, "INFO")
            row.label(text=f"{item.stamp}  {item.name}", icon=_icon(icon))
            if item.collection and bpy.data.collections.get(item.collection):
                op = row.operator("valorant_porting.select_import", text="", icon=_icon("RESTRICT_SELECT_OFF"))
                op.collection, op.frame = item.collection, False
        layout.operator("valorant_porting.clear_history", icon=_icon("TRASH"))


class VP_PT_tools(Panel):
    bl_idname = "VP_PT_tools"
    bl_label = "Tools"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Valorant"
    bl_parent_id = "VP_PT_main"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        layout = self.layout
        layout.operator("valorant_porting.cleanup_unused", icon=_icon("ORPHAN_DATA"))
        layout.operator("valorant_porting.open_assets", icon=_icon("FILE_FOLDER"))
        layout.operator("valorant_porting.restart_server", icon=_icon("FILE_REFRESH"))


class VP_PT_log(Panel):
    bl_idname = "VP_PT_log"
    bl_label = "Log"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Valorant"
    bl_parent_id = "VP_PT_main"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        layout = self.layout
        lines = list(Log.lines)[-10:]
        if not lines:
            layout.label(text="Nothing logged yet")
        col = layout.column(align=True)
        for level, text in lines:
            row = col.row()
            row.alert = level == "ERROR"
            row.label(text=text)
        layout.operator("valorant_porting.copy_log", icon=_icon("COPYDOWN"))


classes = (
    VP_Settings,
    VP_HistoryItem,
    VP_Preferences,
    VP_OT_start_server,
    VP_OT_stop_server,
    VP_OT_restart_server,
    VP_OT_test_connection,
    VP_OT_select_import,
    VP_OT_clear_history,
    VP_OT_cleanup_unused,
    VP_OT_copy_log,
    VP_OT_open_assets,
    VP_PT_main,
    VP_PT_options,
    VP_PT_history,
    VP_PT_tools,
    VP_PT_log,
)


def register():
    for cls in classes:
        bpy.utils.register_class(cls)
    bpy.types.Scene.valorant_porting = PointerProperty(type=VP_Settings)
    bpy.types.WindowManager.vp_history = CollectionProperty(type=VP_HistoryItem)


def unregister():
    del bpy.types.WindowManager.vp_history
    del bpy.types.Scene.valorant_porting
    for cls in reversed(classes):
        bpy.utils.unregister_class(cls)
