using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace ArchoLink.Mcp
{
    /// <summary>One tool the AI can call: a name, a description, a JSON Schema for its arguments, and the code to run.</summary>
    public sealed class McpTool
    {
        public string Name;
        public string Description;
        public JsonObject InputSchema;

        /// <summary>
        /// Required. True if the tool only reads the game. False if it changes anything: then it must make
        /// its changes through ChangeLog.Apply so they are logged and can be undone (see CLAUDE.md).
        /// Sent to the AI as the MCP readOnlyHint annotation.
        /// </summary>
        public bool? ReadOnly;

        /// <summary>Returns JSON that is sent back to the AI as text. Use this or ContentHandler.</summary>
        public Func<JsonObject, JsonNode> Handler;

        /// <summary>Returns MCP content blocks directly (see McpContent), for tools that send images.</summary>
        public Func<JsonObject, JsonArray> ContentHandler;

        /// <summary>
        /// Optional on/off switch, checked on every request. When it returns false the tool is left out
        /// of tools/list and can't be called, as if it didn't exist. Leave null for always on.
        /// It is also polled from a background thread about once a second, and connected clients are sent
        /// notifications/tools/list_changed when the answer changes, so it must be cheap and thread-safe
        /// (reading a saved setting is fine; touching game data is not).
        /// </summary>
        public Func<bool> IsEnabled;

        internal bool Enabled => IsEnabled == null || IsEnabled();
    }

    /// <summary>Builders for MCP content blocks.</summary>
    public static class McpContent
    {
        public static JsonObject Text(string text) =>
            new JsonObject { ["type"] = "text", ["text"] = text };

        public static JsonObject Image(byte[] data, string mimeType) =>
            new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(data), ["mimeType"] = mimeType };
    }

    /// <summary>Throw this from a tool for an error the AI should read and react to (bad name, no game loaded...).</summary>
    public class McpToolException : Exception
    {
        public McpToolException(string message) : base(message) { }
    }

    /// <summary>
    /// A small MCP server using the "Streamable HTTP" transport:
    /// - POST /mcp: the client sends one JSON-RPC message and gets the JSON-RPC reply back in the response.
    /// - GET /mcp: the client opens a long-lived Server-Sent Events stream. The server uses it to push
    ///   notifications, such as notifications/tools/list_changed when the tool list changes.
    /// - DELETE /mcp: the client ends its session.
    ///
    /// It deliberately knows nothing about RimWorld. Game access lives in the tools, which keeps this
    /// class testable outside the game.
    /// </summary>
    public sealed class McpServer
    {
        const string SessionHeader = "Mcp-Session-Id";
        // How often the background thread checks for tool changes and pings open streams.
        const int WatchIntervalMs = 1000;
        const int KeepAliveEveryTicks = 15;

        // Newest first. If the client asks for one of these we answer with it; otherwise we offer the newest.
        static readonly string[] SupportedProtocolVersions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
        // Relaxed escaping keeps ' + < > & readable instead of turning them into '-style codes.
        // That is safe here because the output is never embedded in HTML.
        static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        static readonly JsonSerializerOptions Compact = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        // Tools can be added, removed or toggled while clients are connected, so every access takes this lock.
        readonly object toolsLock = new object();
        readonly Dictionary<string, McpTool> tools = new Dictionary<string, McpTool>();
        readonly HttpListener listener = new HttpListener();
        readonly Action<string> logWarning;

        // Open event streams (GET /mcp), keyed by session id. A session can have more than one.
        readonly object streamsLock = new object();
        readonly Dictionary<string, List<EventStream>> streams = new Dictionary<string, List<EventStream>>();

        // The tool names clients were last told about, to notice when the list changes.
        string lastToolSignature;

        public const string Version = "0.1.0";

        public int Port { get; }
        public string Url => $"http://localhost:{Port}/mcp";
        public string HealthUrl => $"http://localhost:{Port}/health";
        public string Instructions { get; set; }

        /// <summary>
        /// Optional extra fields for GET /health, e.g. whether a colony is loaded. Called on a background
        /// thread, so it must only read simple values.
        /// </summary>
        public Func<JsonObject> HealthInfo { get; set; }

        /// <summary>Apps that connected since the game started (their name from initialize), with when they last did.</summary>
        public IReadOnlyDictionary<string, DateTime> Clients => clients;
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> clients =
            new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>();

        /// <summary>When the last MCP request arrived (UTC), or null if none yet.</summary>
        public DateTime? LastRequestUtc { get; private set; }

        public McpServer(int port, Action<string> logWarning)
        {
            Port = port;
            this.logWarning = logWarning;
            // "localhost" (not "+" or "*") keeps it reachable only from this PC and needs no admin rights.
            listener.Prefixes.Add($"http://localhost:{port}/");
        }

        /// <summary>
        /// Register a tool. Usually done before Start; if the server is already running, connected
        /// clients are told the tool list changed.
        /// </summary>
        public void AddTool(McpTool tool)
        {
            if (tool.ReadOnly == null)
                throw new InvalidOperationException(
                    $"Tool '{tool.Name}' must set ReadOnly: true if it only reads the game, false if it changes it " +
                    "(and then it must go through ChangeLog.Apply).");
            lock (toolsLock) tools[tool.Name] = tool;
            NotifyToolsChangedIfNeeded();
        }

        /// <summary>Unregister a tool. Connected clients are told the tool list changed.</summary>
        public bool RemoveTool(string name)
        {
            bool removed;
            lock (toolsLock) removed = tools.Remove(name);
            if (removed) NotifyToolsChangedIfNeeded();
            return removed;
        }

        /// <summary>
        /// Call after changing something an IsEnabled switch reads (for example a mod setting) to tell clients
        /// right away. Optional: the background check would notice within about a second anyway.
        /// </summary>
        public void NotifyToolsChangedIfNeeded()
        {
            string signature = ToolSignature();
            string previous = Interlocked.Exchange(ref lastToolSignature, signature);
            if (previous == null || previous == signature) return; // not started yet, or nothing changed
            Broadcast(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/tools/list_changed" });
        }

        public void Start()
        {
            lastToolSignature = ToolSignature();
            listener.Start();
            new Thread(AcceptLoop) { IsBackground = true, Name = "ArchoLink MCP" }.Start();
            new Thread(WatchLoop) { IsBackground = true, Name = "ArchoLink MCP watch" }.Start();
        }

        public void Stop()
        {
            try { listener.Stop(); } catch { /* already stopped */ }
            lock (streamsLock)
            {
                foreach (var list in streams.Values)
                    foreach (var stream in list) stream.Close();
                streams.Clear();
            }
        }

        /// <summary>Tools that clients can currently see, in registration order.</summary>
        List<McpTool> EnabledTools()
        {
            List<McpTool> snapshot;
            lock (toolsLock) snapshot = new List<McpTool>(tools.Values);
            var enabled = new List<McpTool>(snapshot.Count);
            foreach (var tool in snapshot)
            {
                bool on;
                try { on = tool.Enabled; }
                catch (Exception e) { logWarning($"[ArchoLink] IsEnabled for '{tool.Name}' threw: {e.Message}"); on = false; }
                if (on) enabled.Add(tool);
            }
            return enabled;
        }

        McpTool FindEnabledTool(string name)
        {
            McpTool tool;
            lock (toolsLock) tools.TryGetValue(name, out tool);
            if (tool == null) return null;
            try { return tool.Enabled ? tool : null; }
            catch { return null; }
        }

        string ToolSignature()
        {
            var names = new StringBuilder();
            foreach (var tool in EnabledTools()) names.Append(tool.Name).Append('\n');
            return names.ToString();
        }

        void WatchLoop()
        {
            int tick = 0;
            while (listener.IsListening)
            {
                Thread.Sleep(WatchIntervalMs);
                try
                {
                    NotifyToolsChangedIfNeeded();
                    // An SSE comment line keeps idle connections open and lets us notice closed ones.
                    if (++tick % KeepAliveEveryTicks == 0) BroadcastRaw(": keep-alive\n\n");
                }
                catch (Exception e) { logWarning("[ArchoLink] MCP watch loop: " + e.Message); }
            }
        }

        void AcceptLoop()
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = listener.GetContext(); }
                catch { break; } // listener stopped
                ThreadPool.QueueUserWorkItem(_ => HandleRequest(context));
            }
        }

        void HandleRequest(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;
            try
            {
                // Block web pages from talking to the server (DNS rebinding protection, required by the MCP spec).
                if (!IsLocalOrigin(request.Headers["Origin"])) { SendStatus(response, 403); return; }
                string path = request.Url.AbsolutePath.TrimEnd('/');

                // A simple "is it running?" check a player can open in a browser (and / so it doesn't look broken).
                if ((path == "/health" || path == "") && (request.HttpMethod == "GET" || request.HttpMethod == "HEAD"))
                {
                    var health = new JsonObject { ["status"] = "ok", ["server"] = "ArchoLink", ["version"] = Version, ["mcpUrl"] = Url };
                    try
                    {
                        if (HealthInfo?.Invoke() is JsonObject extra)
                            foreach (var pair in extra) health[pair.Key] = pair.Value?.DeepClone();
                    }
                    catch { /* health must always answer */ }
                    SendJson(response, health, Pretty);
                    return;
                }

                if (path != "/mcp") { SendStatus(response, 404); return; }

                string sessionId = request.Headers[SessionHeader];

                if (request.HttpMethod == "GET") { OpenEventStream(response, sessionId); return; }
                if (request.HttpMethod == "DELETE") { EndSession(sessionId); SendStatus(response, 200); return; }
                if (request.HttpMethod != "POST")
                {
                    response.AddHeader("Allow", "GET, POST, DELETE");
                    SendStatus(response, 405);
                    return;
                }

                string body;
                using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
                    body = reader.ReadToEnd();

                JsonNode message;
                try { message = JsonNode.Parse(body); }
                catch (JsonException) { SendJson(response, Error(null, -32700, "Parse error")); return; }

                if (!(message is JsonObject obj)) { SendJson(response, Error(null, -32600, "Expected a single JSON-RPC object")); return; }

                // Notifications (no "id") and replies to server requests (no "method") need no answer.
                if (!obj.ContainsKey("id") || !obj.ContainsKey("method")) { SendStatus(response, 202); return; }

                LastRequestUtc = DateTime.UtcNow;
                JsonNode id = obj["id"]?.DeepClone();
                string method = obj["method"]?.GetValue<string>();

                // A session id lets the client tie its event stream (GET) to this conversation. We hand one out
                // on initialize. Unknown ids on later requests are accepted rather than rejected, so a client
                // keeps working after RimWorld restarts and forgets its sessions.
                if (method == "initialize")
                    response.AddHeader(SessionHeader, Guid.NewGuid().ToString("N"));

                SendJson(response, Dispatch(id, method, obj["params"] as JsonObject));
            }
            catch (Exception e)
            {
                logWarning("[ArchoLink] MCP request failed: " + e);
                try { SendStatus(response, 500); } catch { /* client gone */ }
            }
        }

        JsonObject Dispatch(JsonNode id, string method, JsonObject parameters)
        {
            switch (method)
            {
                case "initialize":
                {
                    string requested = parameters?["protocolVersion"]?.GetValue<string>();
                    string client = parameters?["clientInfo"]?["name"]?.GetValue<string>();
                    clients[string.IsNullOrWhiteSpace(client) ? "unknown app" : client] = DateTime.UtcNow;
                    string version = Array.IndexOf(SupportedProtocolVersions, requested) >= 0 ? requested : SupportedProtocolVersions[0];
                    var result = new JsonObject
                    {
                        ["protocolVersion"] = version,
                        // listChanged: we send notifications/tools/list_changed over the GET event stream.
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = true } },
                        ["serverInfo"] = new JsonObject { ["name"] = "archolink", ["version"] = Version },
                    };
                    if (!string.IsNullOrEmpty(Instructions)) result["instructions"] = Instructions;
                    return Result(id, result);
                }
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                {
                    var list = new JsonArray();
                    foreach (var tool in EnabledTools())
                    {
                        list.Add(new JsonObject
                        {
                            ["name"] = tool.Name,
                            ["description"] = tool.Description,
                            ["inputSchema"] = tool.InputSchema.DeepClone(),
                            ["annotations"] = new JsonObject { ["readOnlyHint"] = tool.ReadOnly == true },
                        });
                    }
                    return Result(id, new JsonObject { ["tools"] = list });
                }
                case "tools/call":
                    return CallTool(id, parameters);
                default:
                    return Error(id, -32601, "Method not found: " + method);
            }
        }

        JsonObject CallTool(JsonNode id, JsonObject parameters)
        {
            string name = parameters?["name"]?.GetValue<string>();
            McpTool tool = name == null ? null : FindEnabledTool(name);
            if (tool == null)
                return Error(id, -32602, "Unknown tool: " + name);

            var arguments = parameters["arguments"] as JsonObject ?? new JsonObject();
            try
            {
                if (tool.ContentHandler != null)
                    return Result(id, new JsonObject { ["content"] = tool.ContentHandler(arguments), ["isError"] = false });

                JsonNode output = tool.Handler(arguments);
                return Result(id, ToolResult(output?.ToJsonString(Pretty) ?? "null", isError: false));
            }
            catch (McpToolException e)
            {
                return Result(id, ToolResult(e.Message, isError: true));
            }
            catch (Exception e)
            {
                logWarning($"[ArchoLink] Tool '{name}' threw: {e}");
                return Result(id, ToolResult("Internal error: " + e.Message, isError: true));
            }
        }

        // ---- Event streams (server-to-client messages) ----

        void OpenEventStream(HttpListenerResponse response, string sessionId)
        {
            response.StatusCode = 200;
            response.ContentType = "text/event-stream";
            response.SendChunked = true;
            response.AddHeader("Cache-Control", "no-cache");
            if (!string.IsNullOrEmpty(sessionId)) response.AddHeader(SessionHeader, sessionId);

            var stream = new EventStream(response);
            // Send something right away so the client sees the stream is open.
            if (!stream.Write(": connected\n\n")) return;

            string key = sessionId ?? "";
            lock (streamsLock)
            {
                if (!streams.TryGetValue(key, out var list)) streams[key] = list = new List<EventStream>();
                list.Add(stream);
            }
            // Return without closing: the response stays open until the client disconnects or the session ends.
        }

        void EndSession(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) return;
            List<EventStream> list;
            lock (streamsLock)
            {
                if (!streams.TryGetValue(sessionId, out list)) return;
                streams.Remove(sessionId);
            }
            foreach (var stream in list) stream.Close();
        }

        void Broadcast(JsonObject message) =>
            BroadcastRaw("event: message\ndata: " + message.ToJsonString(Compact) + "\n\n");

        void BroadcastRaw(string text)
        {
            var all = new List<KeyValuePair<string, EventStream>>();
            lock (streamsLock)
                foreach (var pair in streams)
                    foreach (var stream in pair.Value) all.Add(new KeyValuePair<string, EventStream>(pair.Key, stream));

            foreach (var pair in all)
            {
                if (pair.Value.Write(text)) continue;
                // The client went away: forget the stream.
                lock (streamsLock)
                {
                    if (streams.TryGetValue(pair.Key, out var list))
                    {
                        list.Remove(pair.Value);
                        if (list.Count == 0) streams.Remove(pair.Key);
                    }
                }
            }
        }

        /// <summary>One open GET /mcp response that we write Server-Sent Events into.</summary>
        sealed class EventStream
        {
            readonly HttpListenerResponse response;
            readonly object writeLock = new object();
            bool closed;

            public EventStream(HttpListenerResponse response) => this.response = response;

            /// <summary>Returns false if the stream is closed or the write failed.</summary>
            public bool Write(string text)
            {
                lock (writeLock)
                {
                    if (closed) return false;
                    try
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(text);
                        response.OutputStream.Write(bytes, 0, bytes.Length);
                        response.OutputStream.Flush();
                        return true;
                    }
                    catch
                    {
                        CloseLocked();
                        return false;
                    }
                }
            }

            public void Close()
            {
                lock (writeLock) CloseLocked();
            }

            void CloseLocked()
            {
                if (closed) return;
                closed = true;
                try { response.Close(); } catch { /* already gone */ }
            }
        }

        // ---- JSON-RPC helpers ----

        static JsonObject ToolResult(string text, bool isError) => new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            ["isError"] = isError,
        };

        static JsonObject Result(JsonNode id, JsonNode result) =>
            new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

        static JsonObject Error(JsonNode id, int code, string message) =>
            new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

        static bool IsLocalOrigin(string origin)
        {
            if (string.IsNullOrEmpty(origin)) return true; // non-browser clients like Claude Code send none
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
            return uri.IsLoopback;
        }

        static void SendJson(HttpListenerResponse response, JsonObject body, JsonSerializerOptions options = null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString(options ?? Compact));
            response.StatusCode = 200;
            response.ContentType = "application/json";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
            response.Close();
        }

        static void SendStatus(HttpListenerResponse response, int status)
        {
            response.StatusCode = status;
            response.ContentLength64 = 0;
            response.Close();
        }
    }
}
