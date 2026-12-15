using System;
using System.Collections.Generic;
using System.IO;
using UnityBlenderMcp.Editor.Server;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityBlenderMcp.Editor.Pipeline
{
    /// <summary>
    /// Creates and configures Unity Materials adapted automatically to Built-in, URP, or HDRP
    /// (or any explicit custom shader specified by the AI).
    /// </summary>
    public static class MaterialPipelineBuilder
    {
        public static Material BuildOrUpdateMaterial(
            string materialAssetPath,
            Dictionary<string, object> spec,
            string texturesAssetFolder,
            UnityRenderPipelineKind pipeline,
            string customShaderName = null)
        {
            EnsureAssetFolderExists(Path.GetDirectoryName(materialAssetPath)?.Replace('\\', '/'));

            Shader shader = !string.IsNullOrWhiteSpace(customShaderName)
                ? Shader.Find(customShaderName)
                : RenderPipelineDetector.GetDefaultLitShader(pipeline);

            if (shader == null)
                shader = RenderPipelineDetector.GetDefaultLitShader(pipeline);

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(materialAssetPath);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, materialAssetPath);
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }

            ApplyMaterialSpec(mat, spec, texturesAssetFolder, pipeline);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        public static void ApplyMaterialSpec(
            Material mat,
            Dictionary<string, object> spec,
            string texturesAssetFolder,
            UnityRenderPipelineKind pipeline)
        {
            if (mat == null || spec == null) return;

            float[] bcArr = MiniJson.GetFloatArray(spec, "base_color", new[] { 1f, 1f, 1f, 1f });
            Color baseColor = new Color(
                bcArr.Length > 0 ? bcArr[0] : 1f,
                bcArr.Length > 1 ? bcArr[1] : 1f,
                bcArr.Length > 2 ? bcArr[2] : 1f,
                bcArr.Length > 3 ? bcArr[3] : MiniJson.GetFloat(spec, "alpha", 1f)
            );

            float metallic = Mathf.Clamp01(MiniJson.GetFloat(spec, "metallic", 0f));
            float roughness = spec.ContainsKey("roughness")
                ? Mathf.Clamp01(MiniJson.GetFloat(spec, "roughness", 0.5f))
                : 1f - Mathf.Clamp01(MiniJson.GetFloat(spec, "smoothness", 0.5f));
            float smoothness = Mathf.Clamp01(1f - roughness);

            float[] emArr = MiniJson.GetFloatArray(spec, "emission_color", new[] { 0f, 0f, 0f });
            float emStrength = Mathf.Max(0f, MiniJson.GetFloat(spec, "emission_strength", 0f));
            Color emissionColor = new Color(
                emArr.Length > 0 ? emArr[0] : 0f,
                emArr.Length > 1 ? emArr[1] : 0f,
                emArr.Length > 2 ? emArr[2] : 0f,
                1f
            );

            string renderMode = MiniJson.GetString(spec, "render_mode", "Opaque");
            float alphaCutoff = Mathf.Clamp01(MiniJson.GetFloat(spec, "alpha_cutoff", 0.5f));
            bool doubleSided = MiniJson.GetBool(spec, "double_sided", false);

            var textures = MiniJson.GetDict(spec, "textures");
            string albedoPath = ResolveTexturePath(textures, "albedo", texturesAssetFolder);
            string normalPath = ResolveTexturePath(textures, "normal", texturesAssetFolder);
            string metallicPath = ResolveTexturePath(textures, "metallic", texturesAssetFolder);
            string roughnessPath = ResolveTexturePath(textures, "roughness", texturesAssetFolder);
            string aoPath = ResolveTexturePath(textures, "ao", texturesAssetFolder)
                            ?? ResolveTexturePath(textures, "occlusion", texturesAssetFolder);
            string emissionPath = ResolveTexturePath(textures, "emission", texturesAssetFolder);

            if (!string.IsNullOrEmpty(normalPath))
                TextureChannelPacker.ConfigureNormalMapImporter(normalPath);

            // Pack Metallic + Roughness (+ AO for HDRP) into Unity's native combined map
            string packedMapPath = TextureChannelPacker.PackMetallicRoughnessMap(
                mat.name,
                texturesAssetFolder,
                metallicPath,
                roughnessPath,
                aoPath,
                metallic,
                roughness,
                pipeline);

            Texture2D albedoTex = LoadTex(albedoPath);
            Texture2D normalTex = LoadTex(normalPath);
            Texture2D packedTex = LoadTex(packedMapPath);
            Texture2D aoTex = LoadTex(aoPath);
            Texture2D emissionTex = LoadTex(emissionPath);

            switch (pipeline)
            {
                case UnityRenderPipelineKind.URP:
                    ApplyUrpLit(mat, baseColor, metallic, smoothness, emissionColor, emStrength,
                        renderMode, alphaCutoff, doubleSided, albedoTex, normalTex, packedTex, aoTex, emissionTex);
                    break;
                case UnityRenderPipelineKind.HDRP:
                    ApplyHdrpLit(mat, baseColor, metallic, smoothness, emissionColor, emStrength,
                        renderMode, alphaCutoff, doubleSided, albedoTex, normalTex, packedTex, emissionTex);
                    break;
                case UnityRenderPipelineKind.BuiltIn:
                default:
                    ApplyBuiltInStandard(mat, baseColor, metallic, smoothness, emissionColor, emStrength,
                        renderMode, alphaCutoff, doubleSided, albedoTex, normalTex, packedTex, aoTex, emissionTex);
                    break;
            }

            // Apply any extra explicit shader properties provided by AI (e.g. for custom shaders)
            var extraProps = MiniJson.GetDict(spec, "shader_properties");
            if (extraProps != null)
            {
                foreach (var kv in extraProps)
                {
                    if (!mat.HasProperty(kv.Key)) continue;
                    if (kv.Value is double d) mat.SetFloat(kv.Key, (float)d);
                    else if (kv.Value is long l) mat.SetFloat(kv.Key, l);
                    else if (kv.Value is bool b) mat.SetFloat(kv.Key, b ? 1f : 0f);
                    else if (kv.Value is List<object> arr && arr.Count >= 3)
                    {
                        var floats = MiniJson.GetFloatArray(extraProps, kv.Key);
                        if (floats != null && floats.Length >= 4)
                            mat.SetColor(kv.Key, new Color(floats[0], floats[1], floats[2], floats[3]));
                        else if (floats != null && floats.Length == 3)
                            mat.SetColor(kv.Key, new Color(floats[0], floats[1], floats[2], 1f));
                    }
                    else if (kv.Value is string texAssetPath)
                    {
                        var t = LoadTex(texAssetPath);
                        if (t != null) mat.SetTexture(kv.Key, t);
                    }
                }
            }
        }

        private static void ApplyUrpLit(
            Material mat, Color baseColor, float metallic, float smoothness,
            Color emissionColor, float emStrength, string renderMode, float alphaCutoff, bool doubleSided,
            Texture2D albedoTex, Texture2D normalTex, Texture2D packedTex, Texture2D aoTex, Texture2D emissionTex)
        {
            SetColorIf(mat, "_BaseColor", baseColor);
            SetColorIf(mat, "_Color", baseColor);
            if (albedoTex != null)
            {
                SetTexIf(mat, "_BaseMap", albedoTex);
                SetTexIf(mat, "_MainTex", albedoTex);
            }

            SetFloatIf(mat, "_Metallic", packedTex != null ? 1f : metallic);
            SetFloatIf(mat, "_Smoothness", packedTex != null ? 1f : smoothness);
            SetFloatIf(mat, "_SmoothnessTextureChannel", 0f); // Metallic Alpha

            if (packedTex != null)
            {
                SetTexIf(mat, "_MetallicGlossMap", packedTex);
                mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            }
            else
            {
                mat.DisableKeyword("_METALLICSPECGLOSSMAP");
            }

            if (normalTex != null)
            {
                SetTexIf(mat, "_BumpMap", normalTex);
                SetFloatIf(mat, "_BumpScale", 1f);
                mat.EnableKeyword("_NORMALMAP");
            }

            if (aoTex != null)
            {
                SetTexIf(mat, "_OcclusionMap", aoTex);
                SetFloatIf(mat, "_OcclusionStrength", 1f);
                mat.EnableKeyword("_OCCLUSIONMAP");
            }

            ConfigureEmission(mat, "_EmissionColor", "_EmissionMap", emissionColor, emStrength, emissionTex);

            SetFloatIf(mat, "_Cull", doubleSided ? (float)CullMode.Off : (float)CullMode.Back);

            string rm = (renderMode ?? "Opaque").ToLowerInvariant();
            if (rm == "transparent")
            {
                SetFloatIf(mat, "_Surface", 1f);
                SetFloatIf(mat, "_Blend", 0f);
                SetFloatIf(mat, "_AlphaClip", 0f);
                SetFloatIf(mat, "_SrcBlend", (float)BlendMode.SrcAlpha);
                SetFloatIf(mat, "_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                SetFloatIf(mat, "_SrcBlendAlpha", (float)BlendMode.One);
                SetFloatIf(mat, "_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
                SetFloatIf(mat, "_ZWrite", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.DisableKeyword("_ALPHAMODULATE_ON");
                mat.SetShaderPassEnabled("DepthOnly", false);
                mat.SetShaderPassEnabled("ShadowCaster", false);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
            else if (rm == "cutout")
            {
                SetFloatIf(mat, "_Surface", 0f);
                SetFloatIf(mat, "_AlphaClip", 1f);
                SetFloatIf(mat, "_Cutoff", alphaCutoff);
                SetFloatIf(mat, "_SrcBlend", (float)BlendMode.One);
                SetFloatIf(mat, "_DstBlend", (float)BlendMode.Zero);
                SetFloatIf(mat, "_SrcBlendAlpha", (float)BlendMode.One);
                SetFloatIf(mat, "_DstBlendAlpha", (float)BlendMode.Zero);
                SetFloatIf(mat, "_ZWrite", 1f);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.DisableKeyword("_ALPHAMODULATE_ON");
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetShaderPassEnabled("DepthOnly", true);
                mat.SetShaderPassEnabled("ShadowCaster", true);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.renderQueue = (int)RenderQueue.AlphaTest;
            }
            else
            {
                SetFloatIf(mat, "_Surface", 0f);
                SetFloatIf(mat, "_AlphaClip", 0f);
                SetFloatIf(mat, "_SrcBlend", (float)BlendMode.One);
                SetFloatIf(mat, "_DstBlend", (float)BlendMode.Zero);
                SetFloatIf(mat, "_SrcBlendAlpha", (float)BlendMode.One);
                SetFloatIf(mat, "_DstBlendAlpha", (float)BlendMode.Zero);
                SetFloatIf(mat, "_ZWrite", 1f);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.DisableKeyword("_ALPHAMODULATE_ON");
                mat.SetShaderPassEnabled("DepthOnly", true);
                mat.SetShaderPassEnabled("ShadowCaster", true);
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.renderQueue = (int)RenderQueue.Geometry;
            }
        }

        private static void ApplyHdrpLit(
            Material mat, Color baseColor, float metallic, float smoothness,
            Color emissionColor, float emStrength, string renderMode, float alphaCutoff, bool doubleSided,
            Texture2D albedoTex, Texture2D normalTex, Texture2D maskTex, Texture2D emissionTex)
        {
            SetColorIf(mat, "_BaseColor", baseColor);
            if (albedoTex != null) SetTexIf(mat, "_BaseColorMap", albedoTex);

            SetFloatIf(mat, "_Metallic", metallic);
            SetFloatIf(mat, "_Smoothness", smoothness);
            if (maskTex != null)
            {
                SetTexIf(mat, "_MaskMap", maskTex);
                SetFloatIf(mat, "_MetallicRemapMin", 0f);
                SetFloatIf(mat, "_MetallicRemapMax", 1f);
                SetFloatIf(mat, "_SmoothnessRemapMin", 0f);
                SetFloatIf(mat, "_SmoothnessRemapMax", 1f);
                SetFloatIf(mat, "_AORemapMin", 0f);
                SetFloatIf(mat, "_AORemapMax", 1f);
                mat.EnableKeyword("_MASKMAP");
            }

            if (normalTex != null)
            {
                SetTexIf(mat, "_NormalMap", normalTex);
                SetFloatIf(mat, "_NormalScale", 1f);
                mat.EnableKeyword("_NORMALMAP");
            }

            ConfigureEmission(mat, "_EmissiveColor", "_EmissiveColorMap", emissionColor, emStrength, emissionTex);
            SetFloatIf(mat, "_DoubleSidedEnable", doubleSided ? 1f : 0f);
            SetFloatIf(mat, "_CullMode", doubleSided ? (float)CullMode.Off : (float)CullMode.Back);

            string rm = (renderMode ?? "Opaque").ToLowerInvariant();
            if (rm == "transparent")
            {
                SetFloatIf(mat, "_SurfaceType", 1f);
                SetFloatIf(mat, "_AlphaCutoffEnable", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
            else if (rm == "cutout")
            {
                SetFloatIf(mat, "_SurfaceType", 0f);
                SetFloatIf(mat, "_AlphaCutoffEnable", 1f);
                SetFloatIf(mat, "_AlphaCutoff", alphaCutoff);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.renderQueue = (int)RenderQueue.AlphaTest;
            }
            else
            {
                SetFloatIf(mat, "_SurfaceType", 0f);
                SetFloatIf(mat, "_AlphaCutoffEnable", 0f);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)RenderQueue.Geometry;
            }
        }

        private static void ApplyBuiltInStandard(
            Material mat, Color baseColor, float metallic, float smoothness,
            Color emissionColor, float emStrength, string renderMode, float alphaCutoff, bool doubleSided,
            Texture2D albedoTex, Texture2D normalTex, Texture2D packedTex, Texture2D aoTex, Texture2D emissionTex)
        {
            SetColorIf(mat, "_Color", baseColor);
            if (albedoTex != null) SetTexIf(mat, "_MainTex", albedoTex);

            SetFloatIf(mat, "_Metallic", packedTex != null ? 1f : metallic);
            SetFloatIf(mat, "_Glossiness", smoothness);
            SetFloatIf(mat, "_GlossMapScale", packedTex != null ? 1f : smoothness);
            SetFloatIf(mat, "_SmoothnessTextureChannel", 0f);

            if (packedTex != null)
            {
                SetTexIf(mat, "_MetallicGlossMap", packedTex);
                mat.EnableKeyword("_METALLICGLOSSMAP");
            }
            else
            {
                mat.DisableKeyword("_METALLICGLOSSMAP");
            }

            if (normalTex != null)
            {
                SetTexIf(mat, "_BumpMap", normalTex);
                SetFloatIf(mat, "_BumpScale", 1f);
                mat.EnableKeyword("_NORMALMAP");
            }

            if (aoTex != null)
            {
                SetTexIf(mat, "_OcclusionMap", aoTex);
                SetFloatIf(mat, "_OcclusionStrength", 1f);
            }

            ConfigureEmission(mat, "_EmissionColor", "_EmissionMap", emissionColor, emStrength, emissionTex);

            string rm = (renderMode ?? "Opaque").ToLowerInvariant();
            if (rm == "transparent")
            {
                SetFloatIf(mat, "_Mode", 3f);
                mat.SetOverrideTag("RenderType", "Transparent");
                SetFloatIf(mat, "_SrcBlend", (float)BlendMode.One);
                SetFloatIf(mat, "_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                SetFloatIf(mat, "_ZWrite", 0f);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
            else if (rm == "cutout")
            {
                SetFloatIf(mat, "_Mode", 1f);
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                SetFloatIf(mat, "_Cutoff", alphaCutoff);
                SetFloatIf(mat, "_SrcBlend", (float)BlendMode.One);
                SetFloatIf(mat, "_DstBlend", (float)BlendMode.Zero);
                SetFloatIf(mat, "_ZWrite", 1f);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = (int)RenderQueue.AlphaTest;
            }
            else
            {
                SetFloatIf(mat, "_Mode", 0f);
                mat.SetOverrideTag("RenderType", "Opaque");
                SetFloatIf(mat, "_SrcBlend", (float)BlendMode.One);
                SetFloatIf(mat, "_DstBlend", (float)BlendMode.Zero);
                SetFloatIf(mat, "_ZWrite", 1f);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = (int)RenderQueue.Geometry;
            }
        }

        private static void ConfigureEmission(
            Material mat, string colorProp, string mapProp, Color emissionColor, float emStrength, Texture2D emissionTex)
        {
            bool hasEmission = emissionTex != null ||
                               (emStrength > 0.001f && (emissionColor.r > 0.001f || emissionColor.g > 0.001f || emissionColor.b > 0.001f));
            if (hasEmission)
            {
                Color hdr = emissionColor * Mathf.Max(emStrength, emissionTex != null ? 1f : 0f);
                SetColorIf(mat, colorProp, hdr);
                if (emissionTex != null) SetTexIf(mat, mapProp, emissionTex);
                mat.EnableKeyword("_EMISSION");
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            else
            {
                mat.DisableKeyword("_EMISSION");
            }
        }

        private static string ResolveTexturePath(Dictionary<string, object> textures, string key, string texturesAssetFolder)
        {
            if (textures == null) return null;
            string val = MiniJson.GetString(textures, key);
            if (string.IsNullOrWhiteSpace(val)) return null;
            if (val.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return val;
            if (!string.IsNullOrWhiteSpace(texturesAssetFolder))
                return $"{texturesAssetFolder.TrimEnd('/')}/{val}";
            return val;
        }

        private static Texture2D LoadTex(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static void SetColorIf(Material mat, string prop, Color value)
        {
            if (mat.HasProperty(prop)) mat.SetColor(prop, value);
        }

        private static void SetFloatIf(Material mat, string prop, float value)
        {
            if (mat.HasProperty(prop)) mat.SetFloat(prop, value);
        }

        private static void SetTexIf(Material mat, string prop, Texture value)
        {
            if (mat.HasProperty(prop)) mat.SetTexture(prop, value);
        }

        /// <summary>
        /// Idempotently ensures a Unity Assets/... folder exists on disk and is recognized
        /// by AssetDatabase without ever creating duplicate "Folder 1 / Folder 2" directories.
        /// </summary>
        public static void EnsureAssetFolderExists(string assetFolderPath)
        {
            if (string.IsNullOrWhiteSpace(assetFolderPath)) return;
            assetFolderPath = assetFolderPath.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(assetFolderPath)) return;

            string diskPath = Path.GetFullPath(assetFolderPath);
            if (!Directory.Exists(diskPath))
                Directory.CreateDirectory(diskPath);

            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
    }
}
