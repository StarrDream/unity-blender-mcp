"""
Automated unit & integration tests for Unity Blender MCP Python bridge and daemon.
Runs with Python standard library unittest (zero external packages).
"""

from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

ROOT_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
PYTHON_DIR = os.path.join(ROOT_DIR, "Python~")
if PYTHON_DIR not in sys.path:
    sys.path.insert(0, PYTHON_DIR)

import mcp_server  # noqa: E402
import blender_daemon  # noqa: E402
import blender_helpers  # noqa: E402


class _MockUnityMcpServer:
    def __init__(self, project_name: str, render_pipeline: str = "URP (Universal Render Pipeline)"):
        self.project_name = project_name
        self.render_pipeline = render_pipeline
        self.received_calls = []

        parent = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, format, *args):
                pass

            def _send(self, code: int, payload: dict):
                body = json.dumps(payload).encode("utf-8")
                self.send_response(code)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def do_GET(self):
                if self.path == "/health":
                    self._send(200, {
                        "ok": True,
                        "projectName": parent.project_name,
                        "unityVersion": "6000.0.23f1",
                        "renderPipeline": parent.render_pipeline,
                        "blenderRunning": True,
                    })
                    return
                self._send(404, {"error": "not found"})

            def do_POST(self):
                length = int(self.headers.get("Content-Length", "0"))
                req = json.loads(self.rfile.read(length).decode("utf-8"))
                method = req.get("method")
                req_id = req.get("id")
                params = req.get("params") or {}

                if method == "tools/list":
                    self._send(200, {
                        "jsonrpc": "2.0",
                        "id": req_id,
                        "result": {
                            "tools": [
                                {
                                    "name": "export_to_unity",
                                    "description": "Export Blender model to Unity",
                                    "inputSchema": {"type": "object", "properties": {}},
                                },
                                {
                                    "name": "blender_execute_python",
                                    "description": "Execute bpy code",
                                    "inputSchema": {"type": "object", "properties": {}},
                                },
                            ]
                        },
                    })
                    return

                if method == "tools/call":
                    parent.received_calls.append(params)
                    self._send(200, {
                        "jsonrpc": "2.0",
                        "id": req_id,
                        "result": {
                            "content": [{
                                "type": "text",
                                "text": json.dumps({
                                    "project": parent.project_name,
                                    "tool": params.get("name"),
                                    "arguments": params.get("arguments"),
                                    "fbx_asset_path": "Assets/GeneratedModels/Sword/Sword.fbx",
                                }),
                            }],
                            "isError": False,
                        },
                    })
                    return

                self._send(400, {"error": "unsupported"})

        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.port = self.httpd.server_address[1]
        self.thread = threading.Thread(target=self.httpd.serve_forever, daemon=True)
        self.thread.start()

    def close(self):
        self.httpd.shutdown()
        self.httpd.server_close()


