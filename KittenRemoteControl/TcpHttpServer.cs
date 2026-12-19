using System.IO;
using System.Net;          // IPAddress — lives in System.Net.Primitives, which resolves fine.
using System.Reflection;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace KittenRemoteControl
{
    /// <summary>
    /// A parsed HTTP request handed to a route handler.
    /// </summary>
    public sealed class HttpRequest
    {
        public required string Method { get; init; }
        public required string Path { get; init; }
        /// <summary>Raw (still URL-encoded) query string, i.e. everything after '?'. Empty if none.</summary>
        public string RawQuery { get; init; } = "";
        public string Body { get; init; } = "";
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public CancellationToken CancellationToken { get; init; }
    }

    /// <summary>
    /// The response a route handler returns.
    /// </summary>
    public sealed class HttpResponse
    {
        public int StatusCode { get; set; } = 200;
        public string ContentType { get; set; } = "application/json";
        public string Body { get; set; } = "";
    }

    /// <summary>
    /// A minimal, dependency-free HTTP/1.1 server.
    ///
    /// IMPORTANT — why this uses reflection for the socket types:
    /// This mod is loaded by StarMap into a load context that cannot bind a direct
    /// <c>System.Net.Sockets</c> member reference from this assembly's IL. On CrossOver/Wine the JIT
    /// throws "MissingMethodException: System.Net.Sockets.TcpListener..ctor(IPAddress, Int32)" the
    /// moment it compiles a method that names a System.Net.Sockets type — even though the type
    /// exists in the runtime (System.Net.Primitives types such as IPAddress resolve fine; only
    /// System.Net.Sockets fails). We therefore never put a System.Net.Sockets token in our IL:
    /// TcpListener/TcpClient are created and driven via reflection (resolved at runtime through the
    /// default load context), and all I/O goes through the base System.IO.Stream type, which is in
    /// the core library and always resolvable. HttpListener is likewise avoided — its Start() calls
    /// the Windows HTTP Server API (http.sys), which Wine does not implement.
    /// </summary>
    public sealed class TcpHttpServer : IDisposable
    {
        private const int MaxHeaderBytes = 32 * 1024;
        private const int MaxBodyBytes = 1024 * 1024;
        private readonly int _port;
        private readonly IPAddress _bindAddress;
        private readonly HashSet<string> _allowedOrigins;
        private readonly Dictionary<string, Func<HttpRequest, HttpResponse>> _routes =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly List<PrefixRoute> _prefixRoutes = new();
        private readonly Dictionary<string, Func<HttpRequest, WebSocketSession, CancellationToken, Task>> _webSocketRoutes =
            new(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource? _cts;
        private Task? _listenerTask;
        private readonly object _lifecycleGate = new();
        private readonly object _clientsGate = new();
        private readonly Dictionary<object, Task> _clients = new();
        private readonly TimeSpan _requestTimeout;
        private bool _disposed;

        // Reflection handles for System.Net.Sockets, resolved in Start().
        private object? _listener;                 // System.Net.Sockets.TcpListener
        private MethodInfo? _acceptMethod;         // TcpListener.AcceptTcpClientAsync()
        private MethodInfo? _stopMethod;           // TcpListener.Stop()
        private PropertyInfo? _taskResultProp;     // Task<TcpClient>.Result
        private MethodInfo? _getStreamMethod;      // TcpClient.GetStream()

        public TcpHttpServer(int port = 8080, TimeSpan? requestTimeout = null,
            IPAddress? bindAddress = null, IEnumerable<string>? allowedOrigins = null)
        {
            _port = port;
            _bindAddress = bindAddress ?? IPAddress.Loopback;
            _allowedOrigins = new HashSet<string>(ServerConfiguration.NormalizeAllowedOrigins(allowedOrigins),
                StringComparer.OrdinalIgnoreCase);
            _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(15);
            if (_requestTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }

        public int Port => _port;
        public IPAddress BindAddress => _bindAddress;
        public int RouteCount => _routes.Count + _prefixRoutes.Count + _webSocketRoutes.Count;
        public bool IsRunning { get { lock (_lifecycleGate) return _listenerTask != null; } }

        /// <summary>Registers a handler for a given HTTP method and exact path.</summary>
        public void Map(string method, string path, Func<HttpRequest, HttpResponse> handler)
            => _routes[$"{method.ToUpperInvariant()} {path}"] = handler;

        public void MapGet(string path, Func<HttpRequest, HttpResponse> handler) => Map("GET", path, handler);
        public void MapPut(string path, Func<HttpRequest, HttpResponse> handler) => Map("PUT", path, handler);
        public void MapPost(string path, Func<HttpRequest, HttpResponse> handler) => Map("POST", path, handler);

        /// <summary>
        /// Registers a prefix route. The handler receives the unmatched remainder of the path,
        /// e.g. prefix "/api/" with request "/api/v.altitude" yields "v.altitude".
        /// Exact routes always win; the longest matching prefix is used otherwise.
        /// </summary>
        public void MapPrefix(string method, string prefix, Func<HttpRequest, string, HttpResponse> handler)
            => _prefixRoutes.Add(new(method.ToUpperInvariant(), prefix, handler));

        public void MapPrefixGet(string prefix, Func<HttpRequest, string, HttpResponse> handler)
            => MapPrefix("GET", prefix, handler);

        public void MapPrefixPost(string prefix, Func<HttpRequest, string, HttpResponse> handler)
            => MapPrefix("POST", prefix, handler);

        /// <summary>Registers a WebSocket handler for an exact path.</summary>
        public void MapWebSocket(string path, Func<HttpRequest, WebSocketSession, CancellationToken, Task> handler)
            => _webSocketRoutes[path] = handler;

        /// <summary>Starts accepting connections on a background task.</summary>
        public void Start()
        {
            lock (_lifecycleGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_listenerTask != null)
                    return;

                // Resolve System.Net.Sockets purely via reflection so no S.N.Sockets token appears in
                // this assembly's IL (see the class remarks for why that matters under StarMap/Wine).
                var socketsAsm = Assembly.Load("System.Net.Sockets");
                var tcpListenerType = socketsAsm.GetType("System.Net.Sockets.TcpListener", throwOnError: true)!;

                _listener = Activator.CreateInstance(tcpListenerType, _bindAddress, _port)!;
                _acceptMethod = tcpListenerType.GetMethod("AcceptTcpClientAsync", Type.EmptyTypes)!;
                _stopMethod = tcpListenerType.GetMethod("Stop", Type.EmptyTypes)!;
                tcpListenerType.GetMethod("Start", Type.EmptyTypes)!.Invoke(_listener, null);

                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _listenerTask = Task.Run(() => ListenAsync(token));
            }
        }

        /// <summary>Stop accepting, cancel/close clients, and finish handlers before returning.</summary>
        public void Stop()
        {
            lock (_lifecycleGate)
            {
                if (_cts == null) return;
                _cts.Cancel();
                try { _stopMethod?.Invoke(_listener, null); } catch { /* already stopped */ }
                // No client registration can happen after the accept loop has finished.
                _listenerTask?.GetAwaiter().GetResult();
                KeyValuePair<object, Task>[] clients;
                lock (_clientsGate) clients = _clients.ToArray();
                foreach (var client in clients)
                {
                    try { (client.Key as IDisposable)?.Dispose(); } catch { /* already closed */ }
                }
                Task.WhenAll(clients.Select(client => client.Value)).GetAwaiter().GetResult();
                _listenerTask = null;
                _listener = null;
                _cts.Dispose();
                _cts = null;
            }
        }

        private async Task ListenAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                object client;
                try
                {
                    // TcpClient client = await listener.AcceptTcpClientAsync();
                    var acceptTask = (Task)_acceptMethod!.Invoke(_listener, null)!;
                    await acceptTask.ConfigureAwait(false);

                    _taskResultProp ??= acceptTask.GetType().GetProperty("Result")!;
                    client = _taskResultProp.GetValue(acceptTask)!;
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[KittenRemoteControl] Error accepting client: {Unwrap(ex).Message}");
                    if (cancellationToken.IsCancellationRequested) break;
                    continue;
                }

                lock (_clientsGate)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        (client as IDisposable)?.Dispose();
                        break;
                    }
                    // Do not cancel task scheduling: its finally block must always close the socket.
                    _clients.Add(client, Task.Run(() => HandleClientAsync(client, cancellationToken)));
                }
            }
        }

        private async Task HandleClientAsync(object client, CancellationToken serverToken)
        {
            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            requestCts.CancelAfter(_requestTimeout);
            var token = requestCts.Token;
            try
            {
                using (client as IDisposable) // TcpClient implements IDisposable; closes the socket.
                {
                    // NetworkStream stream = client.GetStream();  (NetworkStream is a System.IO.Stream)
                    _getStreamMethod ??= client.GetType().GetMethod("GetStream", Type.EmptyTypes)!;
                    var stream = (Stream)_getStreamMethod.Invoke(client, null)!;

                    HttpRequest? request;
                    try
                    {
                        request = await ReadRequestAsync(stream, token);
                    }
                    catch (HttpRequestParseException ex)
                    {
                        await WriteResponseAsync(stream, new HttpResponse
                        {
                            StatusCode = ex.StatusCode,
                            Body = JsonSerializer.Serialize(new { error = ex.Message })
                        }, token);
                        return;
                    }
                    token.ThrowIfCancellationRequested();
                    if (request == null)
                        return;

                    ConnectionTracker.Record(RemoteIp(client), _port, $"{request.Method} {request.Path}");

                    HttpResponse response;
                    var origin = request.Headers.TryGetValue("Origin", out var rawOrigin)
                        ? MatchAllowedOrigin(rawOrigin)
                        : null;
                    var hasOrigin = request.Headers.ContainsKey("Origin");
                    var crossSiteWithoutOrigin = request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSite) &&
                        string.Equals(fetchSite, "cross-site", StringComparison.OrdinalIgnoreCase) && !hasOrigin;
                    if ((hasOrigin && origin == null) || crossSiteWithoutOrigin)
                    {
                        response = new HttpResponse
                        {
                            StatusCode = 403,
                            Body = JsonSerializer.Serialize(new { error = "Browser origin is not allowed" })
                        };
                    }
                    else if (IsWebSocketUpgrade(request) &&
                             _webSocketRoutes.TryGetValue(request.Path, out var webSocketHandler))
                    {
                        // A long-lived subscription must not inherit the one-shot request timeout.
                        requestCts.CancelAfter(Timeout.InfiniteTimeSpan);
                        var session = new WebSocketSession(stream);
                        await session.HandshakeAsync(request, token);
                        await webSocketHandler(request, session, token);
                        return;
                    }
                    else if (request.Method == "OPTIONS")
                    {
                        response = new HttpResponse { StatusCode = 204, Body = "" };
                    }
                    else
                    {
                        response = Dispatch(request);
                    }

                    if (requestCts.IsCancellationRequested && !serverToken.IsCancellationRequested)
                    {
                        response = new HttpResponse
                        {
                            StatusCode = 503,
                            Body = JsonSerializer.Serialize(new { error = "Request timed out before completion" })
                        };
                    }
                    await WriteResponseAsync(stream, response,
                        requestCts.IsCancellationRequested ? serverToken : token, origin);
                }
            }
            catch (Exception) when (requestCts.IsCancellationRequested)
            {
                // Expected on server shutdown or an abandoned/incomplete request.
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[KittenRemoteControl] Error handling client: {Unwrap(ex).Message}");
            }
            finally
            {
                lock (_clientsGate) _clients.Remove(client);
            }
        }

        private static Exception Unwrap(Exception ex)
            => ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;

        private static bool IsWebSocketUpgrade(HttpRequest request)
            => request.Method == "GET" &&
               request.Headers.TryGetValue("Upgrade", out var upgrade) &&
               string.Equals(upgrade, "websocket", StringComparison.OrdinalIgnoreCase);

        private HttpResponse Dispatch(HttpRequest request)
        {
            var key = $"{request.Method} {request.Path}";
            if (_routes.TryGetValue(key, out var exact))
                return Invoke(() => exact(request));

            PrefixRoute? match = null;
            foreach (var route in _prefixRoutes)
            {
                if (route.Method != request.Method ||
                    !request.Path.StartsWith(route.Prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (match == null || route.Prefix.Length > match.Prefix.Length)
                    match = route;
            }
            var selected = match;
            if (selected != null)
                return Invoke(() => selected.Handler(request,
                    Uri.UnescapeDataString(request.Path[selected.Prefix.Length..])));

            return new HttpResponse
            {
                StatusCode = 404,
                Body = JsonSerializer.Serialize(new { error = $"No route for {request.Method} {request.Path}" })
            };
        }

        private static HttpResponse Invoke(Func<HttpResponse> handler)
        {
            try { return handler(); }
            catch (Exception ex)
            {
                return new HttpResponse
                {
                    StatusCode = 500,
                    Body = JsonSerializer.Serialize(new { error = Unwrap(ex).Message })
                };
            }
        }

        private string? MatchAllowedOrigin(string origin)
        {
            try
            {
                var normalized = ServerConfiguration.NormalizeAllowedOrigins(new[] { origin })[0];
                return _allowedOrigins.Contains(normalized) ? normalized : null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private sealed record PrefixRoute(string Method, string Prefix,
            Func<HttpRequest, string, HttpResponse> Handler);

        private sealed class HttpRequestParseException : Exception
        {
            public HttpRequestParseException(int statusCode, string message) : base(message)
                => StatusCode = statusCode;

            public int StatusCode { get; }
        }

        // Extract the client IP from the accepted TcpClient via reflection (no System.Net.Sockets
        // token in our IL). IPEndPoint/IPAddress live in System.Net.Primitives, which resolves fine.
        private static string RemoteIp(object client)
        {
            try
            {
                var socket = client.GetType().GetProperty("Client")?.GetValue(client);
                var endpoint = socket?.GetType().GetProperty("RemoteEndPoint")?.GetValue(socket);
                if (endpoint is IPEndPoint ip)
                    return ip.Address.ToString();
                return endpoint?.ToString() ?? "?";
            }
            catch
            {
                return "?";
            }
        }

        private static async Task<HttpRequest?> ReadRequestAsync(Stream stream, CancellationToken token)
        {
            var buffer = new byte[8192];
            var received = new List<byte>();
            int headerEnd = -1;

            // Read until the end of the header block (\r\n\r\n) is found.
            while (headerEnd < 0)
            {
                var read = await stream.ReadAsync(buffer, token);
                if (read == 0)
                    return null;

                received.AddRange(new ArraySegment<byte>(buffer, 0, read));
                headerEnd = IndexOfDoubleCrlf(received);

                if (headerEnd < 0 && received.Count > MaxHeaderBytes)
                    throw new HttpRequestParseException(431, "Request headers are too large");
            }

            if (headerEnd < 0 || headerEnd > MaxHeaderBytes)
                throw new HttpRequestParseException(431, "Request headers are too large or incomplete");

            var headerText = Encoding.ASCII.GetString(received.ToArray(), 0, headerEnd);
            var lines = headerText.Split("\r\n");
            if (lines.Length == 0)
                return null;

            var requestLine = lines[0].Split(' ');
            if (requestLine.Length != 3 || requestLine[0].Length == 0 || requestLine[1].Length == 0 ||
                requestLine[2] is not ("HTTP/1.0" or "HTTP/1.1"))
                throw new HttpRequestParseException(400, "Malformed request line");

            var method = requestLine[0].ToUpperInvariant();
            var rawPath = requestLine[1];
            var queryIdx = rawPath.IndexOf('?');
            var path = queryIdx >= 0 ? rawPath[..queryIdx] : rawPath;
            var query = queryIdx >= 0 ? rawPath[(queryIdx + 1)..] : "";

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < lines.Length; i++)
            {
                var colon = lines[i].IndexOf(':');
                if (colon <= 0)
                    throw new HttpRequestParseException(400, "Malformed request header");
                var key = lines[i][..colon].Trim();
                var value = lines[i][(colon + 1)..].Trim();
                if (key.Length == 0 || !headers.TryAdd(key, value))
                    throw new HttpRequestParseException(400, "Empty or duplicate request header");
            }

            if (headers.ContainsKey("Transfer-Encoding"))
                throw new HttpRequestParseException(400, "Transfer-Encoding is not supported");
            if (headers.ContainsKey("Expect"))
                throw new HttpRequestParseException(417, "Expect: 100-continue is not supported");

            var contentLength = 0;
            if (headers.TryGetValue("Content-Length", out var clStr))
            {
                if (!int.TryParse(clStr, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength) || contentLength < 0)
                    throw new HttpRequestParseException(400, "Invalid Content-Length");
                if (contentLength > MaxBodyBytes)
                    throw new HttpRequestParseException(413, "Request body is too large");
            }

            // Body bytes already read past the header terminator.
            var bodyStart = headerEnd + 4;
            var bodyBytes = new List<byte>();
            if (received.Count > bodyStart)
            {
                if (received.Count - bodyStart > contentLength)
                    throw new HttpRequestParseException(400, "Request contains bytes beyond Content-Length");
                bodyBytes.AddRange(received.GetRange(bodyStart, received.Count - bodyStart));
            }

            // Read the rest of the body up to Content-Length.
            while (bodyBytes.Count < contentLength)
            {
                var read = await stream.ReadAsync(buffer, token);
                if (read == 0)
                    return null;
                if (bodyBytes.Count + read > contentLength)
                    throw new HttpRequestParseException(400, "Request contains bytes beyond Content-Length");
                bodyBytes.AddRange(new ArraySegment<byte>(buffer, 0, read));
            }

            var body = contentLength > 0
                ? Encoding.UTF8.GetString(bodyBytes.ToArray(), 0, Math.Min(contentLength, bodyBytes.Count))
                : "";

            return new HttpRequest
            {
                Method = method,
                Path = path,
                RawQuery = query,
                Body = body,
                Headers = headers,
                CancellationToken = token
            };
        }

        private static int IndexOfDoubleCrlf(List<byte> data)
        {
            for (var i = 0; i + 3 < data.Count; i++)
            {
                if (data[i] == (byte)'\r' && data[i + 1] == (byte)'\n' &&
                    data[i + 2] == (byte)'\r' && data[i + 3] == (byte)'\n')
                    return i;
            }
            return -1;
        }

        private static async Task WriteResponseAsync(Stream stream, HttpResponse response, CancellationToken token,
            string? allowedOrigin = null)
        {
            var bodyBytes = Encoding.UTF8.GetBytes(response.Body ?? "");

            var head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(response.StatusCode).Append(' ')
                .Append(ReasonPhrase(response.StatusCode)).Append("\r\n");
            head.Append("Content-Type: ").Append(response.ContentType).Append("; charset=utf-8\r\n");
            head.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
            if (allowedOrigin != null)
            {
                head.Append("Access-Control-Allow-Origin: ").Append(allowedOrigin).Append("\r\n");
                head.Append("Access-Control-Allow-Methods: GET, PUT, POST, OPTIONS\r\n");
                head.Append("Access-Control-Allow-Headers: Content-Type\r\n");
                head.Append("Vary: Origin\r\n");
            }
            head.Append("Connection: close\r\n");
            head.Append("\r\n");

            var headBytes = Encoding.ASCII.GetBytes(head.ToString());
            await stream.WriteAsync(headBytes, token);
            if (bodyBytes.Length > 0)
                await stream.WriteAsync(bodyBytes, token);
            await stream.FlushAsync(token);
        }

        private static string ReasonPhrase(int code) => code switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            413 => "Payload Too Large",
            417 => "Expectation Failed",
            431 => "Request Header Fields Too Large",
            500 => "Internal Server Error",
            503 => "Service Unavailable",
            _ => "Status"
        };

        public void Dispose()
        {
            lock (_lifecycleGate)
            {
                if (_disposed) return;
                Stop();
                _disposed = true;
            }
        }
    }
}
