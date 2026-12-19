using System.Net;
using System.Net.Sockets;
using System.Text;
using KittenRemoteControl;

static void Check(bool value, string name)
{
    if (!value) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

static void CheckThrows<T>(Action action, string name) where T : Exception
{
    try { action(); }
    catch (T) { Console.WriteLine("PASS " + name); return; }
    throw new Exception(name);
}

static async Task CheckCanceled(Task task, string name)
{
    try { await task; }
    catch (OperationCanceledException) { Console.WriteLine("PASS " + name); return; }
    throw new Exception(name);
}

static async Task CheckThrowsAsync<T>(Task task, string name) where T : Exception
{
    try { await task; }
    catch (T) { Console.WriteLine("PASS " + name); return; }
    throw new Exception(name);
}

static int AvailablePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

static async Task<TcpClient> Connect(int port, string fragment)
{
    var client = new TcpClient();
    await client.ConnectAsync(IPAddress.Loopback, port);
    if (fragment.Length > 0)
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(fragment));
    return client;
}

static TcpHttpServer ManagedServer(int port, IPAddress bindAddress, string[] allowedOrigins)
{
    var server = new TcpHttpServer(port, bindAddress: bindAddress, allowedOrigins: allowedOrigins);
    server.MapGet("/probe", _ => new HttpResponse { Body = "OK" });
    return server;
}

static async Task<string> ReadResponse(TcpClient client)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
    return await reader.ReadToEndAsync(timeout.Token);
}

static async Task ExpectClosed(TcpClient client)
{
    try
    {
        Check(await ReadResponse(client) == "", "abandoned client closed without response");
    }
    catch (IOException) { Console.WriteLine("PASS abandoned client reset"); }
    catch (SocketException) { Console.WriteLine("PASS abandoned client reset"); }
}

var body = new TestBody();
Check(OrbitTelemetry.MeanRadius(body) == 6371000, "mean radius uses sea level, not near-surface radius");
Check(6578000 - OrbitTelemetry.MeanRadius(body) == 207000, "orbital elevation is 207 km");
Check(OrbitTelemetry.MeanRadius(null) == 0, "missing body retains zero fallback");
Check(ServerConfiguration.ResolveBindAddress(null, false).Equals(IPAddress.Loopback), "server configuration defaults to loopback");
Check(ServerConfiguration.ResolveBindAddress(null, true).Equals(IPAddress.Any), "unsafe LAN opt-in defaults to all interfaces");
CheckThrows<InvalidOperationException>(() => ServerConfiguration.ResolveBindAddress("0.0.0.0", false),
    "non-loopback bind requires explicit unsafe LAN opt-in");
CheckThrows<ArgumentException>(() => ServerConfiguration.ResolveBindAddress("not-an-address", true),
    "invalid bind address is rejected");
Check(ServerConfiguration.ParseAllowedOrigins(" http://localhost:8000, https://example.test ").SequenceEqual(
    new[] { "http://localhost:8000", "https://example.test" }), "allowed origins are parsed as exact entries");
var scale = TelemachusInputScale.Parse("0,1023");
Check(Math.Abs(scale.Apply("512") - 512.0 / 1023.0) < 1e-12, "Telemachus scale maps global batch inputs to zero-to-one");
Check(Math.Abs(TelemachusInputScale.Parse("0,100").Apply("50") - 0.5) < 1e-12,
    "Telemachus per-command scale maps inputs to zero-to-one");
CheckThrows<FormatException>(() => TelemachusInputScale.Parse("0,0"), "zero-width Telemachus scale is rejected");
CheckThrows<FormatException>(() => scale.Apply("NaN"), "non-finite scaled command is rejected");
Check(TelemachusStageSelection.CurrentFiringStage(new double[] { 0, 0, 0 }) == -1,
    "idle stage selection reports unavailable");
Check(TelemachusStageSelection.CurrentFiringStage(new double[] { 0, 5, 3 }) == 1,
    "stage selection chooses the thrusting sequence");

var tracker = new StageDeltaVTracker();
var craftA = new object();
var craftB = new object();
Check(tracker.Update(craftA, 0, 9000).max == 9000, "first stage peak");
Check(tracker.Update(craftA, 0, 6000).max == 9000, "burn retains peak");
Check(tracker.Update(craftB, 0, 3000).max == 3000, "switching craft at same stage resets peak");
Check(tracker.Update(craftB, 1, 1500).max == 1500, "switching stage resets peak");
Check(tracker.Update(null, -1, -1) == (-1, -1), "no vehicle clears cache");
Check(tracker.Update(craftB, 1, 1000).max == 1000, "reacquiring vehicle starts new peak");
tracker.Reset();
Check(tracker.Update(craftB, 1, 500).max == 500, "unload clears peak");

