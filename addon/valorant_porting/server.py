"""UDP receiver for the Valorant Porting desktop app.

Pure Python on purpose (no bpy): it only parses messages and hands them to a
queue, which the main-thread timer in __init__.py drains.

Wire protocol (must match app/.../Services/Export/BlenderService.cs, see docs/developer/protocol.md):
  * the client sends the JSON payload in UDP datagrams of <= 4096 bytes
  * followed by "MessageFinished:<sha256>"; valid messages receive "Received:<sha256>"
  * legacy messages ending with "MessageFinished" are accepted without a receipt
  * a datagram containing exactly "Ping" is answered with "Ping"
"""
import atexit
import hashlib
import json
import os
from pathlib import Path
import queue
import socket
import threading
import time
import uuid

from .utils import Log

PING = "Ping"
FINISHED = "MessageFinished"
PING_BYTES = PING.encode("ascii")
FINISHED_BYTES = FINISHED.encode("ascii")
STALE_SECONDS = 10.0
MAX_MESSAGE_BYTES = 256 * 1024 * 1024


class ImportServer:
    def __init__(self):
        self.host = "127.0.0.1"
        self.port = 24283
        self.messages = queue.Queue()
        self.error = ""
        self.received = 0
        self.version = "unknown"
        self.blender_version = ""
        self.session = ""
        self._registration = None
        self._lock = threading.Lock()
        self._jobs = {}
        self.last_message_time = 0.0
        self._sock = None
        self._thread = None
        self._stop = threading.Event()

    # ------------------------------------------------------------------ state
    @property
    def running(self):
        return self._thread is not None and self._thread.is_alive() and not self._stop.is_set()

    # -------------------------------------------------------------- lifecycle
    def start(self, host="127.0.0.1", port=24283):
        if self.running:
            return True

        self.host, self.port, self.error = host, int(port), ""
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            # the client sends its chunks back to back: a larger buffer avoids dropped datagrams
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 4 * 1024 * 1024)
        except OSError:
            pass
        try:
            try:
                sock.bind((self.host, self.port))
            except OSError:
                # A second window or another version can already own the preferred port.
                sock.bind((self.host, 0))
            self.port = sock.getsockname()[1]
        except OSError as exc:
            sock.close()
            self.error = f"Port {self.port} unavailable ({exc.strerror or exc})"
            Log.error(self.error)
            return False

        self.session = uuid.uuid4().hex
        sock.settimeout(0.5)
        self._sock = sock
        self._stop.clear()
        self._thread = threading.Thread(target=self._run, name="ValorantPortingServer", daemon=True)
        self._thread.start()
        if self.blender_version and os.getenv("APPDATA"):
            directory = Path(os.environ["APPDATA"]) / "ValorantPorting" / "BlenderSessions"
            registration = directory / f"{os.getpid()}.json"
            try:
                directory.mkdir(parents=True, exist_ok=True)
                temp = registration.with_suffix(".tmp")
                temp.write_text(json.dumps(dict(port=self.port, session=self.session)), encoding="utf8")
                temp.replace(registration)
                self._registration = registration
            except OSError as exc:
                Log.warning(f"Could not publish Blender port: {exc}")
        Log.information(f"Server listening on {self.host}:{self.port}")
        return True

    def stop(self):
        if self._thread is None and self._sock is None:
            return
        self._stop.set()
        if self._registration:
            try:
                self._registration.unlink(missing_ok=True)
            except OSError:
                pass
            self._registration = None
        sock, thread = self._sock, self._thread
        self._sock = None
        if sock is not None:
            try:
                sock.close()
            except OSError:
                pass
        if thread is not None and thread is not threading.current_thread():
            thread.join(timeout=2.0)
        self._thread = None
        Log.information("Server stopped")

    # ------------------------------------------------------------------- loop
    def _run(self):
        sock = self._sock
        buffers = {}  # sender address -> [chunks, byte_count, last_update]

        while not self._stop.is_set():
            try:
                data, addr = sock.recvfrom(65535)
            except socket.timeout:
                self._drop_stale(buffers)
                continue
            except OSError:
                # closed by stop(), or a transient error (e.g. WSAECONNRESET on Windows)
                if self._stop.is_set():
                    break
                time.sleep(0.05)
                continue

            if data.startswith(b"\x00VP1:"):
                key = data[5:].decode("ascii", "replace")
                with self._lock:
                    reply = (dict(version=self.version, protocol=1, tasty_revision=2, animation_revision=1, prop_revision=1,
                                  pid=os.getpid(), blender=self.blender_version, session=self.session) if key == "info"
                             else self._jobs.get(key, dict(stage="Unknown")))
                try:
                    sock.sendto(json.dumps(reply).encode(), addr)
                except OSError:
                    pass
                continue

            if data == PING_BYTES:
                try:
                    sock.sendto(PING.encode("ascii"), addr)
                except OSError:
                    pass
                continue

            verified = data.startswith(FINISHED_BYTES + b":")
            if data == FINISHED_BYTES or verified:
                entry = buffers.pop(addr, None)
                if entry:
                    raw = b"".join(entry[0])
                    digest = hashlib.sha256(raw).hexdigest().encode("ascii")
                    valid = not verified or data == FINISHED_BYTES + b":" + digest
                    try:
                        delivered = valid and self._deliver(raw.decode("utf-8"))
                    except UnicodeDecodeError:
                        delivered = False
                    if verified:
                        try:
                            sock.sendto(b"Received:" + digest if delivered else b"Rejected", addr)
                        except OSError:
                            pass
                elif verified:
                    try:
                        sock.sendto(b"Rejected", addr)
                    except OSError:
                        pass
                continue

            entry = buffers.setdefault(addr, [[], 0, time.time()])
            entry[0].append(data)
            entry[1] += len(data)
            entry[2] = time.time()
            if entry[1] > MAX_MESSAGE_BYTES:
                Log.error("Incoming message too large - discarded")
                buffers.pop(addr, None)

    def report(self, job, stage, progress=0, detail=""):
        with self._lock:
            if job in self._jobs:
                self._jobs[job] = dict(stage=stage, progress=progress, detail=str(detail)[:400])

    def _drop_stale(self, buffers):
        now = time.time()
        for addr in [a for a, e in buffers.items() if now - e[2] > STALE_SECONDS]:
            Log.warning("Discarded an incomplete message (client stopped sending)")
            buffers.pop(addr, None)

    def _deliver(self, text):
        try:
            payload = json.loads(text)
        except json.JSONDecodeError as exc:
            Log.error(f"Received invalid JSON: {exc}")
            return False

        if not isinstance(payload, dict) or not isinstance(payload.get("Data"), dict) or not isinstance(payload.get("AssetsRoot"), str):
            Log.error("Received a message that is not a Valorant Porting export")
            return False

        # Reject a queued transfer if this port was reassigned after discovery.
        if payload.get("TargetSession") not in (None, self.session):
            return False
        job = payload.get("JobId")
        if job is not None:
            if not isinstance(job, str) or len(job) != 32 or any(c not in "0123456789abcdef" for c in job):
                return False
            with self._lock:
                if job in self._jobs:
                    return False
                if len(self._jobs) >= 256:
                    done = next((k for k, v in self._jobs.items() if v["stage"] in {"Completed", "Failed"}), None)
                    if not done:
                        return False
                    del self._jobs[done]
                self._jobs[job] = dict(stage="Queued", progress=0)
        self.received += 1
        self.last_message_time = time.time()
        self.messages.put(payload)
        return True


# one shared instance used by the whole addon
instance = ImportServer()
atexit.register(instance.stop)
