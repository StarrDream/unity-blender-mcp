using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using UnityBlenderMcp.Editor.Config;

namespace UnityBlenderMcp.Editor.Blender
{
    /// <summary>
    /// Auto-discovers installed Blender executables across Windows, macOS, and Linux.
    /// </summary>
    public static class BlenderLocator
    {
        public static string ResolveBlenderPath(string configuredPath = null)
        {
            string candidate = configuredPath ?? UnityBlenderMcpSettings.Instance.blenderExecutablePath;
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                return candidate;

            string envPath = Environment.GetEnvironmentVariable("BLENDER_EXECUTABLE")
                             ?? Environment.GetEnvironmentVariable("UNITY_BLENDER_MCP_BLENDER");
            if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
                return envPath;

            var discovered = DiscoverInstalledBlenders();
            return discovered.FirstOrDefault();
        }

        public static List<string> DiscoverInstalledBlenders()
        {
            var found = new List<string>();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                AddFromPathEnv(found, "blender.exe");

                string[] roots =
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Blender Foundation"),
                    @"C:\Program Files\Blender Foundation",
                    @"D:\Program Files\Blender Foundation",
                    @"C:\Program Files (x86)\Steam\steamapps\common\Blender",
                    @"D:\SteamLibrary\steamapps\common\Blender",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps", "blender", "current")
                };

                foreach (string root in roots)
                {
                    if (!Directory.Exists(root)) continue;
                    string direct = Path.Combine(root, "blender.exe");
                    if (File.Exists(direct))
                        found.Add(direct);

                    try
                    {
                        foreach (string sub in Directory.GetDirectories(root))
                        {
                            string exe = Path.Combine(sub, "blender.exe");
                            if (File.Exists(exe))
                                found.Add(exe);
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible directories
                    }
                }
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                AddFromPathEnv(found, "blender");
                string[] macPaths =
                {
                    "/Applications/Blender.app/Contents/MacOS/Blender",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications/Blender.app/Contents/MacOS/Blender")
                };
                foreach (string p in macPaths)
                {
                    if (File.Exists(p)) found.Add(p);
                }
            }
            else
            {
                AddFromPathEnv(found, "blender");
                string[] linuxPaths =
                {
                    "/usr/bin/blender",
                    "/usr/local/bin/blender",
                    "/snap/bin/blender"
                };
                foreach (string p in linuxPaths)
                {
                    if (File.Exists(p)) found.Add(p);
                }
            }

            // Deduplicate and prefer higher version numbers (e.g. Blender 4.3 over 3.6)
            return found
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void AddFromPathEnv(List<string> results, string exeName)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathEnv)) return;

            foreach (string dir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    string candidate = Path.Combine(dir.Trim(), exeName);
                    if (File.Exists(candidate))
                        results.Add(candidate);
                }
                catch
                {
                    // Ignore malformed PATH entries
                }
            }
        }
    }
}
