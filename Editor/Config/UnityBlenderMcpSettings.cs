using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Config
{
    [Serializable]
    [InitializeOnLoad]
    public sealed class UnityBlenderMcpSettings
    {
        // 1. MCP Server & Network
        public bool autoStartMcpServer = true;
        public int mcpPort;
        public bool autoFallbackPort = true;
        public int toolTimeoutSeconds = 300; // 0 = unlimited (recommended for huge models / 4K bakes)
        public bool keepAliveWhenUnfocused = true;

        // 2. Headless Blender Engine
        public bool autoStartBlenderOnDemand = true;
        public int blenderDaemonPort;
        public string blenderExecutablePath = "";
        public int previewResolution = 768;
        public int previewSamples = 24;

        // 3. Output & Unity Auto-Assembly Pipeline
        public string defaultOutputFolder = "Assets/GeneratedModels";
        public string defaultColliderType = "none";   // none, box, capsule, mesh
        public string defaultRigType = "auto";        // auto, none, generic, humanoid
        public bool autoUvMissing = true;
        public bool autoBakeProceduralTextures = true;
        public int defaultBakeResolution = 1024;
        public bool autoBuildAnimator = true;
        public bool autoCreatePrefab = true;
        public bool autoSpawnInScene = true;
        public bool reuseExistingSceneInstance = true;
        public bool keepBlendSourceBackup = true;

        // 4. AI Execution Guardrails & Huge-Model Controls
        public int maxPolycountWarning = 50000;       // 0 = disabled (soft warning, never blocks)
        public bool autoDecimateOverBudget = false;   // Optional auto-decimate to maxPolycountWarning
        public bool protectExistingMaterials = false; // Keep hand-tweaked Unity .mat files on re-export
        public bool allowArbitraryPython = true;      // Enable/disable blender_execute_python
        public bool restrictOutputToRoot = false;     // Lock AI output_folder inside defaultOutputFolder

        // 5. General & Updates
        public bool verboseLogging = false;
        public bool autoCheckUpdatesOnStartup = true;

        private const string SettingsRelPath = "ProjectSettings/UnityBlenderMcpSettings.json";
        private static UnityBlenderMcpSettings _instance;
        private static string _cachedProjectRootPath;
        private static string _cachedProjectName;
        private static string _cachedPackageRootPath;

        static UnityBlenderMcpSettings()
        {
            CacheMainThreadPaths();
        }

        private static void CacheMainThreadPaths()
        {
            try
            {
                if (string.IsNullOrEmpty(_cachedProjectRootPath))
                    _cachedProjectRootPath = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                if (string.IsNullOrEmpty(_cachedProjectName))
                    _cachedProjectName = new DirectoryInfo(_cachedProjectRootPath).Name;
                if (string.IsNullOrEmpty(_cachedPackageRootPath))
                    _cachedPackageRootPath = ResolvePackageRootOnMainThread();
            }
            catch
            {
                // Fallback safely if invoked outside Unity main thread during tests
                if (string.IsNullOrEmpty(_cachedProjectRootPath))
                    _cachedProjectRootPath = Directory.GetCurrentDirectory();
                if (string.IsNullOrEmpty(_cachedProjectName))
                    _cachedProjectName = new DirectoryInfo(_cachedProjectRootPath).Name;
            }
        }

        public static string ProjectRootPath
        {
            get
            {
                if (string.IsNullOrEmpty(_cachedProjectRootPath))
                    CacheMainThreadPaths();
                return _cachedProjectRootPath;
            }
        }

        public static string ProjectName
        {
            get
            {
                if (string.IsNullOrEmpty(_cachedProjectName))
                    CacheMainThreadPaths();
                return _cachedProjectName;
            }
        }

        public static UnityBlenderMcpSettings Instance
        {
            get
            {
                if (_instance == null)
                    _instance = LoadOrCreate();
                return _instance;
            }
        }

        public static UnityBlenderMcpSettings LoadOrCreate()
        {
            string fullPath = Path.Combine(ProjectRootPath, SettingsRelPath);
            UnityBlenderMcpSettings settings = null;
            if (File.Exists(fullPath))
            {
                try
                {
                    string json = File.ReadAllText(fullPath, Encoding.UTF8);
                    settings = JsonUtility.FromJson<UnityBlenderMcpSettings>(json);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[UnityBlenderMcp] Failed to load settings, using defaults: {ex.Message}");
                }
            }

            if (settings == null)
                settings = new UnityBlenderMcpSettings();

            if (settings.mcpPort <= 0 || settings.mcpPort > 65535)
                settings.mcpPort = ComputeDeterministicPort(ProjectRootPath, 18400, 400);

            if (settings.blenderDaemonPort <= 0 || settings.blenderDaemonPort > 65535 || settings.blenderDaemonPort == settings.mcpPort)
                settings.blenderDaemonPort = ComputeDeterministicPort(ProjectRootPath + "::blender", 18800, 400);

            settings.defaultOutputFolder = NormalizeOutputFolder(settings.defaultOutputFolder);

            if (settings.defaultBakeResolution < 128)
                settings.defaultBakeResolution = 1024;
            if (settings.previewResolution < 128)
                settings.previewResolution = 768;
            if (settings.previewSamples < 1)
                settings.previewSamples = 24;
            if (settings.toolTimeoutSeconds < 0)
                settings.toolTimeoutSeconds = 300;
            if (settings.maxPolycountWarning < 0)
                settings.maxPolycountWarning = 50000;
            if (string.IsNullOrWhiteSpace(settings.defaultColliderType))
                settings.defaultColliderType = "none";
            if (string.IsNullOrWhiteSpace(settings.defaultRigType))
                settings.defaultRigType = "auto";

            if (!File.Exists(fullPath))
                settings.Save();

            return settings;
        }

        public int GetToolTimeoutMs(int overrideSeconds = -1)
        {
            int sec = overrideSeconds >= 0 ? overrideSeconds : toolTimeoutSeconds;
            if (sec <= 0)
                return System.Threading.Timeout.Infinite;
            return sec * 1000;
        }

        public void Save()
        {
            try
            {
                string fullPath = Path.Combine(ProjectRootPath, SettingsRelPath);
                string dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(fullPath, JsonUtility.ToJson(this, true), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[UnityBlenderMcp] Could not save settings: {ex.Message}");
            }
        }

        public static string GetPackageRootPath()
        {
            if (!string.IsNullOrEmpty(_cachedPackageRootPath) && Directory.Exists(_cachedPackageRootPath))
                return _cachedPackageRootPath;
            _cachedPackageRootPath = ResolvePackageRootOnMainThread();
            return _cachedPackageRootPath;
        }

        private static string ResolvePackageRootOnMainThread()
        {
            try
            {
                var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UnityBlenderMcpSettings).Assembly);
                if (pkgInfo != null && !string.IsNullOrEmpty(pkgInfo.resolvedPath))
                    return pkgInfo.resolvedPath;
            }
            catch { /* Ignore if called off main thread */ }

            // Fallback for local Assets development
            try
            {
                string[] guids = AssetDatabase.FindAssets("UnityBlenderMcpSettings t:Script");
                foreach (var guid in guids)
                {
                    string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                    string full = Path.GetFullPath(assetPath);
                    DirectoryInfo dir = new DirectoryInfo(Path.GetDirectoryName(full));
                    while (dir != null)
                    {
                        if (File.Exists(Path.Combine(dir.FullName, "package.json")))
                            return dir.FullName;
                        dir = dir.Parent;
                    }
                }
            }
            catch { /* Ignore if called off main thread */ }

            return Path.GetFullPath(Path.Combine(ProjectRootPath, "Packages", "com.starrdream.unity-blender-mcp"));
        }

        public static string GetPythonScriptsDir()
        {
            string pkgRoot = GetPackageRootPath();
            string tildeDir = Path.Combine(pkgRoot, "Python~");
            if (Directory.Exists(tildeDir))
                return tildeDir;
            return Path.Combine(pkgRoot, "Python");
        }

        public static string GetBlenderWorkspaceDir()
        {
            return Path.Combine(ProjectRootPath, "Library", "UnityBlenderMcp");
        }

        public static string NormalizeOutputFolder(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Assets/GeneratedModels";
            string cleaned = raw.Trim().Replace('\\', '/').TrimEnd('/');
            if (cleaned.Equals("Assets", StringComparison.OrdinalIgnoreCase) ||
                cleaned.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                return cleaned;
            }
            return "Assets/GeneratedModels";
        }

        public void ResetDefaults()
        {
            autoStartMcpServer = true;
            autoFallbackPort = true;
            toolTimeoutSeconds = 300;
            keepAliveWhenUnfocused = true;

            autoStartBlenderOnDemand = true;
            previewResolution = 768;
            previewSamples = 24;

            defaultOutputFolder = "Assets/GeneratedModels";
            defaultColliderType = "none";
            defaultRigType = "auto";
            autoUvMissing = true;
            autoBakeProceduralTextures = true;
            defaultBakeResolution = 1024;
            autoBuildAnimator = true;
            autoCreatePrefab = true;
            autoSpawnInScene = true;
            reuseExistingSceneInstance = true;
            keepBlendSourceBackup = true;

            maxPolycountWarning = 50000;
            autoDecimateOverBudget = false;
            protectExistingMaterials = false;
            allowArbitraryPython = true;
            restrictOutputToRoot = false;

            verboseLogging = false;
            autoCheckUpdatesOnStartup = true;
            Save();
        }

        private static int ComputeDeterministicPort(string seed, int basePort, int range)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(seed.ToLowerInvariant()));
                uint value = BitConverter.ToUInt32(hash, 0);
                return basePort + (int)(value % (uint)range);
            }
        }
    }
}
