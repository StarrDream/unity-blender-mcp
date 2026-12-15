using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using UnityBlenderMcp.Editor.Server;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;

namespace UnityBlenderMcp.Editor.Config
{
    public enum UpdateCheckStatus
    {
        Idle,
        Checking,
        UpToDate,
        UpdateAvailable,
        Error
    }

    /// <summary>
    /// Non-blocking in-plugin update checker against the GitHub repository's package.json,
    /// with one-click Unity Package Manager (UPM) self-update support.
    /// </summary>
    public static class UpdateChecker
    {
        public const string RepoUrl = "https://github.com/StarrDream/unity-blender-mcp";
        public const string GitInstallUrl = "https://github.com/StarrDream/unity-blender-mcp.git";
        private const string RemotePackageJsonUrl =
            "https://raw.githubusercontent.com/StarrDream/unity-blender-mcp/main/package.json";

        private static string _cachedCurrentVersion;
        private static volatile bool _isChecking;
        private static bool _lastCheckWasManual;
        private static AddRequest _activeAddRequest;

        public static UpdateCheckStatus Status { get; private set; } = UpdateCheckStatus.Idle;
        public static string LatestVersion { get; private set; } = "";
        public static string LastError { get; private set; } = "";
        public static bool LastCheckWasManual => _lastCheckWasManual;

        public static event Action StateChanged;
        public static event Action<bool, string> UpmUpdateFinished;

        public static string CurrentVersion
        {
            get
            {
                if (!string.IsNullOrEmpty(_cachedCurrentVersion))
                    return _cachedCurrentVersion;

                try
                {
                    string pkgJsonPath = Path.Combine(UnityBlenderMcpSettings.GetPackageRootPath(), "package.json");
                    if (File.Exists(pkgJsonPath))
                    {
                        var dict = MiniJson.Deserialize(File.ReadAllText(pkgJsonPath, Encoding.UTF8)) as Dictionary<string, object>;
                        string ver = MiniJson.GetString(dict, "version");
                        if (!string.IsNullOrEmpty(ver))
                        {
                            _cachedCurrentVersion = ver;
                            return _cachedCurrentVersion;
                        }
                    }
                }
                catch { /* Fallback below */ }

                _cachedCurrentVersion = "1.0.0";
                return _cachedCurrentVersion;
            }
        }

        public static void CheckForUpdatesAsync(bool manual = false)
        {
            if (_isChecking) return;
            _isChecking = true;
            _lastCheckWasManual = manual;
            Status = UpdateCheckStatus.Checking;
            LastError = "";
            NotifyChangedOnMainThread();

            string current = CurrentVersion;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(RemotePackageJsonUrl + $"?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
                    req.Method = "GET";
                    req.Timeout = 8000;
                    req.ReadWriteTimeout = 8000;
                    req.UserAgent = $"UnityBlenderMcp/{current}";

                    string body;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        body = reader.ReadToEnd();

                    var parsed = MiniJson.Deserialize(body) as Dictionary<string, object>;
                    string remoteVer = MiniJson.GetString(parsed, "version");
                    if (string.IsNullOrWhiteSpace(remoteVer))
                        throw new InvalidOperationException("Remote package.json missing version field.");

                    LatestVersion = remoteVer.Trim();
                    Status = CompareSemVer(LatestVersion, current) > 0
                        ? UpdateCheckStatus.UpdateAvailable
                        : UpdateCheckStatus.UpToDate;
                    LastError = "";
                }
                catch (Exception ex)
                {
                    Status = UpdateCheckStatus.Error;
                    LastError = ex.Message;
                }
                finally
                {
                    _isChecking = false;
                    NotifyChangedOnMainThread();
                }
            });
        }

        public static void InstallLatestViaUpm()
        {
            if (_activeAddRequest != null && !_activeAddRequest.IsCompleted)
                return;

            _activeAddRequest = Client.Add(GitInstallUrl);
            McpHttpServer.AddLog($"Triggered UPM update from {GitInstallUrl}", "INFO");
            EditorApplication.update -= PollAddRequest;
            EditorApplication.update += PollAddRequest;
        }

        private static void PollAddRequest()
        {
            if (_activeAddRequest == null)
            {
                EditorApplication.update -= PollAddRequest;
                return;
            }
            if (!_activeAddRequest.IsCompleted)
                return;

            EditorApplication.update -= PollAddRequest;
            var req = _activeAddRequest;
            _activeAddRequest = null;

            if (req.Status == StatusCode.Success)
            {
                string ver = req.Result != null ? req.Result.version : LatestVersion;
                McpHttpServer.AddLog($"UPM update succeeded (v{ver})", "OK");
                UpmUpdateFinished?.Invoke(true, ver);
            }
            else
            {
                string err = req.Error != null ? req.Error.message : "Unknown UPM error";
                McpHttpServer.AddLog($"UPM update failed: {err}", "ERR");
                UpmUpdateFinished?.Invoke(false, err);
            }
        }

        public static int CompareSemVer(string a, string b)
        {
            int[] pa = ParseVersionParts(a);
            int[] pb = ParseVersionParts(b);
            int max = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < max; i++)
            {
                int va = i < pa.Length ? pa[i] : 0;
                int vb = i < pb.Length ? pb[i] : 0;
                if (va != vb) return va.CompareTo(vb);
            }
            return 0;
        }

        private static int[] ParseVersionParts(string ver)
        {
            if (string.IsNullOrWhiteSpace(ver)) return new[] { 0, 0, 0 };
            string clean = ver.Trim().TrimStart('v', 'V');
            int dash = clean.IndexOf('-');
            if (dash >= 0) clean = clean.Substring(0, dash);
            string[] tokens = clean.Split('.');
            var nums = new int[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
                int.TryParse(tokens[i], out nums[i]);
            return nums;
        }

        private static void NotifyChangedOnMainThread()
        {
            MainThreadDispatcher.Enqueue(() => StateChanged?.Invoke());
        }
    }
}