class TestMcpServerBridge(unittest.TestCase):
    def setUp(self):
        self.tmpdir = tempfile.TemporaryDirectory()
        self.registry_path = os.path.join(self.tmpdir.name, "projects.json")
        self.unity_a = _MockUnityMcpServer("FantasyRPG", "URP (Universal Render Pipeline)")
        self.unity_b = _MockUnityMcpServer("SciFiShooter", "HDRP (High Definition Render Pipeline)")

        with open(self.registry_path, "w", encoding="utf-8") as f:
            json.dump({
                "version": 1,
                "projects": [
                    {
                        "projectName": "FantasyRPG",
                        "projectPath": "D:/UnityProjects/FantasyRPG",
                        "port": self.unity_a.port,
                        "unityVersion": "6000.0.23f1",
                        "renderPipeline": "URP",
                        "updatedAt": "2026-12-15T10:00:00Z",
                    },
                    {
                        "projectName": "SciFiShooter",
                        "projectPath": "D:/UnityProjects/SciFiShooter",
                        "port": self.unity_b.port,
                        "unityVersion": "6000.0.23f1",
                        "renderPipeline": "HDRP",
                        "updatedAt": "2026-12-15T11:00:00Z",
                    },
                ],
            }, f)

    def tearDown(self):
        self.unity_a.close()
        self.unity_b.close()
        self.tmpdir.cleanup()

    def test_initialize_and_list_tools(self):
        bridge = mcp_server.UnityBlenderMcpBridge(
            project_filter="FantasyRPG",
            registry_path=self.registry_path,
        )
        init_resp = bridge.handle_request({
            "jsonrpc": "2.0",
            "id": 1,
            "method": "initialize",
            "params": {"protocolVersion": "2025-03-26"},
        })
        self.assertEqual(init_resp["result"]["protocolVersion"], "2025-03-26")
        self.assertEqual(init_resp["result"]["serverInfo"]["name"], "unity-blender-mcp")

        # Notification returns None
        self.assertIsNone(bridge.handle_request({"jsonrpc": "2.0", "method": "notifications/initialized"}))

        list_resp = bridge.handle_request({"jsonrpc": "2.0", "id": 2, "method": "tools/list"})
        tool_names = [t["name"] for t in list_resp["result"]["tools"]]
        self.assertIn("unity_list_projects", tool_names)
        self.assertIn("unity_select_project", tool_names)
        self.assertIn("export_to_unity", tool_names)
        self.assertIn("blender_execute_python", tool_names)

    def test_multi_project_discovery_and_switching(self):
        bridge = mcp_server.UnityBlenderMcpBridge(registry_path=self.registry_path)

        # List projects
        list_res = bridge.handle_request({
            "jsonrpc": "2.0",
            "id": 10,
            "method": "tools/call",
            "params": {"name": "unity_list_projects", "arguments": {}},
        })
        data = json.loads(list_res["result"]["content"][0]["text"])
        self.assertEqual(len(data["projects"]), 2)
        self.assertTrue(all(p["online"] for p in data["projects"]))

        # Select FantasyRPG and invoke tool
        sel_a = bridge.handle_request({
            "jsonrpc": "2.0",
            "id": 11,
            "method": "tools/call",
            "params": {"name": "unity_select_project", "arguments": {"project": "FantasyRPG"}},
        })
        self.assertFalse(sel_a["result"]["isError"])

        call_a = bridge.handle_request({
            "jsonrpc": "2.0",
            "id": 12,
            "method": "tools/call",
            "params": {"name": "export_to_unity", "arguments": {"asset_name": "Sword"}},
        })
        payload_a = json.loads(call_a["result"]["content"][0]["text"])
        self.assertEqual(payload_a["project"], "FantasyRPG")

        # Dynamically switch to SciFiShooter
        sel_b = bridge.handle_request({
            "jsonrpc": "2.0",
            "id": 13,
            "method": "tools/call",
            "params": {"name": "unity_select_project", "arguments": {"project": "SciFi"}},
        })
        self.assertFalse(sel_b["result"]["isError"])

        call_b = bridge.handle_request({
            "jsonrpc": "2.0",
            "id": 14,
            "method": "tools/call",
            "params": {"name": "export_to_unity", "arguments": {"asset_name": "LaserRifle"}},
        })
        payload_b = json.loads(call_b["result"]["content"][0]["text"])
        self.assertEqual(payload_b["project"], "SciFiShooter")

    def test_stdio_subprocess_roundtrip(self):
        script = os.path.join(PYTHON_DIR, "mcp_server.py")
        proc = subprocess.Popen(
            [sys.executable, script, "--port", str(self.unity_a.port)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
        )
        try:
            requests = [
                {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2024-11-05"}},
                {"jsonrpc": "2.0", "method": "notifications/initialized"},
                {"jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": {"name": "export_to_unity", "arguments": {"asset_name": "Shield"}}},
            ]
            stdin_data = "\n".join(json.dumps(r) for r in requests) + "\n"
            out, err = proc.communicate(stdin_data, timeout=10)
            self.assertEqual(proc.returncode, 0, msg=f"stderr={err}")
            lines = [json.loads(line) for line in out.strip().splitlines() if line.strip()]
            self.assertEqual(len(lines), 2)
            self.assertEqual(lines[0]["id"], 1)
            self.assertEqual(lines[1]["id"], 2)
            inner = json.loads(lines[1]["result"]["content"][0]["text"])
            self.assertEqual(inner["project"], "FantasyRPG")
            self.assertEqual(inner["arguments"]["asset_name"], "Shield")
        finally:
            if proc.poll() is None:
                proc.kill()

    def test_blender_daemon_cli_parsing(self):
        args = blender_daemon._parse_args([
            "blender", "--background", "--python", "blender_daemon.py", "--",
            "--host", "127.0.0.1", "--port", "18999", "--workspace", "/tmp/ubm", "--parent-pid", "1234",
        ])
        self.assertEqual(args.host, "127.0.0.1")
        self.assertEqual(args.port, 18999)
        self.assertEqual(args.workspace, "/tmp/ubm")
        self.assertEqual(args.parent_pid, 1234)

    def test_blender_42_plus_opaque_material_not_classified_as_transparent(self):
        class FakeSocket:
            def __init__(self, default_value, is_linked=False, links=None):
                self.default_value = default_value
                self.is_linked = is_linked
                self.links = links or []

        class FakeInputs(dict):
            pass

        class FakeNode:
            def __init__(self, node_type, inputs=None, image=None):
                self.type = node_type
                self.inputs = inputs or FakeInputs()
                self.image = image

        class FakeNodeTree:
            def __init__(self, nodes):
                self.nodes = nodes

        class FakeMaterial(dict):
            def __init__(self, name, nodes, blend_method="HASHED", surface_render_method="DITHERED"):
                super().__init__()
                self.name = name
                self.use_nodes = True
                self.node_tree = FakeNodeTree(nodes)
                self.blend_method = blend_method
                self.surface_render_method = surface_render_method
                self.use_backface_culling = False

        # Case 1: Standard Blender 4.2-4.5 opaque material (blend_method='HASHED', surface_render_method='DITHERED', alpha=1.0)
        bsdf_opaque = FakeNode("BSDF_PRINCIPLED", FakeInputs({
            "Base Color": FakeSocket((0.64, 0.79, 0.64, 1.0)),
            "Metallic": FakeSocket(0.0),
            "Roughness": FakeSocket(0.2),
            "Alpha": FakeSocket(1.0),
            "Transmission Weight": FakeSocket(0.0),
        }))
        mat_opaque = FakeMaterial("Mat_CeramicSage", [bsdf_opaque])
        meta_opaque = blender_helpers.extract_material_metadata(mat_opaque)
        self.assertEqual(meta_opaque["render_mode"], "Opaque")
        self.assertFalse(meta_opaque["double_sided"])
        self.assertEqual(meta_opaque["base_color"], [0.64, 0.79, 0.64, 1.0])

        # Case 2: Actually transparent glass material (alpha=0.35)
        bsdf_glass = FakeNode("BSDF_PRINCIPLED", FakeInputs({
            "Base Color": FakeSocket((0.8, 0.9, 1.0, 1.0)),
            "Metallic": FakeSocket(0.0),
            "Roughness": FakeSocket(0.05),
            "Alpha": FakeSocket(0.35),
            "Transmission Weight": FakeSocket(0.9),
        }))
        mat_glass = FakeMaterial("Mat_Glass", [bsdf_glass])
        meta_glass = blender_helpers.extract_material_metadata(mat_glass)
        self.assertEqual(meta_glass["render_mode"], "Transparent")
        self.assertAlmostEqual(meta_glass["alpha"], 0.35, places=3)


if __name__ == "__main__":
    unittest.main()
