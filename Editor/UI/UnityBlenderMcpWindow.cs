using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityBlenderMcp.Editor.Blender;
using UnityBlenderMcp.Editor.Config;
using UnityBlenderMcp.Editor.Pipeline;
using UnityBlenderMcp.Editor.Server;
using UnityEditor;
using UnityEngine;

namespace UnityBlenderMcp.Editor.UI
{
    public sealed class UnityBlenderMcpWindow : EditorWindow
    {
        private Vector2 _scrollPos;
        private Vector2 _logScrollPos;
        private bool _blenderRunningCached;
        private double _lastStatusPollTime;
        private string _statusBanner = "";

        [MenuItem("Window/Unity Blender MCP", priority = 200)]
        public static void OpenWindow()
        {
            var win = GetWindow<UnityBlenderMcpWindow>("Unity Blender MCP");
            win.minSize = new Vector2(460f, 560f);
            win.Show();
        }

        private void OnEnable()
        {
            RefreshBlenderState();
        }

        private void OnInspectorUpdate()
        {
            if (EditorApplication.timeSinceStartup - _lastStatusPollTime > 2.5)
            {
                RefreshBlenderState();
                Repaint();
            }
        }

        private void RefreshBlenderState()
        {
            _lastStatusPollTime = EditorApplication.timeSinceStartup;
            _blenderRunningCached = BlenderProcessManager.PingDaemon(250, out _);
        }

        private void OnGUI()
        {
            var settings = UnityBlenderMcpSettings.Instance;
            var rpKind = RenderPipelineDetector.Detect();

            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

            DrawHeader(rpKind);
            EditorGUILayout.Space(6);

            DrawMcpServerSection(settings);
            EditorGUILayout.Space(8);

            DrawBlenderDaemonSection(settings);
            EditorGUILayout.Space(8);

            DrawQuickClientConfigSection(settings);
            EditorGUILayout.Space(8);

            DrawPipelineSettingsSection(settings);
            EditorGUILayout.Space(8);

            DrawActivityLogSection();

            EditorGUILayout.EndScrollView();
        }

