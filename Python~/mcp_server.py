"""
Zero-dependency MCP (Model Context Protocol) stdio bridge for Unity Blender MCP.

Connects any MCP-compatible AI client (Antigravity, Claude Desktop, Claude Code,
Cursor, Windsurf, Cline, VS Code, etc.) to one or more running Unity Editor instances
that have the Unity Blender MCP UPM plugin installed.

Usage:
  python mcp_server.py                          # Auto-discover running Unity project(s)
  python mcp_server.py --project MyGame         # Bind to project matching name or path
  python mcp_server.py --port 18420             # Bind directly to Unity MCP HTTP port

No external pip packages required — uses Python 3 standard library only.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.request
from typing import Any, Dict, List, Optional, Tuple

PROTOCOL_VERSION = "2024-11-05"
SERVER_NAME = "unity-blender-mcp"
SERVER_VERSION = "1.0.0"

LOCAL_META_TOOLS: List[Dict[str, Any]] = [
    {
        "name": "unity_list_projects",
        "description": (
            "List all Unity Editor projects registered with Unity Blender MCP, "
            "including their project name, path, MCP port, Unity version, render pipeline, "
            "and whether they are currently online."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {},
            "additionalProperties": False,
        },
    },
    {
        "name": "unity_select_project",
        "description": (
            "Switch the active target Unity project by project name, partial path, or port. "
            "After selecting a project, all Blender modeling and Unity export/material/animator "
            "tools operate on that project."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "project": {
                    "type": "string",
                    "description": "Project name or path substring (case-insensitive).",
                },
                "port": {
                    "type": "integer",
                    "description": "Explicit localhost port of the Unity Editor MCP server.",
                },
            },
            "additionalProperties": False,
        },
    },
]


def get_registry_path() -> str:
    home = os.path.expanduser("~")
    return os.path.join(home, ".unity-blender-mcp", "projects.json")


def load_registered_projects(registry_path: Optional[str] = None) -> List[Dict[str, Any]]:
    path = registry_path or get_registry_path()
    if not os.path.isfile(path):
        return []
    try:
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
        if isinstance(data, dict) and isinstance(data.get("projects"), list):
            return data["projects"]
        if isinstance(data, list):
            return data
    except Exception:
        pass
    return []


def http_json(
    url: str,
    payload: Optional[Dict[str, Any]] = None,
    timeout: Optional[float] = 600.0,
) -> Tuple[int, Dict[str, Any]]:
    headers = {"Accept": "application/json"}
    data = None
    method = "GET"
    if payload is not None:
        method = "POST"
        data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        headers["Content-Type"] = "application/json; charset=utf-8"

    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        kwargs = {} if (timeout is None or timeout <= 0) else {"timeout": timeout}
        with urllib.request.urlopen(req, **kwargs) as resp:
            raw = resp.read().decode("utf-8")
            return resp.status, json.loads(raw) if raw else {}
    except urllib.error.HTTPError as err:
        raw = err.read().decode("utf-8", errors="replace")
        try:
            body = json.loads(raw)
        except Exception:
            body = {"error": raw or str(err)}
        return err.code, body
    except Exception as exc:
        return 0, {"error": str(exc)}


def probe_unity_port(host: str, port: int, timeout: float = 1.5) -> Optional[Dict[str, Any]]:
    status, body = http_json(f"http://{host}:{port}/health", timeout=timeout)
    if status == 200 and isinstance(body, dict) and body.get("ok"):
        return body
    return None


class UnityBlenderMcpBridge:
    def __init__(
        self,
        host: str = "127.0.0.1",
        port: Optional[int] = None,
        project_filter: Optional[str] = None,
        registry_path: Optional[str] = None,
    ):
        self.host = host
        self.pinned_port = port
        self.project_filter = project_filter
        self.registry_path = registry_path or get_registry_path()
        self.active_port: Optional[int] = port
        self.active_project_name: Optional[str] = None

    def discover_projects(self) -> List[Dict[str, Any]]:
        entries = load_registered_projects(self.registry_path)
        enriched = []
        for item in entries:
            port = int(item.get("port", 0))
            if port <= 0:
                continue
            health = probe_unity_port(self.host, port, timeout=1.0)
            record = dict(item)
            record["online"] = health is not None
            if health:
                record["renderPipeline"] = health.get("renderPipeline", record.get("renderPipeline"))
                record["unityVersion"] = health.get("unityVersion", record.get("unityVersion"))
                record["blenderRunning"] = health.get("blenderRunning", False)
            enriched.append(record)
        return enriched

    def resolve_active_port(self) -> Optional[int]:
        if self.active_port:
            if probe_unity_port(self.host, self.active_port, timeout=1.5):
                return self.active_port
            if self.pinned_port:
                return self.pinned_port

        projects = self.discover_projects()
        online = [p for p in projects if p.get("online")]

        if self.project_filter:
            needle = self.project_filter.lower()
            for p in online:
                name = str(p.get("projectName", "")).lower()
                path = str(p.get("projectPath", "")).lower()
                if needle in name or needle in path:
                    self.active_port = int(p["port"])
                    self.active_project_name = p.get("projectName")
                    return self.active_port

        if online:
            online.sort(key=lambda p: str(p.get("updatedAt", "")), reverse=True)
            self.active_port = int(online[0]["port"])
            self.active_project_name = online[0].get("projectName")
            return self.active_port

        return self.active_port

    def _call_unity_mcp(self, method: str, params: Optional[Dict[str, Any]] = None, req_id: Any = 1) -> Dict[str, Any]:
        port = self.resolve_active_port()
        if not port:
            return {
                "error": {
                    "code": -32001,
                    "message": (
                        "No online Unity Editor instance found. Open your Unity project with the "
                        "Unity Blender MCP plugin installed, or call unity_list_projects / unity_select_project."
                    ),
                }
            }
        payload = {
            "jsonrpc": "2.0",
            "id": req_id,
            "method": method,
            "params": params or {},
        }
        status, body = http_json(f"http://{self.host}:{port}/mcp", payload=payload, timeout=None)
        if status == 0:
            return {
                "error": {
                    "code": -32002,
                    "message": f"Failed to reach Unity Editor MCP at http://{self.host}:{port}/mcp: {body.get('error')}",
                }
            }
        return body

    def _text_result(self, payload: Any, is_error: bool = False) -> Dict[str, Any]:
        text = payload if isinstance(payload, str) else json.dumps(payload, ensure_ascii=False, indent=2)
        return {
            "content": [{"type": "text", "text": text}],
            "isError": is_error,
        }

    def handle_request(self, request: Dict[str, Any]) -> Optional[Dict[str, Any]]:
        method = request.get("method", "")
        req_id = request.get("id")
        params = request.get("params") or {}

        # Notifications (no id) require no response
        if req_id is None and method.startswith("notifications/"):
            return None

        if method == "initialize":
            client_proto = params.get("protocolVersion") or PROTOCOL_VERSION
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "protocolVersion": client_proto,
                    "capabilities": {
                        "tools": {"listChanged": True},
                    },
                    "serverInfo": {
                        "name": SERVER_NAME,
                        "version": SERVER_VERSION,
                    },
                },
            }

        if method == "ping":
            return {"jsonrpc": "2.0", "id": req_id, "result": {}}

        if method == "tools/list":
            tools = list(LOCAL_META_TOOLS)
            remote = self._call_unity_mcp("tools/list", {}, req_id=req_id)
            remote_tools = (remote.get("result") or {}).get("tools")
            if isinstance(remote_tools, list):
                existing = {t["name"] for t in tools}
                for t in remote_tools:
                    if t.get("name") not in existing:
                        tools.append(t)
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {"tools": tools},
            }

        if method == "tools/call":
            tool_name = str(params.get("name", ""))
            arguments = params.get("arguments") or {}

            if tool_name == "unity_list_projects":
                projects = self.discover_projects()
                return {
                    "jsonrpc": "2.0",
                    "id": req_id,
                    "result": self._text_result({
                        "active_port": self.active_port,
                        "active_project": self.active_project_name,
                        "projects": projects,
                    }),
                }

            if tool_name == "unity_select_project":
                return self._handle_select_project(req_id, arguments)

            remote = self._call_unity_mcp(
                "tools/call",
                {"name": tool_name, "arguments": arguments},
                req_id=req_id,
            )
            if "result" in remote:
                return {"jsonrpc": "2.0", "id": req_id, "result": remote["result"]}
            err_msg = (remote.get("error") or {}).get("message", "Unknown Unity MCP error")
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": self._text_result({"error": err_msg}, is_error=True),
            }

        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "error": {"code": -32601, "message": f"Method not found: {method}"},
        }

    def _handle_select_project(self, req_id: Any, arguments: Dict[str, Any]) -> Dict[str, Any]:
        explicit_port = arguments.get("port")
        project_query = arguments.get("project")

        if explicit_port is not None:
            p = int(explicit_port)
            health = probe_unity_port(self.host, p, timeout=2.0)
            if not health:
                return {
                    "jsonrpc": "2.0",
                    "id": req_id,
                    "result": self._text_result(
                        {"error": f"Unity MCP server on port {p} is not responding."},
                        is_error=True,
                    ),
                }
            self.active_port = p
            self.active_project_name = health.get("projectName")
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": self._text_result({
                    "selected": True,
                    "port": self.active_port,
                    "project": health,
                }),
            }

        if not project_query:
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": self._text_result(
                    {"error": "Provide either 'project' (name/path substring) or 'port'."},
                    is_error=True,
                ),
            }

        needle = str(project_query).lower()
        projects = self.discover_projects()
        matches = [
            p for p in projects
            if needle in str(p.get("projectName", "")).lower()
            or needle in str(p.get("projectPath", "")).lower()
        ]
        online_matches = [p for p in matches if p.get("online")]
        if not online_matches:
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": self._text_result(
                    {
                        "error": f"No online Unity project matched '{project_query}'.",
                        "available_projects": projects,
                    },
                    is_error=True,
                ),
            }

        chosen = online_matches[0]
        self.active_port = int(chosen["port"])
        self.active_project_name = chosen.get("projectName")
        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "result": self._text_result({
                "selected": True,
                "port": self.active_port,
                "project": chosen,
            }),
        }


def run_stdio_loop(bridge: UnityBlenderMcpBridge) -> None:
    """Standard MCP newline-delimited JSON-RPC over stdin/stdout."""
    for raw_line in sys.stdin:
        line = raw_line.strip()
        if not line:
            continue
        try:
            request = json.loads(line)
        except json.JSONDecodeError as exc:
            resp = {
                "jsonrpc": "2.0",
                "id": None,
                "error": {"code": -32700, "message": f"Parse error: {exc}"},
            }
            sys.stdout.write(json.dumps(resp, ensure_ascii=False) + "\n")
            sys.stdout.flush()
            continue

        response = bridge.handle_request(request)
        if response is not None:
            sys.stdout.write(json.dumps(response, ensure_ascii=False) + "\n")
            sys.stdout.flush()


def main() -> None:
    parser = argparse.ArgumentParser(description="Unity Blender MCP stdio bridge")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=None)
    parser.add_argument("--project", default=None)
    args = parser.parse_args()

    bridge = UnityBlenderMcpBridge(
        host=args.host,
        port=args.port,
        project_filter=args.project,
    )
    run_stdio_loop(bridge)


if __name__ == "__main__":
    main()
