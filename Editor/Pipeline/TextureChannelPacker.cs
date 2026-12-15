using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Pipeline
{
    /// <summary>
    /// Configures Unity TextureImporter settings (NormalMap, Linear/sRGB) and converts
    /// Blender PBR maps (Metallic + Roughness + AO) into Unity-native packed maps:
    /// - Built-in / URP: _MetallicSmoothness.png (R = Metallic, A = 1 - Roughness)
    /// - HDRP:           _MaskMap.png (R = Metallic, G = AO, B = 0, A = 1 - Roughness)
    /// </summary>
    public static class TextureChannelPacker
    {
        public static void ConfigureNormalMapImporter(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null) return;

            bool dirty = false;
            if (importer.textureType != TextureImporterType.NormalMap)
            {
                importer.textureType = TextureImporterType.NormalMap;
                dirty = true;
            }
            if (importer.sRGBTexture)
            {
                importer.sRGBTexture = false;
                dirty = true;
            }
            if (dirty)
                importer.SaveAndReimport();
        }

        public static void ConfigureLinearMapImporter(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null) return;

            bool dirty = false;
            if (importer.textureType != TextureImporterType.Default)
            {
                importer.textureType = TextureImporterType.Default;
                dirty = true;
            }
            if (importer.sRGBTexture)
            {
                importer.sRGBTexture = false;
                dirty = true;
            }
            if (dirty)
                importer.SaveAndReimport();
        }

        /// <summary>
        /// Packs Blender Metallic / Roughness / AO images into a Unity-compatible packed PNG
        /// and returns its Unity asset path (e.g. Assets/.../Textures/Mat_MetallicSmoothness.png).
        /// </summary>
        public static string PackMetallicRoughnessMap(
            string materialName,
            string texturesAssetFolder,
            string metallicAssetPath,
            string roughnessAssetPath,
            string aoAssetPath,
            float fallbackMetallic,
            float fallbackRoughness,
            UnityRenderPipelineKind pipeline)
        {
            if (string.IsNullOrEmpty(metallicAssetPath) &&
                string.IsNullOrEmpty(roughnessAssetPath) &&
                (pipeline != UnityRenderPipelineKind.HDRP || string.IsNullOrEmpty(aoAssetPath)))
            {
                return null;
            }

            Texture2D metalTex = LoadRawTextureFromAssetPath(metallicAssetPath);
            Texture2D roughTex = LoadRawTextureFromAssetPath(roughnessAssetPath);
            Texture2D aoTex = LoadRawTextureFromAssetPath(aoAssetPath);

            try
            {
                int width = 0;
                int height = 0;
                foreach (var tex in new[] { metalTex, roughTex, aoTex })
                {
                    if (tex != null)
                    {
                        width = Math.Max(width, tex.width);
                        height = Math.Max(height, tex.height);
                    }
                }
                if (width == 0 || height == 0)
                    return null;

                var packed = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
                var pixels = new Color32[width * height];

                byte defaultMetal = (byte)Mathf.RoundToInt(Mathf.Clamp01(fallbackMetallic) * 255f);
                byte defaultSmooth = (byte)Mathf.RoundToInt(Mathf.Clamp01(1f - fallbackRoughness) * 255f);

                for (int y = 0; y < height; y++)
                {
                    float v = (y + 0.5f) / height;
                    for (int x = 0; x < width; x++)
                    {
                        float u = (x + 0.5f) / width;

                        byte r = metalTex != null
                            ? (byte)Mathf.RoundToInt(Mathf.Clamp01(SampleLuminance(metalTex, u, v)) * 255f)
                            : defaultMetal;

                        byte g = pipeline == UnityRenderPipelineKind.HDRP
                            ? (aoTex != null
                                ? (byte)Mathf.RoundToInt(Mathf.Clamp01(SampleLuminance(aoTex, u, v)) * 255f)
                                : (byte)255)
                            : (byte)0;

                        byte a = roughTex != null
                            ? (byte)Mathf.RoundToInt(Mathf.Clamp01(1f - SampleLuminance(roughTex, u, v)) * 255f)
                            : defaultSmooth;

                        pixels[y * width + x] = new Color32(r, g, 0, a);
                    }
                }

                packed.SetPixels32(pixels);
                packed.Apply(false, false);

                string safeMat = SanitizeFileName(materialName);
                string suffix = pipeline == UnityRenderPipelineKind.HDRP ? "MaskMap" : "MetallicSmoothness";
                string outAssetPath = $"{texturesAssetFolder.TrimEnd('/')}/{safeMat}_{suffix}.png";
                string outDiskPath = Path.GetFullPath(outAssetPath);

                string dir = Path.GetDirectoryName(outDiskPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllBytes(outDiskPath, packed.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(packed);

                AssetDatabase.ImportAsset(outAssetPath, ImportAssetOptions.ForceUpdate);
                ConfigureLinearMapImporter(outAssetPath);
                return outAssetPath;
            }
            finally
            {
                if (metalTex != null) UnityEngine.Object.DestroyImmediate(metalTex);
                if (roughTex != null) UnityEngine.Object.DestroyImmediate(roughTex);
                if (aoTex != null) UnityEngine.Object.DestroyImmediate(aoTex);
            }
        }

        private static Texture2D LoadRawTextureFromAssetPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            string diskPath = Path.GetFullPath(assetPath);
            if (!File.Exists(diskPath)) return null;

            byte[] bytes = File.ReadAllBytes(diskPath);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            if (ImageConversion.LoadImage(tex, bytes, false))
                return tex;

            UnityEngine.Object.DestroyImmediate(tex);
            return null;
        }

        private static float SampleLuminance(Texture2D tex, float u, float v)
        {
            Color c = tex.GetPixelBilinear(u, v);
            return c.r;
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Material";
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '-')
                    chars[i] = '_';
            }
            return new string(chars);
        }
    }
}
