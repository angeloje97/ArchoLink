using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ArchoLink.Mcp
{
    /// <summary>One HTTP request, already fully read (headers and body).</summary>
    public sealed class HttpRequestData
    {
        public string Method;
        /// <summary>The path without the query string, e.g. "/mcp".</summary>
        public string Path;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body = "";
        public IPEndPoint RemoteEndPoint;

        public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>
    /// Writes the reply to one request: either a whole response (Send) or a long-lived stream of chunks
    /// (StartStream / WriteChunk / EndStream), used for Server-Sent Events.
    /// </summary>
    public sealed class HttpResponseWriter
    {
        readonly Stream stream;
        readonly TcpClient client;
        readonly bool headOnly;
        readonly List<KeyValuePair<string, string>> headers = new List<KeyValuePair<string, string>>();
        readonly object writeLock = new object();

        internal bool Sent { get; private set; }
        /// <summary>True once StartStream handed the connection to a stream; the connection loop then lets go of it.</summary>
        internal bool Detached { get; private set; }
        internal bool KeepAlive = true;
        bool streamClosed;

        internal HttpResponseWriter(Stream stream, TcpClient client, bool headOnly)
        {
            this.stream = stream;
            this.client = client;
            this.headOnly = headOnly;
        }

        public void AddHeader(string name, string value) => headers.Add(new KeyValuePair<string, string>(name, value));

        /// <summary>Sends a complete response. contentType may be null when there is no body.</summary>
        public void Send(int status, string contentType, byte[] body)
        {
            if (Sent) return;
            Sent = true;
            body = body ?? Array.Empty<byte>();
            var head = StatusLine(status);
            if (contentType != null) head.Append("Content-Type: ").Append(contentType).Append("\r\n");
            head.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            AppendHeaders(head);
            head.Append(KeepAlive ? "Connection: keep-alive\r\n" : "Connection: close\r\n");
            head.Append("\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
            stream.Write(headBytes, 0, headBytes.Length);
            if (!headOnly && body.Length > 0) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        /// <summary>
        /// Starts a chunked response that stays open (Server-Sent Events). The connection now belongs to the
        /// caller, who must call EndStream when done. Returns false if the client is already gone.
        /// </summary>
        public bool StartStream(int status, string contentType)
        {
            if (Sent) return false;
            Sent = true;
            Detached = true;
            var head = StatusLine(status);
            head.Append("Content-Type: ").Append(contentType).Append("\r\n");
            head.Append("Transfer-Encoding: chunked\r\n");
            AppendHeaders(head);
            head.Append("Connection: close\r\n\r\n");
            try
            {
                byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
                lock (writeLock)
                {
                    stream.Write(headBytes, 0, headBytes.Length);
                    stream.Flush();
                }
                return true;
            }
            catch
            {
                EndStream();
                return false;
            }
        }

        /// <summary>Writes one chunk of a stream. Returns false (and closes the stream) if the client is gone.</summary>
        public bool WriteChunk(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            lock (writeLock)
            {
                if (streamClosed) return false;
                try
                {
                    byte[] size = Encoding.ASCII.GetBytes(data.Length.ToString("X", CultureInfo.InvariantCulture) + "\r\n");
                    stream.Write(size, 0, size.Length);
                    stream.Write(data, 0, data.Length);
                    stream.Write(CrLf, 0, CrLf.Length);
                    stream.Flush();
                    return true;
                }
                catch
                {
                    CloseLocked(sendFinalChunk: false);
                    return false;
                }
            }
        }

        /// <summary>Ends a stream started with StartStream and closes the connection.</summary>
        public void EndStream()
        {
            lock (writeLock) CloseLocked(sendFinalChunk: true);
        }

        void CloseLocked(bool sendFinalChunk)
        {
            if (streamClosed) return;
            streamClosed = true;
            if (sendFinalChunk)
            {
                try
                {
                    byte[] end = Encoding.ASCII.GetBytes("0\r\n\r\n");
                    stream.Write(end, 0, end.Length);
                    stream.Flush();
                }
                catch { /* client already gone */ }
            }
            try { client.Close(); } catch { /* already closed */ }
        }

        static readonly byte[] CrLf = { (byte)'\r', (byte)'\n' };

        static StringBuilder StatusLine(int status) =>
            new StringBuilder("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Reason(status)).Append("\r\n");

        void AppendHeaders(StringBuilder head)
        {
            foreach (var pair in headers) head.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
        }

        static string Reason(int status)
        {
            switch (status)
            {
                case 100: return "Continue";
                case 200: return "OK";
                case 202: return "Accepted";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 413: return "Payload Too Large";
                case 431: return "Request Header Fields Too Large";
                case 500: return "Internal Server Error";
                case 501: return "Not Implemented";
                case 503: return "Service Unavailable";
                default: return "Status";
            }
        }
    }

    /// <summary>
    /// A minimal HTTP/1.1 server that listens only on this computer's loopback addresses (127.0.0.1 and ::1),
    /// so nothing on the network can connect to it at all.
    ///
    /// Why not .NET's HttpListener: on Windows it goes through the system HTTP service (http.sys), which
    /// listens on every network address and only filters by the Host header. Another computer could reach
    /// the server just by sending "Host: localhost". Binding to loopback needs admin rights there, so this
    /// class opens its own loopback sockets instead (issue #5).
    ///
    /// It supports what MCP clients need: keep-alive, Content-Length and chunked request bodies,
    /// "Expect: 100-continue", and long-lived chunked responses for Server-Sent Events.
    /// </summary>
    public sealed class LoopbackHttpServer
    {
        const int MaxHeaderBytes = 32 * 1024;
        const int MaxBodyBytes = 16 * 1024 * 1024;
        const int MaxConnections = 64;
        const int IdleTimeoutMs = 120_000;

        readonly int port;
        readonly Action<HttpRequestData, HttpResponseWriter> handler;
        readonly Action<string> logWarning;
        readonly List<TcpListener> listeners = new List<TcpListener>();
        int openConnections;
        volatile bool running;

        public LoopbackHttpServer(int port, Action<HttpRequestData, HttpResponseWriter> handler, Action<string> logWarning)
        {
            this.port = port;
            this.handler = handler;
            this.logWarning = logWarning;
        }

        public bool IsRunning => running;

        /// <summary>Opens the loopback sockets. Throws (e.g. SocketException) if the IPv4 port is taken.</summary>
        public void Start()
        {
            // IPv4 is required. IPv6 is best effort: some PCs have it switched off, and "localhost" then
            // resolves to 127.0.0.1 anyway.
            listeners.Add(Open(IPAddress.Loopback, required: true));
            var v6 = Open(IPAddress.IPv6Loopback, required: false);
            if (v6 != null) listeners.Add(v6);

            running = true;
            foreach (var listener in listeners)
            {
                var l = listener;
                new Thread(() => AcceptLoop(l)) { IsBackground = true, Name = "ArchoLink HTTP accept" }.Start();
            }
        }

        TcpListener Open(IPAddress address, bool required)
        {
            var listener = new TcpListener(address, port);
            try
            {
                // Don't let another program bind the same port alongside us and steal connections.
                listener.ExclusiveAddressUse = true;
                listener.Start();
                return listener;
            }
            catch (Exception e)
            {
                try { listener.Stop(); } catch { /* never started */ }
                if (required) throw;
                logWarning($"[ArchoLink] Not listening on {address} (IPv6): {e.Message}. IPv4 still works.");
                return null;
            }
        }

        public void Stop()
        {
            running = false;
            foreach (var listener in listeners)
            {
                try { listener.Stop(); } catch { /* already stopped */ }
            }
        }

        void AcceptLoop(TcpListener listener)
        {
            while (running)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { if (!running) break; continue; }

                if (Interlocked.Increment(ref openConnections) > MaxConnections)
                {
                    Interlocked.Decrement(ref openConnections);
                    try { client.Close(); } catch { /* ignore */ }
                    continue;
                }
                new Thread(() => Serve(client)) { IsBackground = true, Name = "ArchoLink HTTP connection" }.Start();
            }
        }

        void Serve(TcpClient client)
        {
            bool detached = false;
            try
            {
                var remote = client.Client.RemoteEndPoint as IPEndPoint;
                // Belt and braces: the sockets are loopback-only, so this should never trigger.
                if (remote == null || !IPAddress.IsLoopback(remote.Address)) return;

                client.ReceiveTimeout = IdleTimeoutMs;
                client.NoDelay = true;
                var stream = client.GetStream();
                var reader = new RequestReader(stream);

                while (running)
                {
                    HttpRequestData request;
                    int error;
                    try { request = reader.Read(out error); }
                    catch (IOException) { return; } // closed or idle timeout

                    if (request == null && error == 0) return; // client closed between requests
                    if (request == null)
                    {
                        var bad = new HttpResponseWriter(stream, client, headOnly: false) { KeepAlive = false };
                        bad.Send(error, null, null);
                        return;
                    }
                    request.RemoteEndPoint = remote;

                    var response = new HttpResponseWriter(stream, client, headOnly: request.Method == "HEAD")
                    {
                        KeepAlive = WantsKeepAlive(request),
                    };
                    try { handler(request, response); }
                    catch (Exception e)
                    {
                        logWarning("[ArchoLink] HTTP request failed: " + e);
                        if (!response.Sent)
                        {
                            response.KeepAlive = false;
                            try { response.Send(500, null, null); } catch { /* client gone */ }
                        }
                        return;
                    }

                    if (response.Detached) { detached = true; return; }
                    if (!response.Sent) response.Send(500, null, null);
                    if (!response.KeepAlive) return;
                }
            }
            catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException)
            {
                // Client went away mid-request: nothing to do.
            }
            catch (Exception e)
            {
                logWarning("[ArchoLink] HTTP connection failed: " + e);
            }
            finally
            {
                Interlocked.Decrement(ref openConnections);
                if (!detached)
                {
                    try { client.Close(); } catch { /* already closed */ }
                }
            }
        }

        static bool WantsKeepAlive(HttpRequestData request)
        {
            string connection = request.Header("Connection") ?? "";
            if (connection.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return true;
        }

        /// <summary>Reads requests off one connection, keeping any bytes that belong to the next request.</summary>
        sealed class RequestReader
        {
            readonly NetworkStream stream;
            byte[] buffer = new byte[8192];
            int start, end;

            public RequestReader(NetworkStream stream) => this.stream = stream;

            /// <summary>
            /// Returns the next request, or null with error 0 when the client closed the connection cleanly,
            /// or null with an HTTP status code when the request is malformed or too big.
            /// </summary>
            public HttpRequestData Read(out int error)
            {
                error = 0;
                int headerEnd;
                while ((headerEnd = IndexOfHeaderEnd()) < 0)
                {
                    if (end - start >= MaxHeaderBytes) { error = 431; return null; }
                    if (!Fill())
                    {
                        if (end > start) error = 400;
                        return null;
                    }
                }

                string head = Encoding.ASCII.GetString(buffer, start, headerEnd - start);
                start = headerEnd + 4;

                string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                string[] requestLine = lines[0].Split(' ');
                if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) { error = 400; return null; }

                var request = new HttpRequestData { Method = requestLine[0].ToUpperInvariant() };
                string target = requestLine[1];
                int query = target.IndexOf('?');
                request.Path = query >= 0 ? target.Substring(0, query) : target;
                if (!request.Path.StartsWith("/", StringComparison.Ordinal)) { error = 400; return null; }

                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) { error = 400; return null; }
                    string name = lines[i].Substring(0, colon).Trim();
                    string value = lines[i].Substring(colon + 1).Trim();
                    if (request.Headers.TryGetValue(name, out var existing))
                    {
                        // Two Host headers is a classic smuggling trick: refuse it outright.
                        if (name.Equals("Host", StringComparison.OrdinalIgnoreCase)) { error = 400; return null; }
                        request.Headers[name] = existing + ", " + value;
                    }
                    else
                    {
                        request.Headers[name] = value;
                    }
                }

                if (string.Equals(request.Header("Expect"), "100-continue", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(cont, 0, cont.Length);
                    stream.Flush();
                }

                byte[] body;
                string transfer = request.Header("Transfer-Encoding");
                string lengthText = request.Header("Content-Length");
                if (transfer != null)
                {
                    if (!transfer.Equals("chunked", StringComparison.OrdinalIgnoreCase) || lengthText != null) { error = 400; return null; }
                    body = ReadChunked(out error);
                    if (body == null) return null;
                }
                else if (lengthText != null)
                {
                    if (!long.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out long length)) { error = 400; return null; }
                    if (length > MaxBodyBytes) { error = 413; return null; }
                    body = ReadExactly((int)length);
                    if (body == null) { error = 400; return null; }
                }
                else
                {
                    body = Array.Empty<byte>();
                }

                request.Body = Encoding.UTF8.GetString(body);
                return request;
            }

            byte[] ReadChunked(out int error)
            {
                error = 0;
                var body = new MemoryStream();
                while (true)
                {
                    string sizeLine = ReadLine();
                    if (sizeLine == null) { error = 400; return null; }
                    int semicolon = sizeLine.IndexOf(';');
                    if (semicolon >= 0) sizeLine = sizeLine.Substring(0, semicolon);
                    if (!int.TryParse(sizeLine.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int size) || size < 0)
                    {
                        error = 400;
                        return null;
                    }
                    if (size == 0)
                    {
                        // Skip optional trailers up to the blank line.
                        string trailer;
                        do { trailer = ReadLine(); } while (!string.IsNullOrEmpty(trailer));
                        return body.ToArray();
                    }
                    if (body.Length + size > MaxBodyBytes) { error = 413; return null; }
                    byte[] chunk = ReadExactly(size);
                    if (chunk == null || ReadLine() != "") { error = 400; return null; }
                    body.Write(chunk, 0, chunk.Length);
                }
            }

            string ReadLine()
            {
                while (true)
                {
                    for (int i = start; i + 1 < end; i++)
                    {
                        if (buffer[i] == '\r' && buffer[i + 1] == '\n')
                        {
                            string line = Encoding.ASCII.GetString(buffer, start, i - start);
                            start = i + 2;
                            return line;
                        }
                    }
                    if (end - start >= MaxHeaderBytes) return null;
                    if (!Fill()) return null;
                }
            }

            byte[] ReadExactly(int count)
            {
                var result = new byte[count];
                int copied = 0;
                while (copied < count)
                {
                    if (start == end && !Fill()) return null;
                    int take = Math.Min(count - copied, end - start);
                    Buffer.BlockCopy(buffer, start, result, copied, take);
                    start += take;
                    copied += take;
                }
                return result;
            }

            int IndexOfHeaderEnd()
            {
                for (int i = start; i + 3 < end; i++)
                {
                    if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                        return i;
                }
                return -1;
            }

            /// <summary>Reads more bytes from the socket. Returns false when the client closed the connection.</summary>
            bool Fill()
            {
                if (start > 0)
                {
                    Buffer.BlockCopy(buffer, start, buffer, 0, end - start);
                    end -= start;
                    start = 0;
                }
                if (end == buffer.Length)
                {
                    if (buffer.Length >= MaxHeaderBytes * 4) return false;
                    Array.Resize(ref buffer, buffer.Length * 2);
                }
                int read = stream.Read(buffer, end, buffer.Length - end);
                if (read <= 0) return false;
                end += read;
                return true;
            }
        }
    }
}
