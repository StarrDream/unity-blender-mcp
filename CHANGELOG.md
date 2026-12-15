# Changelog

All notable changes to this project will be documented in this file.

## [1.0.0] - 2026-12-15

### Added
- Unified Unity Editor MCP HTTP server (`POST /mcp`, `GET /health`) supporting MCP Streamable HTTP JSON-RPC 2.0.
- Zero-dependency Python `stdio` MCP bridge (`Python~/mcp_server.py`) with automatic multi-project discovery and switching via `~/.unity-blender-mcp/projects.json`.
- Embedded headless Blender background daemon (`Python~/blender_daemon.py`) with main-thread-safe `bpy` execution, parent PID watchdog, and one-click optional GUI inspection.
- Blender 3.6 LTS & 4.x modeling, PBR material, Cycles CPU procedural texture baking, keyframe animation, preview rendering, and Unity-calibrated FBX export helpers (`Python~/blender_helpers.py`).
- Full Unity Auto-Assembly Pipeline (`UnityAssetPipeline`) with Built-in / URP / HDRP auto-detection, NormalMap & MetallicSmoothness/MaskMap channel packing, FBX ModelImporter rig/material/clip configuration, automatic AnimatorController state machine builder, Prefab assembler, and active scene spawning.
- Dedicated Unity Editor window (`Window > Unity Blender MCP`) with one-click AI client config copy and `.mcp.json` generation.