int actions = 0;
MainThreadDispatcher.Enqueue(() => actions++);
MainThreadDispatcher.Clear();
MainThreadDispatcher.Drain();
Check(actions == 0, "unload discards queued commands");

var actionThreadId = 0;
var dispatched = Task.Run(() => MainThreadDispatcher.Invoke(() =>
{
    actionThreadId = Environment.CurrentManagedThreadId;
    return 42;
}));
await Task.Delay(50);
var uiThreadId = Environment.CurrentManagedThreadId;
Check(!dispatched.IsCompleted, "main-thread command waits for UI drain");
MainThreadDispatcher.Drain();
Check(await dispatched.WaitAsync(TimeSpan.FromSeconds(1)) == 42 && actionThreadId == uiThreadId,
    "main-thread command returns result on UI thread");

var expectedCraft = new object();
object? selectedCraft = expectedCraft;
int guardedAction = 0;
var guardedCommand = Task.Run(() => ControlCommandExecutor.Execute(expectedCraft, () => selectedCraft,
    () => Interlocked.Increment(ref guardedAction)));
await Task.Delay(50);
selectedCraft = new object();
MainThreadDispatcher.Drain();
await CheckThrowsAsync<InvalidOperationException>(guardedCommand, "craft switch cancels a queued command");
Check(guardedAction == 0, "craft switch prevents command from targeting the new vessel");

using (var cancellation = new CancellationTokenSource())
{
    int canceledAction = 0;
    var pending = Task.Run(() => MainThreadDispatcher.Invoke(() => Interlocked.Increment(ref canceledAction), cancellation.Token));
    await Task.Delay(50);
    cancellation.Cancel();
    await CheckCanceled(pending, "timed-out main-thread command completes as canceled");
    MainThreadDispatcher.Drain();
    Check(canceledAction == 0, "canceled command does not execute on a later frame");
}

int unloadingAction = 0;
var unloading = Task.Run(() => MainThreadDispatcher.Invoke(() => Interlocked.Increment(ref unloadingAction)));
await Task.Delay(50);
MainThreadDispatcher.StopAccepting();
await CheckCanceled(unloading, "unload releases a waiting command");
MainThreadDispatcher.Drain();
Check(unloadingAction == 0, "unload cancels queued mutation");
MainThreadDispatcher.StartAccepting();

