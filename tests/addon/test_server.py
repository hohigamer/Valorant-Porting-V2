"""Network regression tests; run with python -m unittest discover -s tests/addon -p "test_*.py"."""
import hashlib
import importlib
import json
from pathlib import Path
import socket
import sys
import types
import unittest

# Load the pure Python receiver without importing Blender's bpy-dependent package.
package = types.ModuleType("vp_test_addon")
package.__path__ = [str(Path(__file__).resolve().parents[2] / "addon" / "valorant_porting")]
sys.modules[package.__name__] = package
ImportServer = importlib.import_module("vp_test_addon.server").ImportServer


class ServerTests(unittest.TestCase):
    def setUp(self):
        self.server = ImportServer()
        self.assertTrue(self.server.start(port=0))
        self.client = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.client.settimeout(2)
        self.client.connect(self.server._sock.getsockname())
        self.raw = json.dumps({"Data": {"Name": "Jett é"}, "AssetsRoot": "C:/Assets"},
                              ensure_ascii=False).encode("utf-8")

    def tearDown(self):
        self.client.close()
        self.server.stop()

    def send(self, raw, expected=None):
        # Split inside a multi-byte UTF-8 character.
        split = raw.find(b"\xc3") + 1 if b"\xc3" in raw else 1
        self.client.send(raw[:split])
        self.client.send(raw[split:])
        digest = hashlib.sha256(raw if expected is None else expected).hexdigest().encode("ascii")
        self.client.send(b"MessageFinished:" + digest)
        return self.client.recv(4096), digest

    def test_job_status_and_replay(self):
        job = "e" * 32
        payload = dict(json.loads(self.raw), JobId=job)
        raw = json.dumps(payload).encode()
        self.client.send(b"\0VP1:info")
        info = json.loads(self.client.recv(4096))
        self.assertEqual(info["protocol"], 1)
        self.assertEqual(info["tasty_revision"], 2)
        self.assertTrue(self.send(raw)[0].startswith(b"Received:"))
        def query():
            self.client.send(b"\0VP1:" + job.encode())
            return json.loads(self.client.recv(4096))
        self.assertEqual(query()["stage"], "Queued")
        self.server.report(job, "Importing", .25, "Loading")
        self.assertEqual(query()["progress"], .25)
        self.server.report(job, "Completed", 1, "Done")
        self.assertEqual(query()["stage"], "Completed")
        self.assertEqual(self.send(raw)[0], b"Rejected")
        self.assertEqual(self.server.messages.qsize(), 1)

    def test_malformed_job_rejected(self):
        self.assertEqual(self.send(json.dumps(dict(json.loads(self.raw), JobId=[])).encode())[0], b"Rejected")

    def test_receipt_and_utf8(self):
        response, digest = self.send(self.raw)
        self.assertEqual(response, b"Received:" + digest)
        self.assertEqual(self.server.messages.get(timeout=1)["Data"]["Name"], "Jett é")

    def test_spray_import_payload_preserves_texture_path(self):
        payload = {
            "Data": {"Name": "Spray á", "Type": "Spray", "SprayPath": "ShooterGame/Content/Sprays/full.png"},
            "Settings": {"RigType": 1},
            "AssetsRoot": "C:/Users/Test/AppData/Roaming/ValorantPorting/Assets",
        }
        raw = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        response, digest = self.send(raw)
        self.assertEqual(response, b"Received:" + digest)
        delivered = self.server.messages.get(timeout=1)
        self.assertEqual(delivered["Data"]["Type"], "Spray")
        self.assertEqual(delivered["Data"]["SprayPath"], "ShooterGame/Content/Sprays/full.png")

    def test_missing_chunk_rejected_then_next_message_accepted(self):
        self.assertEqual(self.send(self.raw[:-3], expected=self.raw)[0], b"Rejected")
        self.assertTrue(self.server.messages.empty())
        self.assertTrue(self.send(self.raw)[0].startswith(b"Received:"))

    def test_invalid_payloads_rejected(self):
        for raw in (b"{", b'{"Data":[],"AssetsRoot":"x"}', b'\xff'):
            self.assertEqual(self.send(raw)[0], b"Rejected")
        self.assertTrue(self.server.messages.empty())

    def test_ping_and_restart(self):
        self.client.send(b"Ping")
        self.assertEqual(self.client.recv(4096), b"Ping")
        self.server.stop()
        self.assertFalse(self.server.running)
        self.assertTrue(self.server.start(port=0))
        self.assertTrue(self.server.running)

    def test_finish_without_message_is_rejected(self):
        self.client.send(b"MessageFinished:" + b"0" * 64)
        self.assertEqual(self.client.recv(4096), b"Rejected")
        self.assertTrue(self.server.messages.empty())


if __name__ == "__main__":
    unittest.main()
