"""
Headless Blender Background Daemon for Unity Blender MCP.

Launched silently by Unity Editor (or standalone CLI):
  blender --background --factory-startup --python blender_daemon.py -- \
      --host 127.0.0.1 --port 18501 --workspace <dir> --parent-pid <pid>

Architecture:
- A ThreadingHTTPServer runs on a background thread accepting HTTP JSON requests.
- Every Blender (bpy) operation is queued and executed strictly on Blender's
  main thread to preserve bpy thread safety.
- Optional parent PID watchdog ensures clean exit if Unity Editor closes unexpectedly.
"""

from __future__ import annotations

import argparse
import contextlib
import hashlib
import io
import json
import math
import os
import queue
import sys
import threading
import time
import traceback
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Any, Callable, Dict, Optional

# Ensure sibling modules in Python~ are importable inside Blender's embedded Python
SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
if SCRIPT_DIR not in sys.path:
    sys.path.insert(0, SCRIPT_DIR)

import blender_helpers as helpers  # noqa: E402


def _is_process_alive(pid: int) -> bool:
    if pid <= 0:
        return True
    if os.name == "nt":
        try:
            import ctypes
            PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
            STILL_ACTIVE = 259
            handle = ctypes.windll.kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, int(pid))
            if not handle:
                return False
            try:
                exit_code = ctypes.c_ulong()
                if ctypes.windll.kernel32.GetExitCodeProcess(handle, ctypes.byref(exit_code)):
                    return exit_code.value == STILL_ACTIVE
                return False
            finally:
                ctypes.windll.kernel32.CloseHandle(handle)
        except Exception:
            return True
    else:
        try:
            os.kill(pid, 0)
            return True
        except OSError:
            return False


def _compute_scripts_hash() -> str:
    h = hashlib.sha256()
    for fname in ("blender_daemon.py", "blender_helpers.py"):
        fpath = os.path.join(SCRIPT_DIR, fname)
        if os.path.isfile(fpath):
            with open(fpath, "rb") as f:
                h.update(f.read())
    return h.hexdigest()[:16]


class _ReusableThreadingHTTPServer(ThreadingHTTPServer):
    allow_reuse_address = True


class _Task:
    __slots__ = ("method", "params", "event", "result", "error")

    def __init__(self, method: str, params: Dict[str, Any]):
        self.method = method
        self.params = params
        self.event = threading.Event()
        self.result: Any = None
        self.error: Optional[str] = None


