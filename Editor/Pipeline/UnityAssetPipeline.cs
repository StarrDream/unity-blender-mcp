using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityBlenderMcp.Editor.Blender;
using UnityBlenderMcp.Editor.Config;
using UnityBlenderMcp.Editor.Server;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Pipeline
{
    /// <summary>
    /// End-to-end orchestrator:
    /// Headless Blender export (.fbx + textures + PBR/animation manifest)
    ///   -> Unity AssetDatabase import
    ///   -> Render Pipeline detection (Built-in / URP / HDRP)
    ///   -> Texture NormalMap + MetallicSmoothness/MaskMap packing
    ///   -> Pipeline-native Material generation
    ///   -> FBX ModelImporter rig/material/clip configuration
    ///   -> Automatic AnimatorController state machine generation
    ///   -> Prefab assembly & optional active scene placement
    /// </summary>
    public static class UnityAssetPipeline
    {
        public static Dictionary<string, object> ExportFromBlenderAndAssemble(Dictionary<string, object> args)
        {
            var settings = UnityBlenderMcpSettings.Instance;

            string rawName = MiniJson.GetString(args, "asset_name", "GeneratedModel");
            string assetName = SanitizeAssetName(rawName);
            string rawFolder = MiniJson.GetString(args, "output_folder", settings.defaultOutputFolder);
            string baseFolder = NormalizeExportOutputFolder(rawFolder);

            if (settings.restrictOutputToRoot)
            {
                string allowedRoot = UnityBlenderMcpSettings.NormalizeOutputFolder(settings.defaultOutputFolder);
                if (!baseFolder.Equals(allowedRoot, StringComparison.OrdinalIgnoreCase) &&
                    !baseFolder.StartsWith(allowedRoot + "/", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Output folder '{baseFolder}' is outside allowed root '{allowedRoot}' (restrictOutputToRoot is enabled in Settings).");
                }
            }

            string assetRoot = $"{baseFolder}/{assetName}";
            string texturesFolder = $"{assetRoot}/Textures";
            string materialsFolder = $"{assetRoot}/Materials";
            string animationsFolder = $"{assetRoot}/Animations";
            string prefabsFolder = $"{assetRoot}/Prefabs";

            string fbxAssetPath = $"{assetRoot}/{assetName}.fbx";
            string fbxDiskPath = Path.GetFullPath(fbxAssetPath);
            string texturesDiskPath = Path.GetFullPath(texturesFolder);
            string blendBackupPath = settings.keepBlendSourceBackup
                ? Path.Combine(UnityBlenderMcpSettings.GetBlenderWorkspaceDir(), "Sources", $"{assetName}.blend")
                : null;

            bool bakeProcedural = MiniJson.GetBool(args, "bake_procedural_materials", settings.autoBakeProceduralTextures);
            int bakeResolution = MiniJson.GetInt(args, "bake_resolution", settings.defaultBakeResolution);
            bool exportAnimations = MiniJson.GetBool(args, "export_animations", true);
            bool applyTransforms = MiniJson.GetBool(args, "apply_transforms", true);
            bool autoUvMissing = MiniJson.GetBool(args, "auto_uv_missing", settings.autoUvMissing);
            bool autoBuildAnimator = MiniJson.GetBool(args, "auto_build_animator", settings.autoBuildAnimator);
            bool createPrefab = MiniJson.GetBool(args, "create_prefab", settings.autoCreatePrefab);
            bool spawnInScene = MiniJson.GetBool(args, "spawn_in_scene", settings.autoSpawnInScene);
            string rigOverride = MiniJson.GetString(args, "rig_type", "");
            if (string.IsNullOrWhiteSpace(rigOverride) &&
                !string.Equals(settings.defaultRigType, "auto", StringComparison.OrdinalIgnoreCase))
            {
                rigOverride = settings.defaultRigType;
            }
            string customShader = MiniJson.GetString(args, "shader_name", "");
            string colliderType = MiniJson.GetString(args, "collider_type", settings.defaultColliderType);
            int targetMaxTris = MiniJson.GetInt(
                args,
                "target_max_triangles",
                settings.autoDecimateOverBudget && settings.maxPolycountWarning > 0 ? settings.maxPolycountWarning : 0);
            int timeoutMs = settings.GetToolTimeoutMs(args.ContainsKey("timeout_sec") ? MiniJson.GetInt(args, "timeout_sec", -1) : -1);
            var animatorSpec = MiniJson.GetDict(args, "animator_spec");
            var objectNames = MiniJson.GetStringList(args, "object_names");

            // Step 1: Run headless Blender export
            var blenderParams = new Dictionary<string, object>
            {
                ["fbx_path"] = fbxDiskPath,
                ["textures_dir"] = texturesDiskPath,
                ["blend_backup_path"] = blendBackupPath ?? "",
                ["apply_transforms"] = applyTransforms,
                ["auto_uv_missing"] = autoUvMissing,
                ["bake_procedural_materials"] = bakeProcedural,
                ["bake_resolution"] = bakeResolution,
                ["export_animations"] = exportAnimations,
                ["target_max_triangles"] = Math.Max(0, targetMaxTris)
            };
            if (objectNames != null && objectNames.Count > 0)
                blenderParams["object_names"] = objectNames.Cast<object>().ToList();

            var exportManifest = BlenderProcessManager.CallRpc("export_for_unity", blenderParams, timeoutMs: timeoutMs);

            // Step 2: Execute Unity Editor import + assembly on Unity's main thread
            return MainThreadDispatcher.InvokeSync(() =>
            {
                // Refresh FIRST so Unity discovers the FBX and any Textures written by Blender
                // before any asset creation (prevents AssetDatabase.CreateFolder "Folder 1/2/3" duplicates).
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

                MaterialPipelineBuilder.EnsureAssetFolderExists(assetRoot);
                MaterialPipelineBuilder.EnsureAssetFolderExists(materialsFolder);

                var pipeline = RenderPipelineDetector.Detect();
                string pipelineName = RenderPipelineDetector.GetDisplayName(pipeline);

                // Step 3: Build pipeline-native Materials + pack textures
                var materialMap = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
                var createdMaterialPaths = new List<object>();

                var materialsList = MiniJson.GetList(exportManifest, "materials");
                if (materialsList != null)
                {
                    foreach (var mObj in materialsList)
                    {
                        if (!(mObj is Dictionary<string, object> mDict)) continue;
                        string matName = MiniJson.GetString(mDict, "name", "Material");
                        string safeMat = SanitizeAssetName(matName);
                        string matPath = $"{materialsFolder}/{safeMat}.mat";

                        Material mat = null;
                        if (settings.protectExistingMaterials)
                            mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);

                        if (mat == null)
                        {
                            mat = MaterialPipelineBuilder.BuildOrUpdateMaterial(
                                matPath,
                                mDict,
                                texturesFolder,
                                pipeline,
                                customShader);
                        }

                        materialMap[matName] = mat;
                        if (!string.Equals(safeMat, matName, StringComparison.OrdinalIgnoreCase))
                            materialMap[safeMat] = mat;
                        createdMaterialPaths.Add(matPath);
                    }
                }

                // Ensure at least one pipeline-native default material if Blender mesh had no materials
                if (materialMap.Count == 0)
                {
                    string defaultMatPath = $"{materialsFolder}/{assetName}_Default.mat";
                    var defaultSpec = new Dictionary<string, object>
                    {
                        ["base_color"] = new List<object> { 0.8, 0.8, 0.8, 1.0 },
                        ["metallic"] = 0.0,
                        ["roughness"] = 0.5
                    };
                    var defaultMat = MaterialPipelineBuilder.BuildOrUpdateMaterial(
                        defaultMatPath, defaultSpec, texturesFolder, pipeline, customShader);
                    materialMap[defaultMat.name] = defaultMat;
                    materialMap["Default-Material"] = defaultMat;
                    materialMap["No Name"] = defaultMat;
                    createdMaterialPaths.Add(defaultMatPath);
                }

                AssetDatabase.SaveAssets();

                // Step 4: Configure FBX ModelImporter (rig, remapped materials, animation loop clips)
                string rigType = !string.IsNullOrWhiteSpace(rigOverride)
                    ? rigOverride
                    : MiniJson.GetString(exportManifest, "rig_type", "None");
                var animManifest = MiniJson.GetList(exportManifest, "animations");

                var importedClips = FbxImportConfigurator.ConfigureAndReimport(
                    fbxAssetPath,
                    rigType,
                    materialMap,
                    animManifest);

                // Step 5: Automatically build AnimatorController state machine if animations exist
                AnimatorController animatorController = null;
                string controllerAssetPath = null;
                if ((autoBuildAnimator && importedClips.Count > 0) || (animatorSpec != null && animatorSpec.Count > 0))
                {
                    MaterialPipelineBuilder.EnsureAssetFolderExists(animationsFolder);
                    controllerAssetPath = $"{animationsFolder}/{assetName}.controller";
                    animatorController = AnimatorControllerBuilder.BuildAutoController(
                        controllerAssetPath,
                        importedClips,
                        animatorSpec);
                }

                // Step 6: Assemble ready-to-use Prefab
                GameObject prefabAsset = null;
                string prefabAssetPath = null;
                if (createPrefab)
                {
                    MaterialPipelineBuilder.EnsureAssetFolderExists(prefabsFolder);
                    prefabAssetPath = $"{prefabsFolder}/{assetName}.prefab";
                    prefabAsset = PrefabAssembler.CreateOrUpdatePrefab(
                        fbxAssetPath,
                        prefabAssetPath,
                        materialMap,
                        animatorController,
                        colliderType);
                }

                // Step 7: Optionally spawn directly into the active Unity scene
                string spawnedObjectName = null;
                if (spawnInScene)
                {
                    float[] posArr = MiniJson.GetFloatArray(args, "position", new[] { 0f, 0f, 0f });
                    float[] rotArr = MiniJson.GetFloatArray(args, "rotation", new[] { 0f, 0f, 0f });
                    float[] sclArr = MiniJson.GetFloatArray(args, "scale", new[] { 1f, 1f, 1f });

                    Vector3 pos = new Vector3(
                        posArr.Length > 0 ? posArr[0] : 0f,
                        posArr.Length > 1 ? posArr[1] : 0f,
                        posArr.Length > 2 ? posArr[2] : 0f);
                    Vector3 rot = new Vector3(
                        rotArr.Length > 0 ? rotArr[0] : 0f,
                        rotArr.Length > 1 ? rotArr[1] : 0f,
                        rotArr.Length > 2 ? rotArr[2] : 0f);
                    Vector3 scl = new Vector3(
                        sclArr.Length > 0 ? sclArr[0] : 1f,
                        sclArr.Length > 1 ? sclArr[1] : 1f,
                        sclArr.Length > 2 ? sclArr[2] : 1f);

                    var targetAsset = prefabAsset != null
                        ? prefabAsset
                        : AssetDatabase.LoadAssetAtPath<GameObject>(fbxAssetPath);
                    if (targetAsset != null)
                    {
                        bool reuseExisting = MiniJson.GetBool(args, "replace_existing", settings.reuseExistingSceneInstance);
                        bool explicitTransform = args.ContainsKey("position") || args.ContainsKey("rotation") || args.ContainsKey("scale");
                        var spawned = PrefabAssembler.SpawnInActiveScene(
                            targetAsset, pos, rot, scl, assetName, MiniJson.GetString(args, "parent_path"),
                            selectAndFrame: true, reuseExisting: reuseExisting, applyTransformOnReuse: explicitTransform);
                        spawnedObjectName = spawned.name;
                    }
                }

                AssetDatabase.SaveAssets();

                int triCount = MiniJson.GetInt(exportManifest, "triangle_count", 0);
                int vertCount = MiniJson.GetInt(exportManifest, "vertex_count", 0);
                var warnings = new List<object>();
                var blenderWarnings = MiniJson.GetList(exportManifest, "warnings");
                if (blenderWarnings != null)
                    warnings.AddRange(blenderWarnings);

                if (settings.maxPolycountWarning > 0 && triCount > settings.maxPolycountWarning)
                {
                    string warnMsg =
                        $"High polycount notice: {triCount:N0} triangles exceeds warning threshold ({settings.maxPolycountWarning:N0}). Model was exported intact (non-blocking). Pass target_max_triangles to decimate if needed.";
                    warnings.Add(warnMsg);
                    McpHttpServer.AddLog(warnMsg, "INFO");
                }

                return new Dictionary<string, object>
                {
                    ["success"] = true,
                    ["asset_name"] = assetName,
                    ["render_pipeline"] = pipelineName,
                    ["fbx_asset_path"] = fbxAssetPath,
                    ["blend_source_path"] = blendBackupPath ?? "",
                    ["vertex_count"] = vertCount,
                    ["triangle_count"] = triCount,
                    ["materials"] = createdMaterialPaths,
                    ["rig_type"] = rigType,
                    ["animation_clips"] = importedClips.Select(c => (object)c.name).ToList(),
                    ["animator_controller_path"] = controllerAssetPath,
                    ["prefab_asset_path"] = prefabAssetPath,
                    ["spawned_scene_object"] = spawnedObjectName,
                    ["warnings"] = warnings
                };
            }, timeoutMs: timeoutMs);
        }

        private static string NormalizeExportOutputFolder(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Assets/GeneratedModels";
            string cleaned = raw.Trim().Replace('\\', '/').TrimEnd('/');
            if (cleaned.Contains(".."))
                return "Assets/GeneratedModels";
            if (cleaned.Equals("Assets", StringComparison.OrdinalIgnoreCase) ||
                cleaned.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                return cleaned;
            }
            return "Assets/" + cleaned.TrimStart('/');
        }

        public static string SanitizeAssetName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "GeneratedModel";
            var chars = raw.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '-')
                    chars[i] = '_';
            }
            string s = new string(chars).Trim('_');
            return string.IsNullOrEmpty(s) ? "GeneratedModel" : s;
        }
    }
}
