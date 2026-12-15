# Changelog

All notable changes to this project will be documented in this file.

## [1.1.1] - 2026-12-15

### Fixed
- **Blender 4.2+ / 4.5+ Opaque Materials Turning Transparent in Unity**: Blender 4.2+ (EEVEE Next) defaults all newly created opaque materials to `blend_method='HASHED'` / `surface_render_method='DITHERED'`, which previously caused `extract_material_metadata` to misclassify solid materials as `Transparent`. Now only materials with actual transparency (`Alpha < 1`, linked Alpha socket, `Transmission > 0.05`, or explicit `Transparent` mode) are exported as Transparent.
- **Double-Sided Default**: Stopped mapping Blender's viewport default `use_backface_culling=False` to Unity `Cull Off` (`_Cull=0`); Unity materials now default to single-sided `Cull Back` unless `double_sided=true` is explicitly requested.
- **URP Opaque Shadow & Depth Passes**: `MaterialPipelineBuilder` now explicitly clears `_ALPHAPREMULTIPLY_ON` / `_ALPHAMODULATE_ON` and re-enables `DepthOnly` and `ShadowCaster` passes when switching or writing Opaque/Cutout URP materials.
- **Albedo Texture Brightness**: When a Blender `Image Texture` is linked to `Principled BSDF -> Base Color`, exported `base_color` defaults to white `[1,1,1,alpha]` so Unity does not double-tint/darken `_BaseMap`.

## [1.1.0] - 2026-12-15

### Added
- Redesigned Unity Editor window with **UI Toolkit (UIElements + USS)** featuring Dark & Light editor theme support.
- Persistent Topbar with live glowing status dot, MCP URL pill with one-click copy + toast feedback, sliding server toggle switch, active render pipeline badge, and slide-in right-side Settings Drawer.
- Built-in **GitHub Update Checker** (`UpdateChecker.cs`) with automatic/manual checks and one-click UPM self-update banner.
- Full **Chinese / English (`中文 | EN`)** segmented language switcher (`Localization.cs`) with instant live refresh and persistence.
- Four organized tabs: **Workspace** (Unity MCP + Headless Blender status cards & quick actions), **AI Setup** (Streamable HTTP & Stdio multi-project cards with live JSON preview & prompt copy), **MCP Tools** (searchable tool catalog), and **Activity** (structured color-coded call logs + live footer stats pill).

## [1.0.0] - 2026-12-15

### Added
- Unified Unity Editor MCP HTTP server (`POST /mcp`, `GET /health`) supporting MCP Streamable HTTP JSON-RPC 2.0.
- Zero-dependency Python `stdio` MCP bridge (`Python~/mcp_server.py`) with automatic multi-project discovery and switching via `~/.unity-blender-mcp/projects.json`.
- Embedded headless Blender background daemon (`Python~/blender_daemon.py`) with main-thread-safe `bpy` execution, parent PID watchdog, and one-click optional GUI inspection.
- Blender 3.6 LTS & 4.x modeling, PBR material, Cycles CPU procedural texture baking, keyframe animation, preview rendering, and Unity-calibrated FBX export helpers (`Python~/blender_helpers.py`).
- Full Unity Auto-Assembly Pipeline (`UnityAssetPipeline`) with Built-in / URP / HDRP auto-detection, NormalMap & MetallicSmoothness/MaskMap channel packing, FBX ModelImporter rig/material/clip configuration, automatic AnimatorController state machine builder, Prefab assembler, and active scene spawning.
- Dedicated Unity Editor window (`Window > Unity Blender MCP`) with one-click AI client config copy and `.mcp.json` generation.
