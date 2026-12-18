"""Run with Blender --background --factory-startup --python-exit-code 1 --python tests/blender/blender_smoke.py."""
import hashlib
import socket
import json
import sys
import tempfile
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
import valorant_porting as addon

addon.ui.register()
server = addon.server.instance
assert server.start(port=0)
client = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
client.connect(server._sock.getsockname())
client.settimeout(2)
try:
    with tempfile.TemporaryDirectory() as folder:
        image = bpy.data.images.new("VP fixture", width=4, height=4)
        image.filepath_raw = str(Path(folder, "sample.png"))
        image.file_format = "PNG"
        image.save()
        bpy.data.images.remove(image)
        if "--" in sys.argv:
            import shutil
            shutil.copyfile(sys.argv[sys.argv.index("--") + 1], Path(folder, "sample.png"))

        def submit(index, path):
            job = f"{index:032x}"
            payload = {"JobId": job, "Data": {"Type": "Spray", "Name": "Workspace test", "SprayPath": path},
                       "AssetsRoot": folder, "Settings": {"RefreshLinked": index < 3, "LinkKey": "test"}}
            raw = json.dumps(payload).encode()
            digest = hashlib.sha256(raw).hexdigest().encode()
            client.send(raw)
            client.send(b"MessageFinished:" + digest)
            assert client.recv(4096) == b"Received:" + digest
            for _ in range(30):
                addon._tick()
                client.send(b"\0VP1:" + job.encode())
                status = json.loads(client.recv(4096))
                if status["stage"] in ("Completed", "Failed"):
                    return status
            raise AssertionError("Import never finished")

        first = submit(1, "sample.png")
        assert first["stage"] == "Completed", first
        obj = bpy.data.collections["Workspace test"].objects[0]
        material = obj.active_material
        shader = next(node for node in material.node_tree.nodes if node.type == "BSDF_PRINCIPLED")
        link = shader.inputs["Alpha"].links[0]
        assert link.from_socket.name == "Alpha"
        if bpy.app.version >= (4, 2, 0):
            assert material.surface_render_method == "BLENDED"
        else:
            assert material.blend_method == "BLEND"
        if "--" in sys.argv:
            alpha = link.from_node.image.pixels[:][3::4]
            assert min(alpha) == 0 and max(alpha) == 1 and any(0 < a < 1 for a in alpha)
            print("PASS Blender spray transparency including soft edges")
        obj.location.x = 42
        assert addon.importer._watches
        image = bpy.data.images.new("replacement", width=8, height=4)
        image.filepath_raw = str(Path(folder, "sample.png"))
        image.file_format = "PNG"
        image.save()
        bpy.data.images.remove(image)
        import os
        os.utime(Path(folder, "sample.png"), (1000000000, 1000000000))
        addon.importer.refresh_links()
        linked = next(addon.importer._linked_images(bpy.data.collections["Workspace test"]))
        assert linked.image.size[0] == 8
        second = submit(2, "sample.png")
        assert second["stage"] == "Completed", second
        assert obj.location.x == 42 and len(bpy.data.collections["Workspace test"].objects) == 1
        failed = submit(3, "missing.png")
        assert failed["stage"] == "Failed" and "missing.png" in failed["detail"], failed
        for index, escape in enumerate(("../sample.png", "C:/Windows/win.ini", "/Game/../../x.png"), 4):
            rejected = submit(index, escape)
            assert rejected["stage"] == "Failed" and "inside AssetsRoot" in rejected["detail"], rejected
        assert addon.importer.resolve_asset_path("/Game/A/B.png") == "ShooterGame/Content/A/B.png"
        print("Workspace Blender smoke checks passed")
finally:
    client.close()
    server.stop()
    addon.ui.unregister()
