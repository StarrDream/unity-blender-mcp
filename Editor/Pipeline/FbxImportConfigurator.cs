using System;
using System.Collections.Generic;
using System.Linq;
using UnityBlenderMcp.Editor.Server;
using UnityEditor;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Pipeline
{
    /// <summary>
    /// Configures Unity's ModelImporter for exported Blender FBX files:
    /// - Sets Rig AnimationType (None / Generic / Humanoid)
    /// - Remaps embedded FBX material names to pipeline-native Unity .mat assets
    /// - Configures per-clip loopTime flags based on Blender manifest or naming conventions
    /// </summary>
    public static class FbxImportConfigurator
    {
        public static List<AnimationClip> ConfigureAndReimport(
            string fbxAssetPath,
            string rigType,
            Dictionary<string, Material> materialMap,
            List<object> animationsManifest)
        {
            var importer = AssetImporter.GetAtPath(fbxAssetPath) as ModelImporter;
            if (importer == null)
                throw new InvalidOperationException($"ModelImporter not found for FBX asset: {fbxAssetPath}");

            importer.globalScale = 1f;
            importer.useFileScale = true;
            importer.importBlendShapes = true;
            importer.indexFormat = ModelImporterIndexFormat.Auto;
            importer.importNormals = ModelImporterNormals.Import;
            importer.importTangents = ModelImporterTangents.CalculateMikk;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;

            string rt = (rigType ?? "None").ToLowerInvariant();
            if (rt == "humanoid")
                importer.animationType = ModelImporterAnimationType.Human;
            else if (rt == "generic")
                importer.animationType = ModelImporterAnimationType.Generic;
            else
                importer.animationType = ModelImporterAnimationType.None;

            // Remap FBX materials to our generated pipeline-native Materials
            if (materialMap != null && materialMap.Count > 0)
            {
                foreach (var kv in materialMap)
                {
                    if (kv.Value == null) continue;
                    var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key);
                    importer.AddRemap(id, kv.Value);
                }
            }

            // Build lookup for animation loop hints
            var loopHints = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (animationsManifest != null)
            {
                foreach (var item in animationsManifest)
                {
                    if (item is Dictionary<string, object> d)
                    {
                        string clipName = MiniJson.GetString(d, "name");
                        if (!string.IsNullOrEmpty(clipName))
                            loopHints[clipName] = MiniJson.GetBool(d, "loop", ShouldAutoLoop(clipName));
                    }
                }
            }

            // First reimport so Unity discovers defaultClipAnimations
            importer.SaveAndReimport();

            // Configure loop flags on discovered clips (deduplicating names after stripping Armature| prefix)
            var defaultClips = importer.defaultClipAnimations;
            if (defaultClips != null && defaultClips.Length > 0)
            {
                var configured = new ModelImporterClipAnimation[defaultClips.Length];
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < defaultClips.Length; i++)
                {
                    var clip = defaultClips[i];
                    string cleanName = CleanClipName(clip.name);
                    string uniqueName = cleanName;
                    int suffix = 1;
                    while (!usedNames.Add(uniqueName))
                    {
                        uniqueName = $"{cleanName}_{suffix}";
                        suffix++;
                    }
                    clip.name = uniqueName;
                    clip.loopTime = ResolveLoopHint(cleanName, clip.takeName, loopHints);
                    configured[i] = clip;
                }
                importer.clipAnimations = configured;
                importer.SaveAndReimport();
            }

            return LoadImportedClips(fbxAssetPath);
        }

        public static List<AnimationClip> LoadImportedClips(string fbxAssetPath)
        {
            var clips = new List<AnimationClip>();
            var allAssets = AssetDatabase.LoadAllAssetsAtPath(fbxAssetPath);
            if (allAssets == null) return clips;

            foreach (var obj in allAssets)
            {
                if (obj is AnimationClip clip && !clip.name.StartsWith("__preview__", StringComparison.OrdinalIgnoreCase))
                    clips.Add(clip);
            }
            return clips;
        }

        private static string CleanClipName(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return "Clip";
            int pipe = rawName.LastIndexOf('|');
            if (pipe >= 0 && pipe < rawName.Length - 1)
                return rawName.Substring(pipe + 1);
            return rawName;
        }

        private static bool ResolveLoopHint(string cleanName, string takeName, Dictionary<string, bool> hints)
        {
            if (hints.TryGetValue(cleanName, out bool hint)) return hint;
            if (!string.IsNullOrEmpty(takeName) && hints.TryGetValue(takeName, out bool takeHint)) return takeHint;
            foreach (var kv in hints)
            {
                if (cleanName.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return kv.Value;
            }
            return ShouldAutoLoop(cleanName);
        }

        private static bool ShouldAutoLoop(string clipName)
        {
            if (string.IsNullOrEmpty(clipName)) return false;
            string lower = clipName.ToLowerInvariant();
            string[] loopKeywords = { "idle", "walk", "run", "loop", "breathe", "swim", "fly", "patrol", "hover", "spin" };
            return loopKeywords.Any(k => lower.Contains(k));
        }
    }
}