var port = AvailablePort();
int handled = 0;
using (var server = new TcpHttpServer(port, allowedOrigins: new[] { "http://localhost:8000" }))
{
    Check(server.BindAddress.Equals(IPAddress.Loopback), "server defaults to loopback binding");
    server.MapPost("/probe", request => { Interlocked.Increment(ref handled); return new HttpResponse { Body = request.Body }; });
    server.Start();
    using (var client = await Connect(port, "POST /probe HTTP/1.0\r\nHost: localhost\r\nContent-Length: 2\r\n\r\n{"))
    {
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("}"));
        var response = await ReadResponse(client);
        Check(response.StartsWith("HTTP/1.1 200") && response.EndsWith("{}"), "fragmented MicroBlocks-style POST works");
    }

    using (var client = await Connect(port, "POST /probe HTTP/1.1\r\nHost: localhost\r\nOrigin: https://attacker.example\r\nContent-Length: 0\r\n\r\n"))
        Check((await ReadResponse(client)).StartsWith("HTTP/1.1 403"), "unapproved browser origin is rejected");
    Check(handled == 1, "unapproved origin cannot dispatch a command");

    using (var client = await Connect(port, "POST /probe HTTP/1.1\r\nHost: localhost\r\nSec-Fetch-Site: cross-site\r\nContent-Length: 0\r\n\r\n"))
        Check((await ReadResponse(client)).StartsWith("HTTP/1.1 403"), "cross-site browser request without Origin is rejected");
    Check(handled == 1, "cross-site request cannot dispatch a command");

    using (var client = await Connect(port, "POST /probe HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n4\r\ntrue\r\n0\r\n\r\n"))
        Check((await ReadResponse(client)).StartsWith("HTTP/1.1 400"), "chunked request is rejected before dispatch");
    Check(handled == 1, "chunked request cannot dispatch a command");

    using (var client = await Connect(port, "POST /probe HTTP/1.1\r\nHost: localhost\r\nContent-Length: invalid\r\n\r\n"))
        Check((await ReadResponse(client)).StartsWith("HTTP/1.1 400"), "invalid content length is rejected");
    Check(handled == 1, "invalid content length cannot dispatch a command");

    using (var client = await Connect(port, "POST /probe HTTP/1.1\r\nHost: localhost\r\nExpect: 100-continue\r\nContent-Length: 2\r\n\r\n"))
        Check((await ReadResponse(client)).StartsWith("HTTP/1.1 417"), "unsupported continue expectation is rejected promptly");
    Check(handled == 1, "expectation failure cannot dispatch a command");

    using (var client = await Connect(port, "OPTIONS /probe HTTP/1.1\r\nHost: localhost\r\nOrigin: http://localhost:8000\r\nAccess-Control-Request-Method: POST\r\n\r\n"))
    {
        var response = await ReadResponse(client);
        Check(response.StartsWith("HTTP/1.1 204") && response.Contains("Access-Control-Allow-Origin: http://localhost:8000"),
            "configured browser origin receives a restricted preflight response");
    }

    using (var client = await Connect(port, "POST /probe HTTP/1.1\r\nHost: localhost\r\nContent-Length: 1048577\r\n\r\n"))
        Check((await ReadResponse(client)).StartsWith("HTTP/1.1 413"), "oversized request body is rejected before allocation");
    Check(handled == 1, "oversized request cannot dispatch a command");

    using var idle = await Connect(port, "");
    using var header = await Connect(port, "POST /probe HTTP/1.1\r\nHost:");
    using var partialBody = await Connect(port, "POST /probe HTTP/1.1\r\nHost: localhost\r\nContent-Length: 2\r\n\r\n{");
    await Task.Delay(100);
    await Task.Run(server.Stop).WaitAsync(TimeSpan.FromSeconds(3));
    await ExpectClosed(idle);
    await ExpectClosed(header);
    await ExpectClosed(partialBody);
    Check(handled == 1, "no incomplete request executes after Stop");
    server.Stop();
    server.Start();
    using var restarted = await Connect(port, "POST /probe HTTP/1.0\r\nContent-Length: 2\r\n\r\n{}");
    Check((await ReadResponse(restarted)).EndsWith("{}"), "server can restart after Stop");
}

port = AvailablePort();
using (var server = new TcpHttpServer(port, TimeSpan.FromMilliseconds(200)))
{
    server.Start();
    using var client = await Connect(port, "GET /probe HTTP/1.1\r\nHost:");
    await ExpectClosed(client);
    Console.WriteLine("PASS incomplete request times out");
}

port = AvailablePort();
using (var server = new TcpHttpServer(port, TimeSpan.FromMilliseconds(250)))
{
    server.MapGet("/timeout", request =>
    {
        request.CancellationToken.WaitHandle.WaitOne();
        return new HttpResponse { Body = "stale command must not succeed" };
    });
    server.Start();
    using var client = await Connect(port, "GET /timeout HTTP/1.1\r\nHost: localhost\r\n\r\n");
    Check((await ReadResponse(client)).StartsWith("HTTP/1.1 503"), "timed-out command receives Service Unavailable");
}

