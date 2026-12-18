"""Temporary background receiver for WorkspaceChecks --multi-blender."""
from pathlib import Path
import queue
import sys
import time

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "addon"))
from valorant_porting import server

receiver = server.instance
receiver.version = "test"
receiver.blender_version = bpy.app.version_string
assert receiver.start(port=int(sys.argv[-1]))
try:
    end = time.monotonic() + 45
    while time.monotonic() < end:
        try:
            payload = receiver.messages.get(timeout=.25)
        except queue.Empty:
            continue
        assert payload["Data"]["Type"] == "VPTest"
        receiver.report(payload["JobId"], "Completed", 1, receiver.session)
        time.sleep(2)
        break
finally:
    receiver.stop()
