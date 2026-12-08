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

        /// <summary>Returns JSON that is sent back to the AI as text. Use this or ContentHandler.</summary>
        public Func<JsonObject, JsonNode> Handler;

        /// <summary>Returns MCP content blocks directly (see McpContent), for tools that send images.</summary>
        public Func<JsonObject, JsonArray> ContentHandler;

        /// <summary>
        /// Optional on/off switch, checked on every request. When it returns false the tool is left out
        /// of tools/list and can't be called, as if it didn't exist. Leave null for always on.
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
    public sealed class McpToolException : Exception
    {
        public McpToolException(string message) : base(message) { }
    }

    /// <summary>
    /// A small MCP server using the "Streamable HTTP" transport: the client POSTs one JSON-RPC
    /// message to /mcp and gets the JSON-RPC reply back in the HTTP response.
    ///
    /// It deliberately knows nothing about RimWorld. Game access lives in the tools, which keeps this
    /// class testable outside the game.
    /// </summary>
    public sealed class McpServer
    {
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

        readonly Dictionary<string, McpTool> tools = new Dictionary<string, McpTool>();
        readonly HttpListener listener = new HttpListener();
        readonly Action<string> logWarning;

        public int Port { get; }
        public string Url => $"http://localhost:{Port}/mcp";
        public string Instructions { get; set; }

        public McpServer(int port, Action<string> logWarning)
        {
            Port = port;
            this.logWarning = logWarning;
            // "localhost" (not "+" or "*") keeps it reachable only from this PC and needs no admin rights.
            listener.Prefixes.Add($"http://localhost:{port}/");
        }

        /// <summary>Register tools before calling Start.</summary>
        public void AddTool(McpTool tool) => tools[tool.Name] = tool;

        public void Start()
        {
            listener.Start();
            var thread = new Thread(AcceptLoop) { IsBackground = true, Name = "ArchoLink MCP" };
            thread.Start();
        }

        public void Stop()
        {
            try { listener.Stop(); } catch { /* already stopped */ }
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
                if (request.Url.AbsolutePath.TrimEnd('/') != "/mcp") { SendStatus(response, 404); return; }

                // GET would open a server-to-client event stream. We never push messages, so we don't offer one.
                if (request.HttpMethod != "POST")
                {
                    response.AddHeader("Allow", "POST");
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

                JsonNode id = obj["id"]?.DeepClone();
                string method = obj["method"]?.GetValue<string>();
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
                    string version = Array.IndexOf(SupportedProtocolVersions, requested) >= 0 ? requested : SupportedProtocolVersions[0];
                    var result = new JsonObject
                    {
                        ["protocolVersion"] = version,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "archolink", ["version"] = "0.1.0" },
                    };
                    if (!string.IsNullOrEmpty(Instructions)) result["instructions"] = Instructions;
                    return Result(id, result);
                }
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                {
                    var list = new JsonArray();
                    foreach (var tool in tools.Values)
                    {
                        if (!tool.Enabled) continue;
                        list.Add(new JsonObject
                        {
                            ["name"] = tool.Name,
                            ["description"] = tool.Description,
                            ["inputSchema"] = tool.InputSchema.DeepClone(),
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
            if (name == null || !tools.TryGetValue(name, out var tool) || !tool.Enabled)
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

        static void SendJson(HttpListenerResponse response, JsonObject body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString(Compact));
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