port = AvailablePort();
using (var server = new TcpHttpServer(port))
using (var entered = new ManualResetEventSlim())
using (var release = new ManualResetEventSlim())
{
    server.MapGet("/blocking", _ =>
    {
        entered.Set();
        if (!release.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException();
        return new HttpResponse { Body = "OK" };
    });
    server.Start();
    using var client = await Connect(port, "GET /blocking HTTP/1.1\r\nHost: localhost\r\n\r\n");
    Check(entered.Wait(TimeSpan.FromSeconds(3)), "handler started");
    var stopped = Task.Run(server.Stop);
    await Task.Delay(100);
    Check(!stopped.IsCompleted, "Stop waits for an executing handler");
    release.Set();
    await stopped.WaitAsync(TimeSpan.FromSeconds(3));
    Console.WriteLine("PASS executing handler finished before Stop returned");
}

var managedControlPort = AvailablePort();
var managedTelemachusPort = AvailablePort();
while (managedTelemachusPort == managedControlPort)
    managedTelemachusPort = AvailablePort();
using (var manager = new NetworkServerManager(
           (address, origins) => ManagedServer(managedControlPort, address, origins),
           (address, origins) => ManagedServer(managedTelemachusPort, address, origins)))
{
    Check(manager.Apply(IPAddress.Loopback, false, new[] { "http://localhost:8000" }),
        "network manager starts both loopback listeners");
    Check(manager.ControlRunning && manager.TelemachusRunning, "both listeners report running");

    using (var allowed = await Connect(managedControlPort,
               "GET /probe HTTP/1.1\r\nHost: localhost\r\nOrigin: http://localhost:8000\r\n\r\n"))
        Check((await ReadResponse(allowed)).Contains("Access-Control-Allow-Origin: http://localhost:8000"),
            "initial browser origin is allowed");

    Check(manager.Apply(IPAddress.Any, true, new[] { "http://dashboard.local:8000" }),
        "network manager switches both listeners to LAN binding");
    Check(manager.ConfiguredAddress?.Equals(IPAddress.Any) == true && manager.ControlRunning && manager.TelemachusRunning,
        "LAN binding status is accurate");
    using (var rejected = await Connect(managedControlPort,
               "GET /probe HTTP/1.1\r\nHost: localhost\r\nOrigin: http://localhost:8000\r\n\r\n"))
        Check((await ReadResponse(rejected)).StartsWith("HTTP/1.1 403"), "removed browser origin is rejected after reconfiguration");
    using (var allowed = await Connect(managedControlPort,
               "GET /probe HTTP/1.1\r\nHost: localhost\r\nOrigin: http://dashboard.local:8000\r\n\r\n"))
        Check((await ReadResponse(allowed)).Contains("Access-Control-Allow-Origin: http://dashboard.local:8000"),
            "updated browser origin is allowed");

    Check(manager.Apply(IPAddress.Loopback, false, new[] { "http://localhost:8001" }),
        "network manager returns both listeners to loopback");
    var executedDuringRebind = 0;
    var pendingCommand = Task.Run(() => MainThreadDispatcher.Invoke(() => Interlocked.Increment(ref executedDuringRebind)));
    await Task.Delay(50);
    Check(manager.Apply(IPAddress.Loopback, false, new[] { "http://localhost:8002" }),
        "origin update rebinds listeners");
    await CheckCanceled(pendingCommand, "rebind cancels a queued game-thread command");
    MainThreadDispatcher.Drain();
    Check(executedDuringRebind == 0, "cancelled rebind command never executes later");

    Check(!manager.Apply(IPAddress.Any, true, new[] { "http://localhost:8000/path" }),
        "invalid browser origin is rejected");
    Check(manager.ConfiguredAddress?.Equals(IPAddress.Loopback) == true && manager.ControlRunning && manager.TelemachusRunning,
        "invalid settings leave previous listeners running");

    var alternateLoopback = IPAddress.Parse("127.0.0.2");
    using (var blocker = new TcpListener(alternateLoopback, managedTelemachusPort))
    {
        blocker.Start();
        Check(!manager.Apply(alternateLoopback, false, new[] { "http://localhost:8002" }),
            "second-listener bind failure is reported");
        Check(manager.ConfiguredAddress?.Equals(IPAddress.Loopback) == true && manager.ControlRunning &&
              manager.TelemachusRunning && manager.LastError?.Contains("restored", StringComparison.OrdinalIgnoreCase) == true,
            "failed rebind restores both previous listeners");
    }
}

var startupConflictControlPort = AvailablePort();
var startupConflictTelemachusPort = AvailablePort();
while (startupConflictTelemachusPort == startupConflictControlPort)
    startupConflictTelemachusPort = AvailablePort();
using (var blocker = new TcpListener(IPAddress.Loopback, startupConflictControlPort))
using (var manager = new NetworkServerManager(
           (address, origins) => ManagedServer(startupConflictControlPort, address, origins),
           (address, origins) => ManagedServer(startupConflictTelemachusPort, address, origins)))
{
    blocker.Start();
    Check(!manager.Apply(IPAddress.Loopback, false, Array.Empty<string>()), "initial listener bind failure is reported");
    Check(!manager.ControlRunning && !manager.TelemachusRunning &&
          manager.LastError?.Contains("No previous listeners were running", StringComparison.Ordinal) == true,
        "initial bind failure reports that no listeners are running");
}
Console.WriteLine("All regression checks passed.");

public sealed class TestBody
{
    public double MeanRadius => 6371000;
    public double GetNearSurfaceRadius() => 6538410;
}
