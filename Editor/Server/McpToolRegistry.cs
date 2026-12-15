using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityBlenderMcp.Editor.Blender;
using UnityBlenderMcp.Editor.Config;
using UnityBlenderMcp.Editor.Pipeline;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityBlenderMcp.Editor.Server
{
    /// <summary>
    /// Defines and executes all unified Unity + Headless Blender MCP tools.
    /// </summary>
    public static class McpToolRegistry
    {
        public static List<object> GetToolDefinitions()
        {
            return new List<object>
            {
                Tool("unity_get_project_info",
                    "Get Unity project metadata, active Render Pipeline (Built-in/URP/HDRP), active scene, default output folder, and headless Blender daemon status.",
                    Schema(new Dictionary<string, object>())),

                Tool("blender_status",
                    "Inspect or control the hidden headless Blender background daemon (check health, start, restart, stop, or open the current working .blend file in Blender GUI on user request).",
                    Schema(new Dictionary<string, object>
                    {
                        ["action"] = Prop("string", "Action to perform: 'status' (default), 'start', 'restart', 'stop', or 'open_gui'."),
                        ["blend_path"] = Prop("string", "Optional .blend file path when action is 'open_gui'.")
                    })),

                Tool("blender_reset_scene",
                    "Clear the headless Blender scene to start a fresh 3D model, or load an existing .blend file.",
                    Schema(new Dictionary<string, object>
                    {
                        ["keep_camera_and_light"] = Prop("boolean", "Keep default camera and light (default: false)."),
                        ["open_blend_path"] = Prop("string", "Optional path to an existing .blend file to open instead of clearing.")
                    })),

                Tool("blender_get_scene_info",
                    "Inspect all objects, hierarchy, polycounts, UV maps, materials, armatures, bones, animation actions, and bounding box (in Unity meters) currently in the headless Blender scene.",
                    Schema(new Dictionary<string, object>())),

                Tool("blender_execute_python",
                    "Execute Python code using Blender's bpy, bmesh, mathutils, and helpers modules directly inside the hidden headless Blender daemon. Use this for procedural modeling, modifiers, sculpting, rigging, shaders, and animation. Assign a JSON-serializable value to `result` to return structured data.",
                    Schema(new Dictionary<string, object>
                    {
                        ["code"] = Prop("string", "Python source code to execute on Blender's main thread."),
                        ["timeout_sec"] = Prop("integer", "Optional timeout override in seconds (0 = unlimited for very large scripts).")
                    }, "code")),

                Tool("blender_create_primitive",
                    "Create a mesh primitive (cube, sphere, ico_sphere, cylinder, cone, torus, plane, monkey) in headless Blender with transforms, modifiers, smooth shading, and automatic UV unwrapping.",
                    Schema(new Dictionary<string, object>
                    {
                        ["primitive_type"] = Prop("string", "One of: cube, sphere, ico_sphere, cylinder, cone, torus, plane, monkey."),
                        ["name"] = Prop("string", "Object name."),
                        ["location"] = ArrayProp("number", "XYZ location in meters [x, y, z]."),
                        ["rotation_deg"] = ArrayProp("number", "XYZ Euler rotation in degrees [rx, ry, rz]."),
                        ["scale"] = ArrayProp("number", "XYZ scale [sx, sy, sz]."),
                        ["size"] = Prop("number", "Base size in meters (default: 1.0)."),
                        ["segments"] = Prop("integer", "Radial segments/vertices for curved primitives (default: 32)."),
                        ["smooth_shading"] = Prop("boolean", "Enable smooth shading (default: true)."),
                        ["auto_uv"] = Prop("boolean", "Automatically generate UV map if missing (default: true)."),
                        ["modifiers"] = ArrayProp("object", "Optional Blender modifiers, e.g. [{\"type\": \"BEVEL\", \"width\": 0.05, \"segments\": 3, \"apply\": true}].")
                    })),

                Tool("blender_create_material",
                    "Create or update a PBR Principled BSDF material in headless Blender and optionally assign it to mesh objects.",
                    Schema(new Dictionary<string, object>
                    {
                        ["name"] = Prop("string", "Material name."),
                        ["base_color"] = ArrayProp("number", "RGBA or RGB color in 0..1, e.g. [0.8, 0.2, 0.1, 1.0]."),
                        ["metallic"] = Prop("number", "Metallic factor 0..1."),
                        ["roughness"] = Prop("number", "Roughness factor 0..1 (auto-converted to Unity Smoothness = 1 - roughness)."),
                        ["emission_color"] = ArrayProp("number", "RGB emission color in 0..1."),
                        ["emission_strength"] = Prop("number", "HDR emission strength (>= 0)."),
                        ["alpha"] = Prop("number", "Opacity 0..1."),
                        ["render_mode"] = Prop("string", "Opaque, Cutout, or Transparent."),
                        ["double_sided"] = Prop("boolean", "Disable backface culling."),
                        ["textures"] = Prop("object", "Optional map of texture slots (albedo, normal, metallic, roughness, emission) to image file paths."),
                        ["assign_to"] = ArrayProp("string", "List of Blender object names to assign this material to.")
                    }, "name")),

                Tool("blender_bake_textures",
                    "Bake procedural Blender shader nodes on a mesh object to PNG PBR maps (albedo, metallic, roughness, normal, emission, ao) headlessly using Cycles CPU.",
                    Schema(new Dictionary<string, object>
                    {
                        ["object_name"] = Prop("string", "Name of the Blender mesh object to bake."),
                        ["resolution"] = Prop("integer", "Texture width/height in pixels (default: 1024)."),
                        ["maps"] = ArrayProp("string", "List of maps to bake, e.g. [\"albedo\", \"metallic\", \"roughness\", \"normal\", \"ao\", \"emission\"]."),
                        ["output_dir"] = Prop("string", "Optional output folder path."),
                        ["timeout_sec"] = Prop("integer", "Optional timeout override in seconds (0 = unlimited for 4K bakes).")
                    }, "object_name")),

                Tool("blender_create_animation_action",
                    "Create a named keyframe Animation Action on a Blender object or armature pose bones so it exports as a Unity AnimationClip inside the FBX.",
                    Schema(new Dictionary<string, object>
                    {
                        ["object_name"] = Prop("string", "Target Blender object or Armature name."),
                        ["action_name"] = Prop("string", "Animation clip name (e.g. Idle, Walk, Run, Attack, Open)."),
                        ["fps"] = Prop("integer", "Frames per second (default: 30)."),
                        ["keyframes"] = ArrayProp("object", "List of keyframes: [{\"frame\": 1, \"bone\": optional, \"location\": [x,y,z], \"rotation_deg\": [rx,ry,rz], \"scale\": [sx,sy,sz]}].")
                    }, "object_name", "action_name", "keyframes")),

                Tool("blender_render_preview",
                    "Render a headless Cycles CPU preview PNG of the current Blender scene so the model can be visually inspected without opening Blender.",
                    Schema(new Dictionary<string, object>
                    {
                        ["width"] = Prop("integer", "Image width in pixels (default: 768)."),
                        ["height"] = Prop("integer", "Image height in pixels (default: 768)."),
                        ["samples"] = Prop("integer", "Cycles render samples (default: 24)."),
                        ["elevation_deg"] = Prop("number", "Camera elevation angle in degrees (default: 25)."),
                        ["azimuth_deg"] = Prop("number", "Camera azimuth angle in degrees (default: 40).")
                    })),

                Tool("export_to_unity",
                    "One-shot delivery from headless Blender directly into Unity: exports Unity-calibrated .fbx + PBR textures, auto-detects Built-in/URP/HDRP, packs Metallic/Smoothness/MaskMap & NormalMap importers, generates pipeline-native Materials, configures FBX Rig & Animation Clips, auto-builds AnimatorController state machine, creates a ready-to-use Prefab, and optionally spawns it into the active Unity scene.",
                    Schema(new Dictionary<string, object>
                    {
                        ["asset_name"] = Prop("string", "Clean asset name (e.g. SciFiSword, MedievalChest, RobotHero)."),
                        ["output_folder"] = Prop("string", "Unity asset folder (default from settings, e.g. Assets/GeneratedModels)."),
                        ["object_names"] = ArrayProp("string", "Optional subset of Blender object names to export (default: all mesh/armature/empty objects)."),
                        ["rig_type"] = Prop("string", "Optional override: 'None', 'Generic', or 'Humanoid' (auto-detected if omitted)."),
                        ["shader_name"] = Prop("string", "Optional explicit Unity shader name override (auto-matches Built-in/URP/HDRP if omitted)."),
                        ["bake_procedural_materials"] = Prop("boolean", "Bake procedural Blender shaders to PNG textures automatically (default: true)."),
                        ["bake_resolution"] = Prop("integer", "Bake resolution in pixels (default: 1024)."),
                        ["export_animations"] = Prop("boolean", "Export all Blender animation actions into the FBX (default: true)."),
                        ["auto_build_animator"] = Prop("boolean", "Automatically create and wire an AnimatorController state machine when animations exist (default: true)."),
                        ["animator_spec"] = Prop("object", "Optional custom Animator state machine definition ({parameters, states, transitions, default_state})."),
                        ["create_prefab"] = Prop("boolean", "Create a ready-to-use .prefab asset (default: true)."),
                        ["collider_type"] = Prop("string", "Collider to add on the Prefab: 'none', 'box', 'capsule', or 'mesh' (defaults to plugin setting)."),
                        ["target_max_triangles"] = Prop("integer", "Optional auto-decimate target triangle budget before export (0 = keep full geometry)."),
                        ["replace_existing"] = Prop("boolean", "Reuse existing scene instance of the same Prefab on re-export (default from settings)."),
                        ["timeout_sec"] = Prop("integer", "Optional timeout override in seconds (0 = unlimited for huge models)."),
                        ["spawn_in_scene"] = Prop("boolean", "Instantiate the finished Prefab into the active Unity scene (default: true)."),
                        ["position"] = ArrayProp("number", "Scene spawn position [x, y, z]."),
                        ["rotation"] = ArrayProp("number", "Scene spawn Euler rotation [x, y, z]."),
                        ["scale"] = ArrayProp("number", "Scene spawn scale [x, y, z]."),
                        ["parent_path"] = Prop("string", "Optional parent GameObject name/path in the active scene.")
                    }, "asset_name")),

                Tool("unity_configure_material",
                    "Create or update a Unity Material asset with full Render Pipeline adaptation (Built-in/URP/HDRP) or custom Shader properties.",
                    Schema(new Dictionary<string, object>
                    {
                        ["material_path"] = Prop("string", "Unity asset path, e.g. Assets/GeneratedModels/Sword/Materials/Blade.mat."),
                        ["shader_name"] = Prop("string", "Optional Unity shader name (auto-detects active render pipeline Lit shader if omitted)."),
                        ["base_color"] = ArrayProp("number", "RGBA color [r, g, b, a] in 0..1."),
                        ["metallic"] = Prop("number", "Metallic 0..1."),
                        ["smoothness"] = Prop("number", "Smoothness 0..1 (or provide roughness 0..1)."),
                        ["roughness"] = Prop("number", "Roughness 0..1."),
                        ["emission_color"] = ArrayProp("number", "RGB emission color."),
                        ["emission_strength"] = Prop("number", "Emission strength."),
                        ["render_mode"] = Prop("string", "Opaque, Cutout, or Transparent."),
                        ["double_sided"] = Prop("boolean", "Render both faces."),
                        ["textures"] = Prop("object", "Map of texture slots (albedo, normal, metallic, roughness, ao, emission) to Unity Assets/... paths."),
                        ["shader_properties"] = Prop("object", "Optional raw Unity shader property overrides (float, bool, color array, or texture asset path).")
                    }, "material_path")),

                Tool("unity_configure_animator",
                    "Create or customize a Unity AnimatorController state machine mapped to AnimationClips from an FBX, and optionally bind it to a Prefab.",
                    Schema(new Dictionary<string, object>
                    {
                        ["controller_path"] = Prop("string", "Target .controller asset path, e.g. Assets/GeneratedModels/Hero/Animations/Hero.controller."),
                        ["fbx_path"] = Prop("string", "FBX asset path containing the AnimationClips."),
                        ["prefab_path"] = Prop("string", "Optional Prefab asset path to bind the resulting AnimatorController to."),
                        ["parameters"] = ArrayProp("object", "Parameters: [{\"name\": \"Speed\", \"type\": \"Float|Int|Bool|Trigger\", \"default\": 0}]."),
                        ["states"] = ArrayProp("object", "States: [{\"name\": \"Idle\", \"clip\": \"Idle\", \"speed\": 1.0, \"is_default\": true}]."),
                        ["default_state"] = Prop("string", "Name of the default Animator state."),
                        ["transitions"] = ArrayProp("object", "Transitions: [{\"from\": \"Idle\"|\"AnyState\", \"to\": \"Walk\", \"has_exit_time\": false, \"duration\": 0.15, \"conditions\": [{\"param\": \"Speed\", \"mode\": \"Greater|Less|If|IfNot|Equals|NotEqual\", \"threshold\": 0.1}]}].")
                    }, "controller_path", "fbx_path")),

                Tool("unity_spawn_prefab",
                    "Instantiate an existing Unity Prefab or FBX model into the active scene.",
                    Schema(new Dictionary<string, object>
                    {
                        ["asset_path"] = Prop("string", "Unity asset path to a .prefab or .fbx."),
                        ["name"] = Prop("string", "Optional instance name in the scene."),
                        ["position"] = ArrayProp("number", "Position [x, y, z]."),
                        ["rotation"] = ArrayProp("number", "Euler rotation [x, y, z]."),
                        ["scale"] = ArrayProp("number", "Scale [x, y, z]."),
                        ["parent_path"] = Prop("string", "Optional parent GameObject name/path.")
                    }, "asset_path")),

                Tool("unity_list_assets",
                    "Search Unity assets (models, materials, shaders, prefabs, animator controllers, textures) within an optional folder.",
                    Schema(new Dictionary<string, object>
                    {
                        ["filter"] = Prop("string", "AssetDatabase search filter, e.g. 't:Prefab', 't:Material', 't:Model', 't:Shader', 't:AnimatorController'."),
                        ["folder"] = Prop("string", "Optional folder to restrict search (default: Assets)."),
                        ["limit"] = Prop("integer", "Maximum results (default: 50).")
                    })),

                Tool("unity_refresh_assets",
                    "Force Unity AssetDatabase.Refresh() to pick up any newly created files on disk.",
                    Schema(new Dictionary<string, object>()))
            };
        }

        public static Dictionary<string, object> ExecuteTool(string name, Dictionary<string, object> args)
        {
            args = args ?? new Dictionary<string, object>();

            switch (name)
            {
                case "unity_get_project_info":
                    return MainThreadDispatcher.InvokeSync(GetProjectInfo);

                case "blender_status":
                    return HandleBlenderStatus(args);

                case "blender_reset_scene":
                {
                    string openPath = MiniJson.GetString(args, "open_blend_path");
                    if (!string.IsNullOrWhiteSpace(openPath))
                        return BlenderProcessManager.CallRpc("open_blend", new Dictionary<string, object> { ["filepath"] = openPath });
                    return BlenderProcessManager.CallRpc("reset_scene", new Dictionary<string, object>
                    {
                        ["keep_camera_and_light"] = MiniJson.GetBool(args, "keep_camera_and_light", false)
                    });
                }

                case "blender_get_scene_info":
                    return BlenderProcessManager.CallRpc("get_scene_info");

                case "blender_execute_python":
                {
                    var settings = UnityBlenderMcpSettings.Instance;
                    if (!settings.allowArbitraryPython)
                        throw new InvalidOperationException("blender_execute_python is disabled in Unity Blender MCP Settings (AI Guardrails).");
                    int timeoutMs = settings.GetToolTimeoutMs(args.ContainsKey("timeout_sec") ? MiniJson.GetInt(args, "timeout_sec", -1) : -1);
                    return BlenderProcessManager.CallRpc("execute_python", args, timeoutMs: timeoutMs);
                }

                case "blender_create_primitive":
                    return BlenderProcessManager.CallRpc("create_primitive", args, timeoutMs: UnityBlenderMcpSettings.Instance.GetToolTimeoutMs());

                case "blender_create_material":
                    return BlenderProcessManager.CallRpc("create_material", args, timeoutMs: UnityBlenderMcpSettings.Instance.GetToolTimeoutMs());

                case "blender_bake_textures":
                {
                    var settings = UnityBlenderMcpSettings.Instance;
                    int timeoutMs = settings.GetToolTimeoutMs(args.ContainsKey("timeout_sec") ? MiniJson.GetInt(args, "timeout_sec", -1) : -1);
                    return BlenderProcessManager.CallRpc("bake_textures", args, timeoutMs: timeoutMs);
                }

                case "blender_create_animation_action":
                    return BlenderProcessManager.CallRpc("create_animation_action", args, timeoutMs: UnityBlenderMcpSettings.Instance.GetToolTimeoutMs());

                case "blender_render_preview":
                {
                    var settings = UnityBlenderMcpSettings.Instance;
                    string previewOut = Path.Combine(
                        UnityBlenderMcpSettings.GetBlenderWorkspaceDir(),
                        "Previews",
                        $"preview_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                    var rpcArgs = new Dictionary<string, object>(args) { ["output_path"] = previewOut };
                    if (!rpcArgs.ContainsKey("width")) rpcArgs["width"] = settings.previewResolution;
                    if (!rpcArgs.ContainsKey("height")) rpcArgs["height"] = settings.previewResolution;
                    if (!rpcArgs.ContainsKey("samples")) rpcArgs["samples"] = settings.previewSamples;
                    int timeoutMs = settings.GetToolTimeoutMs(args.ContainsKey("timeout_sec") ? MiniJson.GetInt(args, "timeout_sec", -1) : -1);
                    return BlenderProcessManager.CallRpc("render_preview", rpcArgs, timeoutMs: timeoutMs);
                }

                case "export_to_unity":
                    return UnityAssetPipeline.ExportFromBlenderAndAssemble(args);

                case "unity_configure_material":
                    return MainThreadDispatcher.InvokeSync(() => HandleConfigureMaterial(args));

                case "unity_configure_animator":
                    return MainThreadDispatcher.InvokeSync(() => HandleConfigureAnimator(args));

                case "unity_spawn_prefab":
                    return MainThreadDispatcher.InvokeSync(() => HandleSpawnPrefab(args));

                case "unity_list_assets":
                    return MainThreadDispatcher.InvokeSync(() => HandleListAssets(args));

                case "unity_refresh_assets":
                    return MainThreadDispatcher.InvokeSync(() =>
                    {
                        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                        return new Dictionary<string, object> { ["refreshed"] = true };
                    });

                default:
                    throw new InvalidOperationException($"Unknown MCP tool: {name}");
            }
        }

        private static Dictionary<string, object> GetProjectInfo()
        {
            var settings = UnityBlenderMcpSettings.Instance;
            var rp = RenderPipelineDetector.Detect();
            string blenderExe = BlenderLocator.ResolveBlenderPath();
            bool blenderAlive = BlenderProcessManager.PingDaemon(600, out var pingInfo);

            return new Dictionary<string, object>
            {
                ["project_name"] = UnityBlenderMcpSettings.ProjectName,
                ["project_path"] = UnityBlenderMcpSettings.ProjectRootPath,
                ["unity_version"] = Application.unityVersion,
                ["render_pipeline"] = rp.ToString(),
                ["render_pipeline_display"] = RenderPipelineDetector.GetDisplayName(rp),
                ["default_lit_shader"] = RenderPipelineDetector.GetDefaultLitShader(rp)?.name ?? "Standard",
                ["active_scene"] = SceneManager.GetActiveScene().path,
                ["default_output_folder"] = settings.defaultOutputFolder,
                ["default_collider_type"] = settings.defaultColliderType,
                ["default_rig_type"] = settings.defaultRigType,
                ["max_polycount_warning"] = settings.maxPolycountWarning,
                ["tool_timeout_seconds"] = settings.toolTimeoutSeconds,
                ["protect_existing_materials"] = settings.protectExistingMaterials,
                ["allow_arbitrary_python"] = settings.allowArbitraryPython,
                ["restrict_output_to_root"] = settings.restrictOutputToRoot,
                ["mcp_port"] = McpHttpServer.ActivePort > 0 ? McpHttpServer.ActivePort : settings.mcpPort,
                ["blender_port"] = settings.blenderDaemonPort,
                ["blender_executable"] = blenderExe ?? "",
                ["blender_running"] = blenderAlive,
                ["blender_version"] = pingInfo != null
                    ? MiniJson.GetString(pingInfo, "blender_version", BlenderProcessManager.LastBlenderVersion)
                    : BlenderProcessManager.LastBlenderVersion
            };
        }

        private static Dictionary<string, object> HandleBlenderStatus(Dictionary<string, object> args)
        {
            string action = MiniJson.GetString(args, "action", "status").ToLowerInvariant();
            if (action == "start")
            {
                bool ok = BlenderProcessManager.EnsureRunning(out string err);
                return new Dictionary<string, object>
                {
                    ["ok"] = ok,
                    ["running"] = BlenderProcessManager.IsRunning,
                    ["blender_version"] = BlenderProcessManager.LastBlenderVersion,
                    ["error"] = err ?? ""
                };
            }
            if (action == "restart")
            {
                bool ok = BlenderProcessManager.RestartDaemon(out string err);
                return new Dictionary<string, object>
                {
                    ["ok"] = ok,
                    ["running"] = BlenderProcessManager.IsRunning,
                    ["blender_version"] = BlenderProcessManager.LastBlenderVersion,
                    ["error"] = err ?? ""
                };
            }
            if (action == "stop")
            {
                BlenderProcessManager.StopDaemon();
                return new Dictionary<string, object> { ["ok"] = true, ["running"] = false };
            }
            if (action == "open_gui")
            {
                bool ok = BlenderProcessManager.OpenInBlenderGui(MiniJson.GetString(args, "blend_path"), out string msg);
                return new Dictionary<string, object> { ["ok"] = ok, ["message"] = msg };
            }

            bool alive = BlenderProcessManager.PingDaemon(800, out var info);
            return new Dictionary<string, object>
            {
                ["running"] = alive,
                ["blender_executable"] = BlenderLocator.ResolveBlenderPath() ?? "",
                ["blender_version"] = info != null
                    ? MiniJson.GetString(info, "blender_version", BlenderProcessManager.LastBlenderVersion)
                    : BlenderProcessManager.LastBlenderVersion,
                ["active_blend_path"] = BlenderProcessManager.LastActiveBlendPath,
                ["last_error"] = BlenderProcessManager.LastError
            };
        }

        private static Dictionary<string, object> HandleConfigureMaterial(Dictionary<string, object> args)
        {
            string matPath = MiniJson.GetString(args, "material_path");
            if (string.IsNullOrWhiteSpace(matPath))
                throw new ArgumentException("material_path is required.");
            if (!matPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
                matPath += ".mat";

            string customShader = MiniJson.GetString(args, "shader_name");
            var rp = RenderPipelineDetector.Detect();
            string texDir = Path.GetDirectoryName(matPath)?.Replace('\\', '/');

            var mat = MaterialPipelineBuilder.BuildOrUpdateMaterial(matPath, args, texDir, rp, customShader);
            AssetDatabase.SaveAssets();

            return new Dictionary<string, object>
            {
                ["success"] = true,
                ["material_path"] = matPath,
                ["shader"] = mat.shader != null ? mat.shader.name : "",
                ["render_pipeline"] = RenderPipelineDetector.GetDisplayName(rp)
            };
        }

        private static Dictionary<string, object> HandleConfigureAnimator(Dictionary<string, object> args)
        {
            string controllerPath = MiniJson.GetString(args, "controller_path");
            string fbxPath = MiniJson.GetString(args, "fbx_path");
            string prefabPath = MiniJson.GetString(args, "prefab_path");

            if (string.IsNullOrWhiteSpace(controllerPath))
                throw new ArgumentException("controller_path is required.");
            if (!controllerPath.EndsWith(".controller", StringComparison.OrdinalIgnoreCase))
                controllerPath += ".controller";

            var clips = !string.IsNullOrWhiteSpace(fbxPath)
                ? FbxImportConfigurator.LoadImportedClips(fbxPath)
                : new List<AnimationClip>();

            bool hasCustom = args.ContainsKey("states") || args.ContainsKey("transitions") || args.ContainsKey("parameters");
            var controller = AnimatorControllerBuilder.BuildAutoController(
                controllerPath,
                clips,
                hasCustom ? args : null);

            if (controller == null)
                throw new InvalidOperationException("No animation clips or custom states provided to build AnimatorController.");

            bool boundToPrefab = false;
            if (!string.IsNullOrWhiteSpace(prefabPath))
            {
                var prefabRoot = PrefabUtility.LoadPrefabContents(prefabPath);
                if (prefabRoot != null)
                {
                    try
                    {
                        var anim = prefabRoot.GetComponent<Animator>() ?? prefabRoot.AddComponent<Animator>();
                        anim.runtimeAnimatorController = controller;
                        PrefabUtility.SaveAsPrefabAsset(prefabRoot, prefabPath);
                        boundToPrefab = true;
                    }
                    finally
                    {
                        PrefabUtility.UnloadPrefabContents(prefabRoot);
                    }
                }
            }

            return new Dictionary<string, object>
            {
                ["success"] = true,
                ["controller_path"] = controllerPath,
                ["states"] = controller.layers[0].stateMachine.states.Select(s => (object)s.state.name).ToList(),
                ["parameters"] = controller.parameters.Select(p => (object)$"{p.name} ({p.type})").ToList(),
                ["bound_to_prefab"] = boundToPrefab
            };
        }

        private static Dictionary<string, object> HandleSpawnPrefab(Dictionary<string, object> args)
        {
            string assetPath = MiniJson.GetString(args, "asset_path");
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (asset == null)
                throw new FileNotFoundException($"GameObject/Prefab asset not found at: {assetPath}");

            float[] pos = MiniJson.GetFloatArray(args, "position", new[] { 0f, 0f, 0f });
            float[] rot = MiniJson.GetFloatArray(args, "rotation", new[] { 0f, 0f, 0f });
            float[] scl = MiniJson.GetFloatArray(args, "scale", new[] { 1f, 1f, 1f });

            var spawned = PrefabAssembler.SpawnInActiveScene(
                asset,
                new Vector3(pos[0], pos.Length > 1 ? pos[1] : 0f, pos.Length > 2 ? pos[2] : 0f),
                new Vector3(rot[0], rot.Length > 1 ? rot[1] : 0f, rot.Length > 2 ? rot[2] : 0f),
                new Vector3(scl[0], scl.Length > 1 ? scl[1] : 1f, scl.Length > 2 ? scl[2] : 1f),
                MiniJson.GetString(args, "name"),
                MiniJson.GetString(args, "parent_path"));

            return new Dictionary<string, object>
            {
                ["success"] = true,
                ["instance_name"] = spawned.name,
                ["asset_path"] = assetPath
            };
        }

        private static Dictionary<string, object> HandleListAssets(Dictionary<string, object> args)
        {
            string filter = MiniJson.GetString(args, "filter", "");
            string folder = MiniJson.GetString(args, "folder", "Assets");
            int limit = Math.Max(1, Math.Min(200, MiniJson.GetInt(args, "limit", 50)));

            string[] searchFolders = AssetDatabase.IsValidFolder(folder) ? new[] { folder } : new[] { "Assets" };
            string[] guids = AssetDatabase.FindAssets(filter, searchFolders);

            var items = new List<object>();
            for (int i = 0; i < guids.Length && items.Count < limit; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
                items.Add(new Dictionary<string, object>
                {
                    ["path"] = path,
                    ["type"] = mainType != null ? mainType.Name : "Unknown"
                });
            }

            return new Dictionary<string, object>
            {
                ["total_matched"] = guids.Length,
                ["returned"] = items.Count,
                ["assets"] = items
            };
        }

        private static Dictionary<string, object> Tool(string name, string description, Dictionary<string, object> inputSchema)
        {
            return new Dictionary<string, object>
            {
                ["name"] = name,
                ["description"] = description,
                ["inputSchema"] = inputSchema
            };
        }

        private static Dictionary<string, object> Schema(Dictionary<string, object> properties, params string[] required)
        {
            var s = new Dictionary<string, object>
            {
                ["type"] = "object",
                ["properties"] = properties
            };
            if (required != null && required.Length > 0)
                s["required"] = required.Cast<object>().ToList();
            return s;
        }

        private static Dictionary<string, object> Prop(string type, string description)
        {
            return new Dictionary<string, object>
            {
                ["type"] = type,
                ["description"] = description
            };
        }

        private static Dictionary<string, object> ArrayProp(string itemType, string description)
        {
            return new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["type"] = itemType },
                ["description"] = description
            };
        }
    }
}
