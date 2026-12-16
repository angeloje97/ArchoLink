using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Collections.Concurrent;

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
    ///
    /// Security (issue #5), checked on every request in this order:
    /// 1. Only this computer can connect: LoopbackHttpServer listens on 127.0.0.1 and ::1 only.
    /// 2. The Host header must be localhost, 127.0.0.1 or [::1]. A web page using "DNS rebinding" (its own
    ///    domain name pointed at 127.0.0.1) still sends its own domain as Host, so it is refused.
    /// 3. A browser Origin header must be a local one. Other web pages are refused.
    /// 4. Every request except /health must carry "Authorization: Bearer &lt;connection key&gt;", so other
    ///    programs on this PC can't use the tools without the key the player gave their AI app.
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
        /// <summary>How tool results are written, so a preview shows exactly what the AI receives (issue #49).</summary>
        internal static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions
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
        readonly LoopbackHttpServer http;
        readonly Action<string> logWarning;
        volatile bool running;

        // Notifications queued from the game thread (QueueNotification), sent by their own thread so a slow
        // or dead client never makes the game wait.
        readonly BlockingCollection<JsonObject> outbox = new BlockingCollection<JsonObject>(new ConcurrentQueue<JsonObject>(), 1000);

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

        /// <summary>
        /// The connection key every request (except /health) must send as "Authorization: Bearer &lt;key&gt;".
        /// Read on every request, so a new key takes effect immediately. Null or empty turns the check off
        /// (only for tests).
        /// </summary>
        public Func<string> AccessToken { get; set; }

        /// <summary>
        /// Called (on a background thread) when a request is refused for a missing or wrong key, with a short
        /// reason. Used to tell the player in-game. Must be cheap and thread-safe.
        /// </summary>
        public Action<string> OnUnauthorized { get; set; }

        /// <summary>
        /// Optional one-line header put before every tool result as its own text item (the persona line, issue
        /// #45). Called on a background thread; null or empty means no header.
        /// </summary>
        public Func<string> ResultHeader { get; set; }

        /// <summary>Called (on a background thread) with each tool name before it runs. Must be cheap and thread-safe.</summary>
        public Action<string> OnToolCalled { get; set; }

        /// <summary>When a request was last refused for a missing or wrong key (UTC), or null.</summary>
        public DateTime? LastUnauthorizedUtc { get; private set; }

        public McpServer(int port, Action<string> logWarning)
        {
            Port = port;
            this.logWarning = logWarning;
            http = new LoopbackHttpServer(port, HandleRequest, logWarning);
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
            http.Start();
            running = true;
            new Thread(WatchLoop) { IsBackground = true, Name = "ArchoLink MCP watch" }.Start();
            new Thread(SendLoop) { IsBackground = true, Name = "ArchoLink MCP notifications" }.Start();
        }

        /// <summary>
        /// Queues a JSON-RPC notification for every connected client's event stream and returns at once. Safe to
        /// call from the game thread. If the queue is full (clients not reading), the notification is dropped.
        /// </summary>
        public bool QueueNotification(string method, JsonObject parameters)
        {
            var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
            if (parameters != null) message["params"] = parameters;
            return outbox.TryAdd(message);
        }

        void SendLoop()
        {
            try
            {
                foreach (var message in outbox.GetConsumingEnumerable())
                {
                    if (!running) break;
                    try { Broadcast(message); }
                    catch (Exception e) { logWarning("[ArchoLink] Could not send a notification: " + e.Message); }
                }
            }
            catch (ObjectDisposedException) { /* stopped */ }
        }

        public void Stop()
        {
            running = false;
            try { outbox.CompleteAdding(); } catch { /* already completed */ }
            try { http.Stop(); } catch { /* already stopped */ }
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
            while (running)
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

        void HandleRequest(HttpRequestData request, HttpResponseWriter response)
        {
            try
            {
                // Web pages may not talk to the server (DNS rebinding and cross-site protection, required by the
                // MCP spec): the Host must be this PC and any browser Origin must be a local page.
                if (!IsAllowedHost(request.Header("Host"), Port))
                {
                    SendError(response, 403, "Host not allowed. ArchoLink only answers requests to localhost.");
                    return;
                }
                if (!IsLocalOrigin(request.Header("Origin")))
                {
                    SendError(response, 403, "Requests from web pages are not allowed.");
                    return;
                }
                string path = request.Path.TrimEnd('/');

                // A simple "is it running?" check a player can open in a browser (and / so it doesn't look broken).
                if ((path == "/health" || path == "") && (request.Method == "GET" || request.Method == "HEAD"))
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

                // Everything past /health needs the connection key.
                string keyProblem = CheckAccessToken(request.Header("Authorization"));
                if (keyProblem != null)
                {
                    LastUnauthorizedUtc = DateTime.UtcNow;
                    try { OnUnauthorized?.Invoke(keyProblem); }
                    catch (Exception e) { logWarning("[ArchoLink] OnUnauthorized threw: " + e.Message); }
                    response.AddHeader("WWW-Authenticate", "Bearer realm=\"ArchoLink\"");
                    SendError(response, 401,
                        $"ArchoLink refused this connection: {keyProblem}. The player can copy a new setup prompt " +
                        "(which includes the key) from RimWorld: Options > Mod settings > ArchoLink > Copy setup prompt.");
                    return;
                }

                string sessionId = request.Header(SessionHeader);

                if (request.Method == "GET") { OpenEventStream(response, sessionId); return; }
                if (request.Method == "DELETE") { EndSession(sessionId); SendStatus(response, 200); return; }
                if (request.Method != "POST")
                {
                    response.AddHeader("Allow", "GET, POST, DELETE");
                    SendStatus(response, 405);
                    return;
                }

                string body = request.Body;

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
            try { OnToolCalled?.Invoke(name); }
            catch (Exception e) { logWarning($"[ArchoLink] Tool-call hook failed: {e.Message}"); }
            try
            {
                if (tool.ContentHandler != null)
                    return Result(id, WithHeader(new JsonObject { ["content"] = tool.ContentHandler(arguments), ["isError"] = false }));

                JsonNode output = tool.Handler(arguments);
                return Result(id, WithHeader(ToolResult(output?.ToJsonString(Pretty) ?? "null", isError: false)));
            }
            catch (McpToolException e)
            {
                return Result(id, WithHeader(ToolResult(e.Message, isError: true)));
            }
            catch (Exception e)
            {
                logWarning($"[ArchoLink] Tool '{name}' threw: {e}");
                return Result(id, ToolResult("Internal error: " + e.Message, isError: true));
            }
        }

        /// <summary>Puts the <see cref="ResultHeader"/> line first in a tool result's content.</summary>
        JsonObject WithHeader(JsonObject result)
        {
            string line;
            try { line = ResultHeader?.Invoke(); }
            catch { line = null; }
            if (!string.IsNullOrEmpty(line) && result["content"] is JsonArray content)
                content.Insert(0, new JsonObject { ["type"] = "text", ["text"] = line });
            return result;
        }

        // ---- Event streams (server-to-client messages) ----

        void OpenEventStream(HttpResponseWriter response, string sessionId)
        {
            response.AddHeader("Cache-Control", "no-cache");
            if (!string.IsNullOrEmpty(sessionId)) response.AddHeader(SessionHeader, sessionId);
            if (!response.StartStream(200, "text/event-stream")) return;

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
            readonly HttpResponseWriter response;

            public EventStream(HttpResponseWriter response) => this.response = response;

            /// <summary>Returns false if the stream is closed or the write failed.</summary>
            public bool Write(string text) => response.WriteChunk(text);

            public void Close() => response.EndStream();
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

        /// <summary>
        /// Null if the Authorization header carries the right key (or no key is required), otherwise a short
        /// reason. Compares in constant time so the key can't be guessed from response timing.
        /// </summary>
        string CheckAccessToken(string authorization)
        {
            string expected = AccessToken?.Invoke();
            if (string.IsNullOrEmpty(expected)) return null;
            const string prefix = "Bearer ";
            if (string.IsNullOrEmpty(authorization) || !authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return "no connection key was sent";
            byte[] given = Encoding.UTF8.GetBytes(authorization.Substring(prefix.Length).Trim());
            byte[] wanted = Encoding.UTF8.GetBytes(expected);
            return CryptographicOperations.FixedTimeEquals(given, wanted) ? null : "the connection key is wrong or out of date";
        }

        /// <summary>The Host header must name this PC (with our port, or no port).</summary>
        internal static bool IsAllowedHost(string host, int port)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string name = host.Trim().ToLowerInvariant();
            string portText = null;
            if (name.StartsWith("[", StringComparison.Ordinal))
            {
                int close = name.IndexOf(']');
                if (close < 0) return false;
                if (close + 1 < name.Length)
                {
                    if (name[close + 1] != ':') return false;
                    portText = name.Substring(close + 2);
                }
                name = name.Substring(0, close + 1);
            }
            else
            {
                int colon = name.IndexOf(':');
                if (colon >= 0)
                {
                    portText = name.Substring(colon + 1);
                    name = name.Substring(0, colon);
                }
            }
            if (portText != null && portText != port.ToString(System.Globalization.CultureInfo.InvariantCulture)) return false;
            return name == "localhost" || name == "127.0.0.1" || name == "[::1]";
        }

        static bool IsLocalOrigin(string origin)
        {
            if (string.IsNullOrEmpty(origin)) return true; // non-browser clients like Claude Code send none
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
            return uri.IsLoopback;
        }

        static void SendJson(HttpResponseWriter response, JsonObject body, JsonSerializerOptions options = null)
        {
            response.Send(200, "application/json", Encoding.UTF8.GetBytes(body.ToJsonString(options ?? Compact)));
        }

        /// <summary>An HTTP error with a short JSON explanation, for people and logs (not JSON-RPC).</summary>
        static void SendError(HttpResponseWriter response, int status, string message)
        {
            response.Send(status, "application/json",
                Encoding.UTF8.GetBytes(new JsonObject { ["error"] = message }.ToJsonString(Compact)));
        }

        static void SendStatus(HttpResponseWriter response, int status)
        {
            response.Send(status, null, null);
        }
    }
}
