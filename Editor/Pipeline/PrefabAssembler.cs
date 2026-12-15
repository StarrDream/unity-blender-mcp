using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Pipeline
{
    /// <summary>
    /// Assembles a ready-to-use Unity Prefab from an imported FBX, wiring pipeline-native materials,
    /// AnimatorController, optional colliders, and optional scene instantiation.
    /// </summary>
    public static class PrefabAssembler
    {
        public static GameObject CreateOrUpdatePrefab(
            string fbxAssetPath,
            string prefabAssetPath,
            Dictionary<string, Material> materialMap,
            AnimatorController animatorController,
            string colliderType = "none")
        {
            var fbxAsset = AssetDatabase.LoadAssetAtPath<GameObject>(fbxAssetPath);
            if (fbxAsset == null)
                throw new InvalidOperationException($"Could not load FBX GameObject at: {fbxAssetPath}");

            MaterialPipelineBuilder.EnsureAssetFolderExists(Path.GetDirectoryName(prefabAssetPath)?.Replace('\\', '/'));

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(fbxAsset);
            try
            {
                instance.name = Path.GetFileNameWithoutExtension(prefabAssetPath);

                // Ensure all renderer material slots point to our generated pipeline-native Materials
                if (materialMap != null && materialMap.Count > 0)
                {
                    var renderers = instance.GetComponentsInChildren<Renderer>(true);
                    foreach (var renderer in renderers)
                    {
                        var shared = renderer.sharedMaterials;
                        bool changed = false;
                        for (int i = 0; i < shared.Length; i++)
                        {
                            string slotName = shared[i] != null ? shared[i].name : "";
                            if (!string.IsNullOrEmpty(slotName) && materialMap.TryGetValue(slotName, out var mapped) && mapped != null)
                            {
                                shared[i] = mapped;
                                changed = true;
                            }
                            else if ((shared[i] == null || IsUnityFallbackMaterial(slotName)) && materialMap.Count > 0)
                            {
                                foreach (var kv in materialMap)
                                {
                                    shared[i] = kv.Value;
                                    changed = true;
                                    break;
                                }
                            }
                        }
                        if (changed)
                            renderer.sharedMaterials = shared;
                    }
                }

                // Attach Animator + AnimatorController if present
                if (animatorController != null)
                {
                    var animator = instance.GetComponent<Animator>();
                    if (animator == null)
                        animator = instance.AddComponent<Animator>();
                    animator.runtimeAnimatorController = animatorController;
                }

                // Add optional collider
                AddColliderIfRequested(instance, colliderType);

                var savedPrefab = PrefabUtility.SaveAsPrefabAsset(instance, prefabAssetPath);
                return savedPrefab;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(instance);
            }
        }

        public static GameObject SpawnInActiveScene(
            GameObject prefabOrModel,
            Vector3 position,
            Vector3 rotationEuler,
            Vector3 scale,
            string instanceName = null,
            string parentPath = null,
            bool selectAndFrame = true,
            bool reuseExisting = false,
            bool applyTransformOnReuse = false)
        {
            if (prefabOrModel == null)
                throw new ArgumentNullException(nameof(prefabOrModel));

            string targetName = !string.IsNullOrWhiteSpace(instanceName) ? instanceName : prefabOrModel.name;

            if (reuseExisting)
            {
                var existing = FindExistingSceneInstance(targetName, prefabOrModel, parentPath);
                if (existing != null)
                {
                    if (applyTransformOnReuse)
                    {
                        existing.transform.localPosition = position;
                        existing.transform.localEulerAngles = rotationEuler;
                        existing.transform.localScale = scale;
                    }
                    if (selectAndFrame)
                    {
                        Selection.activeGameObject = existing;
                        if (SceneView.lastActiveSceneView != null)
                            SceneView.lastActiveSceneView.FrameSelected();
                    }
                    return existing;
                }
            }

            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefabOrModel);
            go.name = targetName;

            if (!string.IsNullOrWhiteSpace(parentPath))
            {
                var parentObj = GameObject.Find(parentPath);
                if (parentObj != null)
                    go.transform.SetParent(parentObj.transform, false);
            }

            go.transform.localPosition = position;
            go.transform.localEulerAngles = rotationEuler;
            go.transform.localScale = scale;

            Undo.RegisterCreatedObjectUndo(go, $"Spawn {go.name} (Unity Blender MCP)");

            if (selectAndFrame)
            {
                Selection.activeGameObject = go;
                if (SceneView.lastActiveSceneView != null)
                    SceneView.lastActiveSceneView.FrameSelected();
            }

            return go;
        }

        private static GameObject FindExistingSceneInstance(string name, GameObject prefabAsset, string parentPath)
        {
            GameObject candidate = null;
            if (!string.IsNullOrWhiteSpace(parentPath))
            {
                var parent = GameObject.Find(parentPath);
                if (parent != null)
                {
                    var child = parent.transform.Find(name);
                    if (child != null) candidate = child.gameObject;
                }
            }
            if (candidate == null)
                candidate = GameObject.Find(name);

            if (candidate == null) return null;
            var src = PrefabUtility.GetCorrespondingObjectFromSource(candidate);
            return src == prefabAsset ? candidate : null;
        }

        private static bool IsUnityFallbackMaterial(string matName)
        {
            if (string.IsNullOrEmpty(matName)) return true;
            return string.Equals(matName, "Default-Material", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(matName, "Lit", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(matName, "Standard", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(matName, "No Name", StringComparison.OrdinalIgnoreCase);
        }

        private static void AddColliderIfRequested(GameObject root, string colliderType)
        {
            string ct = (colliderType ?? "none").ToLowerInvariant();
            if (ct == "none" || string.IsNullOrEmpty(ct)) return;

            if (ct == "mesh")
            {
                foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null) continue;
                    if (mf.GetComponent<Collider>() == null)
                    {
                        var mc = mf.gameObject.AddComponent<MeshCollider>();
                        mc.sharedMesh = mf.sharedMesh;
                    }
                }
                return;
            }

            Bounds bounds = CalculateHierarchyBounds(root);
            if (ct == "box")
            {
                var bc = root.GetComponent<BoxCollider>() ?? root.AddComponent<BoxCollider>();
                bc.center = root.transform.InverseTransformPoint(bounds.center);
                bc.size = bounds.size;
            }
            else if (ct == "capsule")
            {
                var cc = root.GetComponent<CapsuleCollider>() ?? root.AddComponent<CapsuleCollider>();
                cc.center = root.transform.InverseTransformPoint(bounds.center);
                cc.height = Mathf.Max(0.1f, bounds.size.y);
                cc.radius = Mathf.Max(0.05f, Mathf.Max(bounds.size.x, bounds.size.z) * 0.5f);
            }
        }

        private static Bounds CalculateHierarchyBounds(GameObject root)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
                return new Bounds(root.transform.position, Vector3.one);

            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
                b.Encapsulate(renderers[i].bounds);
            return b;
        }
    }
}
