using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityBlenderMcp.Editor.Config;
using UnityBlenderMcp.Editor.Server;
using UnityEditor;
using Debug = UnityEngine.Debug;

namespace UnityBlenderMcp.Editor.Blender
{
    /// <summary>
    /// Spawns, monitors, communicates with, and cleanly stops the hidden headless Blender daemon.
    /// The user never needs to open Blender manually.
    /// </summary>
    public static class BlenderProcessManager
    {
        private static readonly object ProcessLock = new object();
        private static Process _blenderProcess;
        private static string _lastDetectedBlenderVersion = "";
        private static string _lastError = "";
        private static string _lastActiveBlendPath = "";

        public static bool IsRunning
        {
            get
            {
                lock (ProcessLock)
                {
                    if (_blenderProcess != null && !_blenderProcess.HasExited)
                        return true;
                }
                // Also detect an already-running daemon on the configured port (e.g. across Unity domain reloads!)
                return PingDaemon(600, out _);
            }
        }

        public static string LastBlenderVersion => _lastDetectedBlenderVersion;
        public static string LastError => _lastError;
        public static string LastActiveBlendPath => _lastActiveBlendPath;

        public static bool EnsureRunning(out string errorMessage)
        {
            errorMessage = null;
            if (PingDaemon(1000, out var pingInfo))
            {
                if (IsDaemonScriptUpToDate(pingInfo))
                {
                    UpdateStatusFromPing(pingInfo);
                    return true;
                }
                // Plugin Python scripts were updated on disk (e.g. after UPM upgrade) — auto-restart daemon cleanly!
                McpHttpServer.AddLog("Detected updated Blender daemon scripts; restarting headless Blender...", "INFO");
                return RestartDaemon(out errorMessage);
            }

            return StartDaemon(out errorMessage);
        }

