using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityBlenderMcp.Editor.Server;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Config
{
    /// <summary>
    /// Registers running Unity projects in ~/.unity-blender-mcp/projects.json
    /// so external AI clients and mcp_server.py can discover and switch projects by name.
    /// </summary>
    public static class ProjectRegistry
    {
        private static readonly object FileLock = new object();

        public static string RegistryFilePath
        {
            get
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, ".unity-blender-mcp", "projects.json");
            }
        }

        public static void RegisterCurrentProject(int mcpPort, int blenderPort, string renderPipeline, bool blenderRunning)
        {
            lock (FileLock)
            {
                try
                {
                    string path = RegistryFilePath;
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    var projects = ReadEntriesUnsafe(path);
                    string projectPath = UnityBlenderMcpSettings.ProjectRootPath;

                    projects.RemoveAll(entry =>
                        string.Equals(MiniJson.GetString(entry, "projectPath"), projectPath, StringComparison.OrdinalIgnoreCase));

                    projects.Add(new Dictionary<string, object>
                    {
                        ["projectName"] = UnityBlenderMcpSettings.ProjectName,
                        ["projectPath"] = projectPath,
                        ["port"] = mcpPort,
                        ["blenderPort"] = blenderPort,
                        ["unityVersion"] = Application.unityVersion,
                        ["renderPipeline"] = renderPipeline,
                        ["blenderRunning"] = blenderRunning,
                        ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id,
                        ["updatedAt"] = DateTime.UtcNow.ToString("o")
                    });

                    WriteEntriesUnsafe(path, projects);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[UnityBlenderMcp] Failed to update project registry: {ex.Message}");
                }
            }
        }

        public static void UnregisterCurrentProject()
        {
            lock (FileLock)
            {
                try
                {
                    string path = RegistryFilePath;
                    if (!File.Exists(path)) return;

                    var projects = ReadEntriesUnsafe(path);
                    string projectPath = UnityBlenderMcpSettings.ProjectRootPath;
                    int removed = projects.RemoveAll(entry =>
                        string.Equals(MiniJson.GetString(entry, "projectPath"), projectPath, StringComparison.OrdinalIgnoreCase));

                    if (removed > 0)
                        WriteEntriesUnsafe(path, projects);
                }
                catch
                {
                    // Ignore cleanup errors during editor shutdown
                }
            }
        }

        private static List<Dictionary<string, object>> ReadEntriesUnsafe(string path)
        {
            var result = new List<Dictionary<string, object>>();
            if (!File.Exists(path))
                return result;

            try
            {
                string raw = File.ReadAllText(path, Encoding.UTF8);
                var root = MiniJson.Deserialize(raw) as Dictionary<string, object>;
                var list = MiniJson.GetList(root, "projects");
                if (list != null)
                {
                    foreach (var item in list)
                    {
                        if (item is Dictionary<string, object> dict)
                            result.Add(dict);
                    }
                }
            }
            catch
            {
                // Start fresh if file was corrupted
            }
            return result;
        }

        private static void WriteEntriesUnsafe(string path, List<Dictionary<string, object>> entries)
        {
            var list = new List<object>(entries.Count);
            foreach (var e in entries)
                list.Add(e);

            var root = new Dictionary<string, object>
            {
                ["version"] = 1,
                ["projects"] = list
            };

            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, MiniJson.Serialize(root, pretty: true), Encoding.UTF8);
            if (File.Exists(path))
                File.Delete(path);
            File.Move(tempPath, path);
        }
    }
}