class BlenderDaemon:
    def __init__(self, host: str, port: int, workspace: str, parent_pid: int = 0):
        self.host = host
        self.port = port
        self.workspace = os.path.abspath(workspace)
        self.parent_pid = parent_pid
        os.makedirs(self.workspace, exist_ok=True)

        self._queue: "queue.Queue[_Task]" = queue.Queue()
        self._stop_event = threading.Event()
        self._server: Optional[ThreadingHTTPServer] = None
        self._start_time = time.time()
        self._script_hash = _compute_scripts_hash()
        self._last_blend_path = os.path.join(self.workspace, "active_session.blend")

        # Initialize clean metric scene once on startup
        try:
            helpers.clear_scene(keep_camera_and_light=False)
        except Exception:
            pass

    def _dispatch_on_main_thread(self, method: str, params: Dict[str, Any]) -> Any:
        import bpy  # type: ignore
        import bmesh  # type: ignore
        import mathutils  # type: ignore

        if method == "ping":
            return {
                "ok": True,
                "blender_version": ".".join(str(x) for x in bpy.app.version),
                "script_hash": self._script_hash,
                "pid": os.getpid(),
                "uptime_sec": round(time.time() - self._start_time, 2),
                "workspace": self.workspace,
                "active_blend_path": self._last_blend_path,
            }

        if method == "shutdown":
            self._stop_event.set()
            return {"shutting_down": True}

        if method == "reset_scene":
            return helpers.clear_scene(
                keep_camera_and_light=bool(params.get("keep_camera_and_light", False))
            )

        if method == "open_blend":
            filepath = params.get("filepath")
            if not filepath or not os.path.isfile(filepath):
                raise FileNotFoundError(f".blend file not found: {filepath}")
            bpy.ops.wm.open_mainfile(filepath=filepath)
            self._last_blend_path = filepath
            return {"opened": filepath, "scene": helpers.get_scene_info()}

        if method == "save_blend":
            filepath = params.get("filepath") or self._last_blend_path
            os.makedirs(os.path.dirname(os.path.abspath(filepath)), exist_ok=True)
            bpy.ops.wm.save_as_mainfile(filepath=filepath)
            self._last_blend_path = filepath
            return {"saved": filepath}

        if method == "get_scene_info":
            return helpers.get_scene_info()

        if method == "execute_python":
            code = params.get("code", "")
            if not isinstance(code, str) or not code.strip():
                raise ValueError("Missing non-empty 'code' string.")

            stdout_buf = io.StringIO()
            stderr_buf = io.StringIO()
            exec_globals: Dict[str, Any] = {
                "__name__": "__ubm_script__",
                "bpy": bpy,
                "bmesh": bmesh,
                "mathutils": mathutils,
                "math": math,
                "os": os,
                "json": json,
                "helpers": helpers,
                "result": None,
            }
            with contextlib.redirect_stdout(stdout_buf), contextlib.redirect_stderr(stderr_buf):
                exec(compile(code, "<unity_blender_mcp>", "exec"), exec_globals)

            raw_result = exec_globals.get("result")
            try:
                json.dumps(raw_result)
                safe_result = raw_result
            except TypeError:
                safe_result = repr(raw_result)

            # Auto-save working snapshot so GUI preview always has the latest model
            try:
                bpy.ops.wm.save_as_mainfile(filepath=self._last_blend_path, copy=True)
            except Exception:
                pass

            return {
                "result": safe_result,
                "stdout": stdout_buf.getvalue(),
                "stderr": stderr_buf.getvalue(),
                "object_count": len(bpy.data.objects),
                "active_blend_path": self._last_blend_path,
            }

        if method == "create_primitive":
            res = helpers.create_primitive(
                primitive_type=params.get("primitive_type", "cube"),
                name=params.get("name"),
                location=params.get("location"),
                rotation_deg=params.get("rotation_deg"),
                scale=params.get("scale"),
                size=float(params.get("size", 1.0)),
                segments=int(params.get("segments", 32)),
                smooth_shading=bool(params.get("smooth_shading", True)),
                auto_uv=bool(params.get("auto_uv", True)),
                modifiers=params.get("modifiers"),
            )
            try:
                bpy.ops.wm.save_as_mainfile(filepath=self._last_blend_path, copy=True)
            except Exception:
                pass
            return res

        if method == "create_material":
            res = helpers.create_pbr_material(
                name=str(params.get("name", "UBM_Material")),
                base_color=params.get("base_color"),
                metallic=float(params.get("metallic", 0.0)),
                roughness=float(params.get("roughness", 0.5)),
                emission_color=params.get("emission_color"),
                emission_strength=float(params.get("emission_strength", 0.0)),
                alpha=float(params.get("alpha", 1.0)),
                render_mode=str(params.get("render_mode", "Opaque")),
                double_sided=bool(params.get("double_sided", False)),
                textures=params.get("textures"),
                assign_to=params.get("assign_to"),
            )
            try:
                bpy.ops.wm.save_as_mainfile(filepath=self._last_blend_path, copy=True)
            except Exception:
                pass
            return res

        if method == "bake_textures":
            out_dir = params.get("output_dir") or os.path.join(self.workspace, "BakedTextures")
            return helpers.bake_pbr_textures(
                object_name=str(params["object_name"]),
                output_dir=out_dir,
                resolution=int(params.get("resolution", 1024)),
                maps=params.get("maps"),
                margin=int(params.get("margin", 8)),
            )

        if method == "create_animation_action":
            res = helpers.create_animation_action(
                object_name=str(params["object_name"]),
                action_name=str(params["action_name"]),
                keyframes=list(params.get("keyframes", [])),
                fps=int(params.get("fps", 30)),
            )
            try:
                bpy.ops.wm.save_as_mainfile(filepath=self._last_blend_path, copy=True)
            except Exception:
                pass
            return res

        if method == "render_preview":
            # If the live scene is empty (e.g. right after a daemon restart), automatically
            # recover the last saved working session snapshot if available on disk.
            has_meshes = any(o.type == "MESH" and o.data and len(o.data.vertices) > 0 for o in bpy.data.objects)
            if not has_meshes and os.path.isfile(self._last_blend_path):
                try:
                    bpy.ops.wm.open_mainfile(filepath=self._last_blend_path)
                except Exception:
                    pass
            out_path = params.get("output_path") or os.path.join(self.workspace, "preview.png")
            return helpers.render_preview(
                output_path=out_path,
                width=int(params.get("width", 768)),
                height=int(params.get("height", 768)),
                samples=int(params.get("samples", 24)),
                camera_distance_factor=float(params.get("camera_distance_factor", 2.4)),
                elevation_deg=float(params.get("elevation_deg", 25.0)),
                azimuth_deg=float(params.get("azimuth_deg", 40.0)),
            )

        if method == "export_for_unity":
            fbx_path = str(params["fbx_path"])
            textures_dir = str(params["textures_dir"])
            blend_backup = params.get("blend_backup_path") or self._last_blend_path
            return helpers.export_for_unity(
                fbx_path=fbx_path,
                textures_dir=textures_dir,
                blend_backup_path=blend_backup,
                object_names=params.get("object_names"),
                apply_transforms=bool(params.get("apply_transforms", True)),
                auto_uv_missing=bool(params.get("auto_uv_missing", True)),
                bake_procedural_materials=bool(params.get("bake_procedural_materials", True)),
                bake_resolution=int(params.get("bake_resolution", 1024)),
                export_animations=bool(params.get("export_animations", True)),
                target_max_triangles=int(params.get("target_max_triangles", 0)),
            )

        raise ValueError(f"Unknown RPC method: {method}")

    def submit(self, method: str, params: Dict[str, Any], timeout: float = 300.0) -> Dict[str, Any]:
        task = _Task(method, params)
        self._queue.put(task)
        wait_timeout = None if (timeout is None or timeout <= 0) else float(timeout)
        if not task.event.wait(timeout=wait_timeout):
            return {"ok": False, "error": f"Blender operation '{method}' timed out after {timeout}s"}
        if task.error is not None:
            return {"ok": False, "error": task.error}
        return {"ok": True, "result": task.result}

    def run_forever(self) -> None:
        daemon = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, format: str, *args: Any) -> None:
                # Keep stdout clean for structured logs
                pass

            def _send_json(self, status: int, payload: Dict[str, Any]) -> None:
                body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
                self.send_response(status)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def do_GET(self) -> None:
                if self.path == "/health":
                    res = daemon.submit("ping", {}, timeout=10.0)
                    self._send_json(200 if res.get("ok") else 500, res)
                    return
                self._send_json(404, {"ok": False, "error": "Not found"})

            def do_POST(self) -> None:
                if self.path != "/rpc":
                    self._send_json(404, {"ok": False, "error": "Not found"})
                    return
                try:
                    length = int(self.headers.get("Content-Length", "0"))
                    raw = self.rfile.read(length).decode("utf-8")
                    req = json.loads(raw) if raw else {}
                    method = str(req.get("method", ""))
                    params = req.get("params") or {}
                    timeout = float(req.get("timeout", 300.0))
                    res = daemon.submit(method, params, timeout=timeout)
                    self._send_json(200 if res.get("ok") else 500, res)
                except Exception as exc:
                    self._send_json(400, {"ok": False, "error": f"Bad request: {exc}"})

        self._server = _ReusableThreadingHTTPServer((self.host, self.port), Handler)
        server_thread = threading.Thread(target=self._server.serve_forever, daemon=True)
        server_thread.start()

        print(f"[UnityBlenderMcp] Headless Blender daemon listening on http://{self.host}:{self.port} (pid={os.getpid()})", flush=True)

        last_parent_check = time.time()
        try:
            while not self._stop_event.is_set():
                try:
                    task = self._queue.get(timeout=0.25)
                except queue.Empty:
                    if self.parent_pid > 0 and (time.time() - last_parent_check) >= 2.5:
                        last_parent_check = time.time()
                        if not _is_process_alive(self.parent_pid):
                            print(f"[UnityBlenderMcp] Parent PID {self.parent_pid} exited. Shutting down headless Blender daemon.", flush=True)
                            self._stop_event.set()
                    continue

                try:
                    task.result = self._dispatch_on_main_thread(task.method, task.params)
                except Exception as exc:
                    task.error = f"{exc}\n{traceback.format_exc()}"
                finally:
                    task.event.set()
        finally:
            if self._server:
                self._server.shutdown()
                self._server.server_close()
            print("[UnityBlenderMcp] Headless Blender daemon stopped.", flush=True)


def _parse_args(argv: list[str]) -> argparse.Namespace:
    # Blender passes script arguments after "--"
    if "--" in argv:
        argv = argv[argv.index("--") + 1:]
    else:
        argv = argv[1:]
    parser = argparse.ArgumentParser(description="Unity Blender MCP Headless Daemon")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=18501)
    parser.add_argument("--workspace", default=os.path.join(os.getcwd(), "Temp", "UnityBlenderMcp"))
    parser.add_argument("--parent-pid", type=int, default=0)
    return parser.parse_args(argv)


def main() -> None:
    args = _parse_args(sys.argv)
    daemon = BlenderDaemon(
        host=args.host,
        port=args.port,
        workspace=args.workspace,
        parent_pid=args.parent_pid,
    )
    daemon.run_forever()


if __name__ == "__main__":
    main()