        private void DrawHeader(UnityRenderPipelineKind rpKind)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            var titleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 15 };
            EditorGUILayout.LabelField("Unity Blender MCP — AI Headless Modeling Bridge", titleStyle);
            EditorGUILayout.LabelField(
                $"Project: {UnityBlenderMcpSettings.ProjectName}   |   Pipeline: {RenderPipelineDetector.GetDisplayName(rpKind)}",
                EditorStyles.miniLabel);
            if (!string.IsNullOrEmpty(_statusBanner))
            {
                EditorGUILayout.Space(2);
                EditorGUILayout.HelpBox(_statusBanner, MessageType.Info);
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawMcpServerSection(UnityBlenderMcpSettings settings)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("1. Unity MCP Server", EditorStyles.boldLabel);

            bool running = McpHttpServer.IsRunning;
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Status:", GUILayout.Width(120));
            GUI.color = running ? new Color(0.35f, 0.9f, 0.45f) : new Color(1f, 0.55f, 0.35f);
            EditorGUILayout.LabelField(running ? $"RUNNING  ({McpHttpServer.EndpointUrl})" : "STOPPED", EditorStyles.boldLabel);
            GUI.color = Color.white;
            EditorGUILayout.EndHorizontal();

            EditorGUI.BeginChangeCheck();
            settings.mcpPort = EditorGUILayout.IntField("MCP HTTP Port", settings.mcpPort);
            settings.autoStartMcpServer = EditorGUILayout.Toggle("Auto-Start on Load", settings.autoStartMcpServer);
            if (EditorGUI.EndChangeCheck())
                settings.Save();

            EditorGUILayout.BeginHorizontal();
            if (!running)
            {
                if (GUILayout.Button("Start MCP Server", GUILayout.Height(24)))
                {
                    McpHttpServer.Start();
                    _statusBanner = McpHttpServer.IsRunning
                        ? $"MCP Server listening at {McpHttpServer.EndpointUrl}"
                        : $"Start failed: {McpHttpServer.LastError}";
                }
            }
            else
            {
                if (GUILayout.Button("Restart MCP Server", GUILayout.Height(24)))
                {
                    McpHttpServer.Stop(stopBlenderDaemon: false);
                    McpHttpServer.Start();
                    _statusBanner = $"Restarted MCP Server at {McpHttpServer.EndpointUrl}";
                }
                if (GUILayout.Button("Stop MCP Server", GUILayout.Height(24)))
                {
                    McpHttpServer.Stop(stopBlenderDaemon: false);
                    _statusBanner = "MCP Server stopped.";
                }
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }

        private void DrawBlenderDaemonSection(UnityBlenderMcpSettings settings)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("2. Headless Blender Background Daemon (Zero Manual Launch)", EditorStyles.boldLabel);

            string resolvedExe = BlenderLocator.ResolveBlenderPath(settings.blenderExecutablePath);

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Daemon Status:", GUILayout.Width(120));
            GUI.color = _blenderRunningCached ? new Color(0.35f, 0.9f, 0.45f) : new Color(0.85f, 0.85f, 0.5f);
            string ver = string.IsNullOrEmpty(BlenderProcessManager.LastBlenderVersion)
                ? ""
                : $" (Blender {BlenderProcessManager.LastBlenderVersion})";
            EditorGUILayout.LabelField(
                _blenderRunningCached
                    ? $"READY IN BACKGROUND{ver}"
                    : "STANDBY (Auto-starts silently on first AI modeling call)",
                EditorStyles.boldLabel);
            GUI.color = Color.white;
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            settings.blenderExecutablePath = EditorGUILayout.TextField(
                new GUIContent("Blender Executable", "Leave empty to auto-detect local Blender 3.6+ / 4.x installation."),
                settings.blenderExecutablePath);
            if (EditorGUI.EndChangeCheck())
                settings.Save();

            if (GUILayout.Button("Browse...", GUILayout.Width(76)))
            {
                string picked = EditorUtility.OpenFilePanel("Select Blender Executable", "", "");
                if (!string.IsNullOrEmpty(picked))
                {
                    settings.blenderExecutablePath = picked;
                    settings.Save();
                }
            }
            EditorGUILayout.EndHorizontal();

            if (string.IsNullOrEmpty(resolvedExe))
            {
                EditorGUILayout.HelpBox(
                    "Blender was not auto-detected on this machine. Install Blender 3.6+ or click Browse to select blender.exe.",
                    MessageType.Warning);
            }
            else
            {
                EditorGUILayout.LabelField($"Resolved Blender: {resolvedExe}", EditorStyles.miniLabel);
            }

            EditorGUI.BeginChangeCheck();
            settings.blenderDaemonPort = EditorGUILayout.IntField("Blender Daemon Port", settings.blenderDaemonPort);
            settings.autoStartBlenderOnDemand = EditorGUILayout.Toggle("Auto-Start on Demand", settings.autoStartBlenderOnDemand);
            if (EditorGUI.EndChangeCheck())
                settings.Save();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(_blenderRunningCached ? "Restart Headless Blender" : "Warm Up Headless Blender", GUILayout.Height(24)))
            {
                bool ok = _blenderRunningCached
                    ? BlenderProcessManager.RestartDaemon(out string err)
                    : BlenderProcessManager.StartDaemon(out err);
                RefreshBlenderState();
                _statusBanner = ok
                    ? $"Headless Blender ready (v{BlenderProcessManager.LastBlenderVersion})."
                    : $"Blender launch error: {err}";
            }

            if (_blenderRunningCached && GUILayout.Button("Stop Daemon", GUILayout.Height(24), GUILayout.Width(100)))
            {
                BlenderProcessManager.StopDaemon();
                RefreshBlenderState();
                _statusBanner = "Headless Blender daemon stopped.";
            }

            if (GUILayout.Button("Open in Blender GUI", GUILayout.Height(24), GUILayout.Width(145)))
            {
                BlenderProcessManager.OpenInBlenderGui(null, out string msg);
                _statusBanner = msg;
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }

