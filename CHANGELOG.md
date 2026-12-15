# Changelog

All notable changes to this project will be documented in this file.

## [1.2.0] - 2026-12-15

### Fixed
- **Clean Port Release on Domain Reload & UPM Upgrades**: Set `response.KeepAlive = false`, call `Stop() + Abort() + Close() + Join(1500)` across `beforeAssemblyReload`, `DomainUnload`, and `quitting`, add 3-attempt startup backoff retry, and support automatic fallback to the next free port (`autoFallbackPort = true`).
- **Background Unfocused Responsiveness**: `MainThreadDispatcher` now invokes `EditorApplication.QueuePlayerLoopUpdate()` when Unity Editor is unfocused so AI MCP calls respond immediately.

### Added
- **Huge-Model Support**:
  - Configurable `toolTimeoutSeconds` with `0 = Unlimited`, plus per-call `timeout_sec` override on heavy MCP tools and unlimited wait in `blender_daemon.py` / `mcp_server.py`.
  - Soft non-blocking `maxPolycountWarning` threshold (`0 = off`) + optional `target_max_triangles` / `autoDecimateOverBudget` Blender DECIMATE support.
  - High-poly >80k-poly Smart UV hang guard + Unity `ModelImporterIndexFormat.Auto` (automatic 32-bit index buffers for >65,535-vertex meshes).
- **Rich Settings Drawer & Workspace Controls**:
  - **Choose Folder...** dialog for `defaultOutputFolder` (auto-converts to `Assets/...`).
  - **Download Blender LTS ↗** button (in both Workspace when missing and Settings Drawer) + **Rescan** button.
  - Configurable Headless Preview resolution (`512/768/1024`) & Cycles samples (`16/24/48`).
  - Default Collider (`none/box/capsule/mesh`), Default Rig (`auto/none/generic/humanoid`), `autoUvMissing`, `reuseExistingSceneInstance`, `keepBlendSourceBackup`.
  - AI Execution Guardrails: `protectExistingMaterials`, `allowArbitraryPython`, `restrictOutputToRoot`.

## [1.1.4] - 2026-12-15

### Fixed
- **Eliminated Empty Duplicate Folders (`Model 1`, `Model 2`, `Model 3`)**: Replaced `AssetDatabase.CreateFolder` inside `MaterialPipelineBuilder.EnsureAssetFolderExists` with idempotent `Directory.CreateDirectory` + `AssetDatabase.Refresh`, and reordered `UnityAssetPipeline` to refresh `AssetDatabase` immediately after Blender writes files so Unity never auto-uniquifies folders into `1 / 2 / 3`.
- **No Empty `Textures/` Folders for Textureless Models**: `blender_helpers.export_for_unity` and `UnityAssetPipeline` now create `Textures/` lazily only when textures are actually exported or packed.
- **Thread-Safe Path Caching**: `UnityBlenderMcpSettings` now caches `ProjectRootPath`, `ProjectName`, and `PackageRootPath` on Unity's main thread during `[InitializeOnLoad]`, preventing background-thread `Application.dataPath` / `AssetDatabase` access from async daemon & MCP workers.
- **Fallback Material Remapping & Output Folder Validation**: Added `"Default-Material"` / `"No Name"` remapping for untextured meshes and hardened `output_folder` normalization against malformed or traversal paths.

## [1.1.3] - 2026-12-15

### Fixed & Improved
- **Headless Preview Rendering (`render_preview`)**: Automatically recovers `active_session.blend` if the live Blender scene is empty after a restart; returns a clean `EMPTY_SCENE` diagnostic instead of raw tracebacks when truly empty; runs Cycles CPU rendering asynchronously off Unity's UI thread (zero Editor freezes); renders the preview PNG inline inside a Workspace Preview Card with a Reveal button; fixes camera clip range and world node-tree null guards.
- **Zero Editor UI Stutter**: Moved the periodic headless Blender `/health` ping completely off Unity's main UI thread onto a single-flight background worker, and made Warm Up / Restart / Stop / Reset Scene async.
- **Editor UI Polish & Bug Fixes**:
  - Added cross-version search placeholders for **MCP Tools** (now displaying all 18 tools including `[stdio]` multi-project routing tools) and **Activity Logs**.
  - Fixed Config Preview Copy toast showing HTTP message when copying Stdio config.
  - Added `AddRequest` tracking to UPM self-update (`UpdateChecker`) + toast feedback on manual update checks and completion/failure.
  - Added multi-line wrapping + dismiss `×` button on Toast notifications, narrow-window topbar clipping protection, `DropdownField` stacked label USS rule, `defaultOutputFolder` path normalization, drawer auto-sync on open, and a **Reset Defaults** button.

## [1.1.2] - 2026-12-15

### Fixed & Hardened
- **No Duplicate `.fbm` Folders**: Switched FBX export `path_mode` from `COPY` to `AUTO` (`embed_textures=False`) so Unity no longer receives duplicate texture folders alongside `Textures/`.
- **Multi-User Meshes, Negative Scale & Dirty Edit Mode**: `export_for_unity` now forces `OBJECT` mode, safely makes multi-user mesh datablocks single-user before `transform_apply`, unhides hidden targets, and automatically recalculates outward face normals whenever negative scale was applied (preventing inside-out meshes in Unity).
- **Metallic Procedural Shader Baking**: `bake_pbr_textures` now temporarily zeroes `Principled BSDF -> Metallic` during `DIFFUSE` color baking so metallic procedural shaders (brass, gold, steel) bake their true albedo instead of pure black; also supports baking procedural `metallic` maps and per-channel baking of mixed image + procedural materials.
- **Blender 4.4+/4.5 Slotted Actions**: `create_animation_action` now cleanly binds `action.slots` / `action_slot` on Blender 4.4+ while preserving compatibility with Blender 3.6–4.3.
- **Auto-Restart Stale Headless Daemon After Upgrades**: `blender_daemon.py` now reports a SHA-256 `script_hash` in `/health`; `BlenderProcessManager` automatically restarts any stale background Blender process when the UPM package scripts are updated.
- **Unity Import & Scene Polish**: Deduplicated cleaned FBX `AnimationClip` names, remapped both exact and sanitized material names plus fallback default slots, added HDRP `_MetallicRemap`/`_AORemap` bounds, reused existing scene Prefab instances on iterative re-export (`replace_existing=true`), synced MCP server version dynamically with `package.json`, added `127.0.0.1`-only `HttpListener` fallback on restricted Windows setups, and stacked Settings Drawer field labels for clean Chinese/English typography.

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
