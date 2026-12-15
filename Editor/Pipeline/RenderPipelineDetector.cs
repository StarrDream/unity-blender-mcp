using UnityEngine;
using UnityEngine.Rendering;

namespace UnityBlenderMcp.Editor.Pipeline
{
    public enum UnityRenderPipelineKind
    {
        BuiltIn,
        URP,
        HDRP,
        Custom
    }

    /// <summary>
    /// Detects the active render pipeline (Built-in, URP, HDRP) without requiring compile-time
    /// assembly references to URP/HDRP packages. Compatible with Unity 2022.3 LTS and Unity 6.
    /// </summary>
    public static class RenderPipelineDetector
    {
        public static RenderPipelineAsset GetActivePipelineAsset()
        {
            RenderPipelineAsset asset = QualitySettings.renderPipeline;
            if (asset != null)
                return asset;

#if UNITY_6000_0_OR_NEWER
            return GraphicsSettings.defaultRenderPipeline;
#else
            return GraphicsSettings.renderPipelineAsset;
#endif
        }

        public static UnityRenderPipelineKind Detect()
        {
            var asset = GetActivePipelineAsset();
            if (asset == null)
                return UnityRenderPipelineKind.BuiltIn;

            string typeName = asset.GetType().FullName ?? asset.GetType().Name;
            if (typeName.IndexOf("Universal", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                typeName.IndexOf("URP", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return UnityRenderPipelineKind.URP;

            if (typeName.IndexOf("HDRenderPipeline", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                typeName.IndexOf("HighDefinition", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return UnityRenderPipelineKind.HDRP;

            return UnityRenderPipelineKind.Custom;
        }

        public static string GetDisplayName(UnityRenderPipelineKind kind)
        {
            switch (kind)
            {
                case UnityRenderPipelineKind.BuiltIn: return "Built-in RP";
                case UnityRenderPipelineKind.URP: return "URP (Universal Render Pipeline)";
                case UnityRenderPipelineKind.HDRP: return "HDRP (High Definition Render Pipeline)";
                default: return "Custom SRP";
            }
        }

        public static Shader GetDefaultLitShader(UnityRenderPipelineKind kind)
        {
            Shader shader = null;
            switch (kind)
            {
                case UnityRenderPipelineKind.URP:
                    shader = Shader.Find("Universal Render Pipeline/Lit")
                             ?? Shader.Find("Universal Render Pipeline/Simple Lit");
                    break;
                case UnityRenderPipelineKind.HDRP:
                    shader = Shader.Find("HDRP/Lit");
                    break;
                case UnityRenderPipelineKind.BuiltIn:
                default:
                    shader = Shader.Find("Standard");
                    break;
            }

            return shader ?? Shader.Find("Standard") ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("HDRP/Lit");
        }
    }
}
