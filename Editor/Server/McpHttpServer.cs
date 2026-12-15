using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using UnityBlenderMcp.Editor.Blender;
using UnityBlenderMcp.Editor.Config;
using UnityBlenderMcp.Editor.Pipeline;
using UnityEditor;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Server
{
    /// <summary>
    /// Embedded HTTP MCP Server inside Unity Editor.
    /// Supports:
    /// - POST /mcp   (MCP Streamable HTTP JSON-RPC 2.0: initialize, ping, tools/list, tools/call)
    /// - GET  /health (project metadata + render pipeline + headless Blender status)
    /// Automatically starts on Editor load and shuts down cleanly on domain reload / Editor exit.
    /// </summary>
    [InitializeOnLoad]
    public static class McpHttpServer
    {
        private const string ServerName = "unity-blender-mcp";
        private static string ServerVersion => UpdateChecker.CurrentVersion;
        private const string DefaultProtocolVersion = "2024-11-05";

        private static readonly object StateLock = new object();
        private static HttpListener _listener;
        private static Thread _listenThread;
        private static volatile bool _running;
        private static int _activePort;
        private static string _lastError = "";

        public sealed class ActivityLogEntry
        {
            public string Timestamp;
            public string Level; // INFO, OK, ERR
            public string Message;
        }

        private static readonly object LogLock = new object();
        private static readonly List<ActivityLogEntry> RecentLogEntries = new List<ActivityLogEntry>();
        private const int MaxLogs = 120;

        private static int _totalToolCalls;
        private static int _successfulToolCalls;
        private static int _failedToolCalls;

        public static bool IsRunning => _running;
        public static int ActivePort => _activePort;
        public static string LastError => _lastError;
        public static int TotalToolCalls => _totalToolCalls;
        public static int SuccessfulToolCalls => _successfulToolCalls;
        public static int FailedToolCalls => _failedToolCalls;
        public static string EndpointUrl => $"http://127.0.0.1:{(_activePort > 0 ? _activePort : UnityBlenderMcpSettings.Instance.mcpPort)}/mcp";

        static McpHttpServer()
        {
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            AppDomain.CurrentDomain.DomainUnload += OnDomainUnload;
            EditorApplication.quitting += OnEditorQuitting;

            if (UnityBlenderMcpSettings.Instance.autoStartMcpServer)
            {
                EditorApplication.delayCall += () => Start();
            }
        }

        private static void OnBeforeAssemblyReload()
        {
            // Stop HTTP listener cleanly (including Abort + Join) so port is freed immediately
            // across domain reload, while keeping the headless Blender daemon alive for fast continuation.
            Stop(stopBlenderDaemon: false);
        }

        private static void OnDomainUnload(object sender, EventArgs e)
        {
            Stop(stopBlenderDaemon: false);
        }

        private static void OnEditorQuitting()
        {
            Stop(stopBlenderDaemon: true);
            ProjectRegistry.UnregisterCurrentProject();
        }

        public static bool Start()
        {
            lock (StateLock)
            {
                if (_running) return true;

                var settings = UnityBlenderMcpSettings.Instance;
                int preferredPort = settings.mcpPort;
                bool allowFallback = settings.autoFallbackPort;
                int maxScan = allowFallback ? 20 : 1;

                Exception lastEx = null;
                HttpListener boundListener = null;
                int boundPort = 0;

                for (int offset = 0; offset < maxScan; offset++)
                {
                    int candidatePort = preferredPort + offset;
                    if (candidatePort <= 0 || candidatePort > 65535) continue;

                    // Give the preferred port 3 quick retries (up to 450ms) in case the previous
                    // AppDomain's socket is finishing teardown during a Unity domain reload.
                    int attempts = offset == 0 ? 3 : 1;
                    for (int attempt = 0; attempt < attempts; attempt++)
                    {
                        if (TryBindListener(candidatePort, out boundListener, out lastEx))
                        {
                            boundPort = candidatePort;
                            break;
                        }
                        if (attempt + 1 < attempts)
                            Thread.Sleep(150);
                    }
                    if (boundListener != null)
                        break;
                }

                if (boundListener == null)
                {
                    _lastError = lastEx != null ? lastEx.Message : $"Unable to bind port {preferredPort}.";
                    _running = false;
                    AddLog($"Failed to start MCP server on port {preferredPort}: {_lastError}", "ERR");
                    Debug.LogWarning($"[UnityBlenderMcp] Failed to start MCP HTTP server on port {preferredPort}: {_lastError}");
                    return false;
                }

                _listener = boundListener;
                _activePort = boundPort;
                _running = true;
                _lastError = "";

                _listenThread = new Thread(ListenLoop)
                {
                    IsBackground = true,
                    Name = "UnityBlenderMcp.HttpListener"
                };
                _listenThread.Start();

                string rpName = RenderPipelineDetector.GetDisplayName(RenderPipelineDetector.Detect());
                ProjectRegistry.RegisterCurrentProject(boundPort, settings.blenderDaemonPort, rpName, BlenderProcessManager.PingDaemon(200, out _));
                if (boundPort != preferredPort)
                    AddLog($"Port {preferredPort} was busy; auto-switched MCP server to http://127.0.0.1:{boundPort}/mcp ({rpName})", "INFO");
                else
                    AddLog($"MCP HTTP server started on http://127.0.0.1:{boundPort}/mcp ({rpName})", "OK");
                return true;
            }
        }

        private static bool TryBindListener(int port, out HttpListener listener, out Exception error)
        {
            listener = null;
            error = null;

            // Bind 127.0.0.1 cleanly (avoids dual IPv4+IPv6 localhost lingering collisions in Mono HttpListener).
            // Also try adding localhost if available, falling back to 127.0.0.1 only.
            try
            {
                var l = new HttpListener();
                l.Prefixes.Add($"http://127.0.0.1:{port}/");
                l.Start();
                listener = l;
                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                return false;
            }
        }

        public static void Stop(bool stopBlenderDaemon = false)
        {
            Thread threadToJoin = null;
            lock (StateLock)
            {
                _running = false;
                var listener = _listener;
                _listener = null;
                threadToJoin = _listenThread;
                _listenThread = null;

                if (listener != null)
                {
                    try { listener.Stop(); } catch { /* Ignore */ }
                    try { listener.Abort(); } catch { /* Force-close active Mono sockets & keep-alive connections */ }
                    try { listener.Close(); } catch { /* Ignore */ }
                }
            }

            if (threadToJoin != null && threadToJoin.IsAlive && threadToJoin != Thread.CurrentThread)
            {
                try { threadToJoin.Join(1500); } catch { /* Ignore */ }
            }

            if (stopBlenderDaemon)
                BlenderProcessManager.StopDaemon();

            AddLog("MCP HTTP server stopped.", "INFO");
        }

        public static List<string> GetRecentLogsSnapshot()
        {
            lock (LogLock)
            {
                var list = new List<string>(RecentLogEntries.Count);
                foreach (var e in RecentLogEntries)
                    list.Add($"[{e.Timestamp}] [{e.Level}] {e.Message}");
                return list;
            }
        }

        public static List<ActivityLogEntry> GetStructuredLogsSnapshot()
        {
            lock (LogLock)
            {
                return new List<ActivityLogEntry>(RecentLogEntries);
            }
        }

        public static void ClearLogs()
        {
            lock (LogLock)
            {
                RecentLogEntries.Clear();
            }
        }

        public static void AddLog(string message, string level = "INFO")
        {
            var entry = new ActivityLogEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                Level = string.IsNullOrEmpty(level) ? "INFO" : level,
                Message = message ?? ""
            };
            lock (LogLock)
            {
                RecentLogEntries.Add(entry);
                if (RecentLogEntries.Count > MaxLogs)
                    RecentLogEntries.RemoveAt(0);
            }
        }

        private static void ListenLoop()
        {
            while (_running)
            {
                HttpListenerContext ctx;
                try
                {
                    var listener = _listener;
                    if (listener == null || !listener.IsListening)
                        break;
                    ctx = listener.GetContext();
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_running) AddLog($"Listener error: {ex.Message}");
                    continue;
                }

                ThreadPool.QueueUserWorkItem(_ => HandleContext(ctx));
            }
        }

        private static void HandleContext(HttpListenerContext ctx)
        {
            try
            {
                ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
                ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, Accept, Mcp-Session-Id";
                ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";

                if (ctx.Request.HttpMethod == "OPTIONS")
                {
                    ctx.Response.KeepAlive = false;
                    ctx.Response.StatusCode = 204;
                    ctx.Response.Close();
                    return;
                }

                string path = (ctx.Request.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
                if (string.IsNullOrEmpty(path)) path = "/";

                if (ctx.Request.HttpMethod == "GET" && (path == "/health" || path == "/"))
                {
                    var health = MainThreadDispatcher.InvokeSync(() =>
                    {
                        var settings = UnityBlenderMcpSettings.Instance;
                        var rp = RenderPipelineDetector.Detect();
                        return new Dictionary<string, object>
                        {
                            ["ok"] = true,
                            ["server"] = ServerName,
                            ["version"] = ServerVersion,
                            ["projectName"] = UnityBlenderMcpSettings.ProjectName,
                            ["projectPath"] = UnityBlenderMcpSettings.ProjectRootPath,
                            ["unityVersion"] = Application.unityVersion,
                            ["renderPipeline"] = RenderPipelineDetector.GetDisplayName(rp),
                            ["mcpPort"] = _activePort,
                            ["blenderPort"] = settings.blenderDaemonPort,
                            ["blenderRunning"] = BlenderProcessManager.PingDaemon(400, out _)
                        };
                    }, timeoutMs: 5000);

                    WriteJsonResponse(ctx.Response, 200, health);
                    return;
                }

                if (ctx.Request.HttpMethod == "POST" && (path == "/mcp" || path == "/rpc"))
                {
                    string body;
                    using (var reader = new StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding ?? Encoding.UTF8))
                        body = reader.ReadToEnd();

                    var rpcRequest = MiniJson.Deserialize(body) as Dictionary<string, object>;
                    if (rpcRequest == null)
                    {
                        WriteJsonResponse(ctx.Response, 400, JsonRpcError(null, -32700, "Invalid JSON-RPC payload."));
                        return;
                    }

                    var rpcResponse = ProcessMcpRpc(rpcRequest, ctx.Request, ctx.Response);
                    if (rpcResponse == null)
                    {
                        ctx.Response.KeepAlive = false;
                        ctx.Response.StatusCode = 202;
                        ctx.Response.Close();
                        return;
                    }

                    WriteJsonResponse(ctx.Response, 200, rpcResponse);
                    return;
                }

                WriteJsonResponse(ctx.Response, 404, new Dictionary<string, object>
                {
                    ["error"] = $"Endpoint not found: {ctx.Request.HttpMethod} {path}"
                });
            }
            catch (Exception ex)
            {
                AddLog($"HTTP error: {ex.Message}");
                try
                {
                    WriteJsonResponse(ctx.Response, 500, JsonRpcError(null, -32603, ex.Message));
                }
                catch { /* Ignore closed response */ }
            }
        }

        private static Dictionary<string, object> ProcessMcpRpc(
            Dictionary<string, object> req,
            HttpListenerRequest httpReq,
            HttpListenerResponse httpResp)
        {
            string method = MiniJson.GetString(req, "method", "");
            object id = req.ContainsKey("id") ? req["id"] : null;
            var parameters = MiniJson.GetDict(req, "params") ?? new Dictionary<string, object>();

            if (id == null && method.StartsWith("notifications/", StringComparison.Ordinal))
                return null;

            if (method == "initialize")
            {
                string clientProto = MiniJson.GetString(parameters, "protocolVersion", DefaultProtocolVersion);
                string sessionId = httpReq.Headers["Mcp-Session-Id"];
                if (string.IsNullOrEmpty(sessionId))
                    sessionId = Guid.NewGuid().ToString("N");
                httpResp.Headers["Mcp-Session-Id"] = sessionId;

                AddLog($"AI client initialized MCP session ({clientProto})");
                return new Dictionary<string, object>
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["result"] = new Dictionary<string, object>
                    {
                        ["protocolVersion"] = clientProto,
                        ["capabilities"] = new Dictionary<string, object>
                        {
                            ["tools"] = new Dictionary<string, object> { ["listChanged"] = false }
                        },
                        ["serverInfo"] = new Dictionary<string, object>
                        {
                            ["name"] = ServerName,
                            ["version"] = ServerVersion
                        }
                    }
                };
            }

            if (method == "ping")
            {
                return new Dictionary<string, object>
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["result"] = new Dictionary<string, object>()
                };
            }

            if (method == "tools/list")
            {
                return new Dictionary<string, object>
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["result"] = new Dictionary<string, object>
                    {
                        ["tools"] = McpToolRegistry.GetToolDefinitions()
                    }
                };
            }

            if (method == "tools/call")
            {
                string toolName = MiniJson.GetString(parameters, "name", "");
                var toolArgs = MiniJson.GetDict(parameters, "arguments") ?? new Dictionary<string, object>();
                Interlocked.Increment(ref _totalToolCalls);
                AddLog($"Tool call -> {toolName}", "INFO");

                try
                {
                    var toolResult = McpToolRegistry.ExecuteTool(toolName, toolArgs);
                    string text = MiniJson.Serialize(toolResult, pretty: true);
                    Interlocked.Increment(ref _successfulToolCalls);
                    AddLog($"Tool ok   <- {toolName}", "OK");

                    return new Dictionary<string, object>
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = id,
                        ["result"] = new Dictionary<string, object>
                        {
                            ["content"] = new List<object>
                            {
                                new Dictionary<string, object>
                                {
                                    ["type"] = "text",
                                    ["text"] = text
                                }
                            },
                            ["isError"] = false
                        }
                    };
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _failedToolCalls);
                    AddLog($"Tool err  <- {toolName}: {ex.Message}", "ERR");
                    string errText = MiniJson.Serialize(new Dictionary<string, object>
                    {
                        ["error"] = ex.Message,
                        ["tool"] = toolName
                    }, pretty: true);

                    return new Dictionary<string, object>
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = id,
                        ["result"] = new Dictionary<string, object>
                        {
                            ["content"] = new List<object>
                            {
                                new Dictionary<string, object>
                                {
                                    ["type"] = "text",
                                    ["text"] = errText
                                }
                            },
                            ["isError"] = true
                        }
                    };
                }
            }

            return JsonRpcError(id, -32601, $"Method not found: {method}");
        }

        private static Dictionary<string, object> JsonRpcError(object id, int code, string message)
        {
            return new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new Dictionary<string, object>
                {
                    ["code"] = code,
                    ["message"] = message
                }
            };
        }

        private static void WriteJsonResponse(HttpListenerResponse response, int statusCode, object payload)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(MiniJson.Serialize(payload));
            response.KeepAlive = false;
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
            response.OutputStream.Close();
        }
    }
}