        private static bool IsDaemonScriptUpToDate(Dictionary<string, object> pingInfo)
        {
            string expected = ComputeExpectedScriptsHash();
            if (string.IsNullOrEmpty(expected))
                return true;
            string actual = MiniJson.GetString(pingInfo, "script_hash", "");
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static string ComputeExpectedScriptsHash()
        {
            try
            {
                string pythonDir = UnityBlenderMcpSettings.GetPythonScriptsDir();
                using (var sha = SHA256.Create())
                {
                    var buffer = new MemoryStream();
                    foreach (string fname in new[] { "blender_daemon.py", "blender_helpers.py" })
                    {
                        string fpath = Path.Combine(pythonDir, fname);
                        if (File.Exists(fpath))
                        {
                            byte[] bytes = File.ReadAllBytes(fpath);
                            buffer.Write(bytes, 0, bytes.Length);
                        }
                    }
                    if (buffer.Length == 0) return "";
                    byte[] hash = sha.ComputeHash(buffer.ToArray());
                    var sb = new StringBuilder(16);
                    for (int i = 0; i < 8; i++)
                        sb.Append(hash[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch
            {
                return "";
            }
        }

        public static bool StartDaemon(out string errorMessage)
        {
            errorMessage = null;
            lock (ProcessLock)
            {
                if (PingDaemon(800, out var existing))
                {
                    UpdateStatusFromPing(existing);
                    return true;
                }

                var settings = UnityBlenderMcpSettings.Instance;
                string blenderExe = BlenderLocator.ResolveBlenderPath(settings.blenderExecutablePath);
                if (string.IsNullOrEmpty(blenderExe) || !File.Exists(blenderExe))
                {
                    errorMessage =
                        "Blender executable not found. Please install Blender 3.6+ or set its path in Window > Unity Blender MCP.";
                    _lastError = errorMessage;
                    return false;
                }

                string pythonDir = UnityBlenderMcpSettings.GetPythonScriptsDir();
                string daemonScript = Path.Combine(pythonDir, "blender_daemon.py");
                if (!File.Exists(daemonScript))
                {
                    errorMessage = $"Headless Blender daemon script not found at: {daemonScript}";
                    _lastError = errorMessage;
                    return false;
                }

                string workspace = UnityBlenderMcpSettings.GetBlenderWorkspaceDir();
                Directory.CreateDirectory(workspace);

                int parentPid = Process.GetCurrentProcess().Id;
                int port = settings.blenderDaemonPort;

                string args =
                    $"--background --factory-startup --python \"{daemonScript}\" -- " +
                    $"--host 127.0.0.1 --port {port} --workspace \"{workspace}\" --parent-pid {parentPid}";

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = blenderExe,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        WorkingDirectory = workspace
                    };

                    var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    var stderrTail = new StringBuilder();
                    proc.OutputDataReceived += (_, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data) && settings.verboseLogging)
                            Debug.Log($"[BlenderDaemon] {e.Data}");
                    };
                    proc.ErrorDataReceived += (_, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data))
                        {
                            lock (stderrTail)
                            {
                                if (stderrTail.Length < 4000)
                                    stderrTail.AppendLine(e.Data);
                            }
                            if (settings.verboseLogging)
                                Debug.LogWarning($"[BlenderDaemon stderr] {e.Data}");
                        }
                    };

                    if (!proc.Start())
                    {
                        errorMessage = "Failed to launch headless Blender process.";
                        _lastError = errorMessage;
                        return false;
                    }

                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    _blenderProcess = proc;

                    // Wait up to 20s for headless Blender daemon HTTP endpoint to respond
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 20000)
                    {
                        if (proc.HasExited)
                        {
                            errorMessage = $"Headless Blender exited early (code {proc.ExitCode}): {stderrTail}";
                            _lastError = errorMessage;
                            return false;
                        }
                        if (PingDaemon(800, out var pingData))
                        {
                            UpdateStatusFromPing(pingData);
                            _lastError = "";
                            return true;
                        }
                        Thread.Sleep(200);
                    }

                    errorMessage = "Timed out waiting for headless Blender daemon to become ready.";
                    _lastError = errorMessage;
                    return false;
                }
                catch (Exception ex)
                {
                    errorMessage = $"Error launching headless Blender: {ex.Message}";
                    _lastError = errorMessage;
                    return false;
                }
            }
        }

        public static void StopDaemon()
        {
            lock (ProcessLock)
            {
                try
                {
                    if (PingDaemon(500, out _))
                    {
                        try { CallRpc("shutdown", new Dictionary<string, object>(), 3000, autoStart: false); }
                        catch { /* Ignore */ }
                    }

                    if (_blenderProcess != null)
                    {
                        if (!_blenderProcess.HasExited)
                        {
                            if (!_blenderProcess.WaitForExit(2000))
                            {
                                try { _blenderProcess.Kill(); } catch { /* Ignore */ }
                            }
                        }
                        _blenderProcess.Dispose();
                        _blenderProcess = null;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[UnityBlenderMcp] Error stopping headless Blender daemon: {ex.Message}");
                }
            }
        }

        public static bool RestartDaemon(out string errorMessage)
        {
            StopDaemon();
            Thread.Sleep(250);
            return StartDaemon(out errorMessage);
        }

        public static bool PingDaemon(int timeoutMs, out Dictionary<string, object> info)
        {
            info = null;
            int port = UnityBlenderMcpSettings.Instance.blenderDaemonPort;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create($"http://127.0.0.1:{port}/health");
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    var parsed = MiniJson.Deserialize(body) as Dictionary<string, object>;
                    if (parsed != null && MiniJson.GetBool(parsed, "ok"))
                    {
                        info = MiniJson.GetDict(parsed, "result") ?? parsed;
                        return true;
                    }
                }
            }
            catch
            {
                // Daemon not reachable
            }
            return false;
        }

        public static Dictionary<string, object> CallRpc(
            string method,
            Dictionary<string, object> parameters = null,
            int timeoutMs = 300000,
            bool autoStart = true)
        {
            if (autoStart && UnityBlenderMcpSettings.Instance.autoStartBlenderOnDemand)
            {
                if (!EnsureRunning(out string startErr))
                    throw new InvalidOperationException(startErr);
            }

            int port = UnityBlenderMcpSettings.Instance.blenderDaemonPort;
            double rpcTimeoutSec = timeoutMs <= 0 ? 0.0 : Math.Max(5.0, timeoutMs / 1000.0);
            int webTimeoutMs = timeoutMs <= 0 ? Timeout.Infinite : timeoutMs;

            var payload = new Dictionary<string, object>
            {
                ["method"] = method,
                ["params"] = parameters ?? new Dictionary<string, object>(),
                ["timeout"] = rpcTimeoutSec
            };
            byte[] data = Encoding.UTF8.GetBytes(MiniJson.Serialize(payload));

            var req = (HttpWebRequest)WebRequest.Create($"http://127.0.0.1:{port}/rpc");
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.ContentLength = data.Length;
            req.Timeout = webTimeoutMs;
            req.ReadWriteTimeout = webTimeoutMs;
            req.Proxy = null;

            using (var stream = req.GetRequestStream())
                stream.Write(data, 0, data.Length);

            string responseBody;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    responseBody = reader.ReadToEnd();
            }
            catch (WebException wex) when (wex.Response != null)
            {
                using (var reader = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                    responseBody = reader.ReadToEnd();
            }

            var parsed = MiniJson.Deserialize(responseBody) as Dictionary<string, object>;
            if (parsed == null)
                throw new InvalidOperationException($"Invalid response from Blender daemon: {responseBody}");

            if (!MiniJson.GetBool(parsed, "ok"))
            {
                string err = MiniJson.GetString(parsed, "error", "Unknown Blender daemon error.");
                _lastError = err;
                throw new InvalidOperationException(err);
            }

            var result = MiniJson.GetDict(parsed, "result");
            if (result != null)
            {
                string blendPath = MiniJson.GetString(result, "active_blend_path");
                if (!string.IsNullOrEmpty(blendPath))
                    _lastActiveBlendPath = blendPath;
                return result;
            }

            return new Dictionary<string, object> { ["value"] = parsed.ContainsKey("result") ? parsed["result"] : null };
        }

        /// <summary>
        /// Opens the current working .blend file (or specified .blend path) in Blender GUI
        /// on user request for optional visual inspection or manual touch-ups.
        /// </summary>
        public static bool OpenInBlenderGui(string blendPath, out string message)
        {
            string blenderExe = BlenderLocator.ResolveBlenderPath();
            if (string.IsNullOrEmpty(blenderExe) || !File.Exists(blenderExe))
            {
                message = "Blender executable not found.";
                return false;
            }

            string targetBlend = blendPath;
            if (string.IsNullOrEmpty(targetBlend) && IsRunning)
            {
                try
                {
                    var saved = CallRpc("save_blend", new Dictionary<string, object>(), 10000, autoStart: false);
                    targetBlend = MiniJson.GetString(saved, "saved");
                }
                catch { /* Fallback to last known path */ }
            }

            if (string.IsNullOrEmpty(targetBlend))
                targetBlend = _lastActiveBlendPath;

            var psi = new ProcessStartInfo
            {
                FileName = blenderExe,
                Arguments = (!string.IsNullOrEmpty(targetBlend) && File.Exists(targetBlend)) ? $"\"{targetBlend}\"" : "",
                UseShellExecute = true
            };
            Process.Start(psi);
            message = string.IsNullOrEmpty(targetBlend)
                ? "Launched Blender GUI."
                : $"Opened {targetBlend} in Blender GUI.";
            return true;
        }

        private static void UpdateStatusFromPing(Dictionary<string, object> info)
        {
            if (info == null) return;
            string ver = MiniJson.GetString(info, "blender_version");
            if (!string.IsNullOrEmpty(ver)) _lastDetectedBlenderVersion = ver;
            string blend = MiniJson.GetString(info, "active_blend_path");
            if (!string.IsNullOrEmpty(blend)) _lastActiveBlendPath = blend;
        }
    }
}
