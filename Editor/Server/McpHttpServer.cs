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
            EditorApplication.quitting += OnEditorQuitting;

            if (UnityBlenderMcpSettings.Instance.autoStartMcpServer)
            {
                EditorApplication.delayCall += () => Start();
            }
        }

        private static void OnBeforeAssemblyReload()
        {
            // Stop HTTP listener cleanly so port is freed immediately across domain reload,
            // while keeping the headless Blender daemon alive for fast continuation!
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
                int port = settings.mcpPort;
                try
                {
                    HttpListener listener = null;
                    try
                    {
                        listener = new HttpListener();
                        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                        listener.Prefixes.Add($"http://localhost:{port}/");
                        listener.Start();
                    }
                    catch
                    {
                        // Fallback to 127.0.0.1 only if localhost prefix is restricted on Windows
                        try { listener?.Close(); } catch { }
                        listener = new HttpListener();
                        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                        listener.Start();
                    }

                    _listener = listener;
                    _activePort = port;
                    _running = true;
                    _lastError = "";

                    _listenThread = new Thread(ListenLoop)
                    {
                        IsBackground = true,
                        Name = "UnityBlenderMcp.HttpListener"
                    };
                    _listenThread.Start();

                    string rpName = RenderPipelineDetector.GetDisplayName(RenderPipelineDetector.Detect());
                    ProjectRegistry.RegisterCurrentProject(port, settings.blenderDaemonPort, rpName, BlenderProcessManager.IsRunning);
                    AddLog($"MCP HTTP server started on http://127.0.0.1:{port}/mcp ({rpName})");
                    return true;
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    _running = false;
                    AddLog($"Failed to start MCP server on port {port}: {ex.Message}");
                    Debug.LogWarning($"[UnityBlenderMcp] Failed to start MCP HTTP server on port {port}: {ex.Message}");
                    return false;
                }
            }
        }

        public static void Stop(bool stopBlenderDaemon = false)
        {
            lock (StateLock)
            {
                _running = false;
                try
                {
                    _listener?.Stop();
                    _listener?.Close();
                }
                catch { /* Ignore listener shutdown race */ }
                _listener = null;
            }

            if (stopBlenderDaemon)
                BlenderProcessManager.StopDaemon();

            AddLog("MCP HTTP server stopped.");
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
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
            response.OutputStream.Close();
        }
    }
}