        private void DrawQuickClientConfigSection(UnityBlenderMcpSettings settings)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("3. Connect AI Client (One-Click MCP Config)", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(
                "Connect directly via Streamable HTTP, or use the zero-dependency Python stdio bridge for multi-project switching.",
                EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Copy Streamable HTTP Config", GUILayout.Height(24)))
            {
                string json = BuildHttpMcpConfigJson();
                EditorGUIUtility.systemCopyBuffer = json;
                _statusBanner = "Copied Streamable HTTP MCP config JSON to clipboard.";
            }
            if (GUILayout.Button("Copy Stdio Bridge Config", GUILayout.Height(24)))
            {
                string json = BuildStdioMcpConfigJson();
                EditorGUIUtility.systemCopyBuffer = json;
                _statusBanner = "Copied Python stdio MCP bridge config JSON to clipboard.";
            }
            EditorGUILayout.EndHorizontal();

            if (GUILayout.Button("Write .mcp.json to Unity Project Root", GUILayout.Height(24)))
            {
                string target = Path.Combine(UnityBlenderMcpSettings.ProjectRootPath, ".mcp.json");
                File.WriteAllText(target, BuildHttpMcpConfigJson(), Encoding.UTF8);
                _statusBanner = $"Wrote project MCP config to {target}";
            }
            EditorGUILayout.EndVertical();
        }

        private void DrawPipelineSettingsSection(UnityBlenderMcpSettings settings)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("4. Unity Auto-Assembly Pipeline Defaults", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            settings.defaultOutputFolder = EditorGUILayout.TextField("Output Folder", settings.defaultOutputFolder);
            settings.autoBakeProceduralTextures = EditorGUILayout.Toggle("Bake Procedural Shaders", settings.autoBakeProceduralTextures);
            settings.defaultBakeResolution = EditorGUILayout.IntPopup(
                "Bake Resolution",
                settings.defaultBakeResolution,
                new[] { "512", "1024", "2048", "4096" },
                new[] { 512, 1024, 2048, 4096 });
            settings.autoBuildAnimator = EditorGUILayout.Toggle("Auto-Build Animator Controller", settings.autoBuildAnimator);
            settings.autoCreatePrefab = EditorGUILayout.Toggle("Auto-Create Prefab", settings.autoCreatePrefab);
            settings.autoSpawnInScene = EditorGUILayout.Toggle("Auto-Spawn in Active Scene", settings.autoSpawnInScene);
            settings.verboseLogging = EditorGUILayout.Toggle("Verbose Console Logs", settings.verboseLogging);
            if (EditorGUI.EndChangeCheck())
                settings.Save();

            EditorGUILayout.EndVertical();
        }

        private void DrawActivityLogSection()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Activity Log", EditorStyles.boldLabel);
            if (GUILayout.Button("Clear", GUILayout.Width(54)))
                McpHttpServer.ClearLogs();
            EditorGUILayout.EndHorizontal();

            var logs = McpHttpServer.GetRecentLogsSnapshot();
            _logScrollPos = EditorGUILayout.BeginScrollView(_logScrollPos, GUILayout.Height(120));
            if (logs.Count == 0)
            {
                EditorGUILayout.LabelField("No MCP activity yet.", EditorStyles.miniLabel);
            }
            else
            {
                foreach (string line in logs)
                    EditorGUILayout.LabelField(line, EditorStyles.miniLabel);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private string BuildHttpMcpConfigJson()
        {
            string serverKey = $"unity-blender-{UnityAssetPipeline.SanitizeAssetName(UnityBlenderMcpSettings.ProjectName).ToLowerInvariant()}";
            var root = new Dictionary<string, object>
            {
                ["mcpServers"] = new Dictionary<string, object>
                {
                    [serverKey] = new Dictionary<string, object>
                    {
                        ["url"] = McpHttpServer.EndpointUrl
                    }
                }
            };
            return MiniJson.Serialize(root, pretty: true);
        }

        private string BuildStdioMcpConfigJson()
        {
            string scriptPath = Path.Combine(UnityBlenderMcpSettings.GetPythonScriptsDir(), "mcp_server.py");
            var root = new Dictionary<string, object>
            {
                ["mcpServers"] = new Dictionary<string, object>
                {
                    ["unity-blender-mcp"] = new Dictionary<string, object>
                    {
                        ["command"] = "python",
                        ["args"] = new List<object>
                        {
                            scriptPath,
                            "--project",
                            UnityBlenderMcpSettings.ProjectName
                        }
                    }
                }
            };
            return MiniJson.Serialize(root, pretty: true);
        }
    }
}
