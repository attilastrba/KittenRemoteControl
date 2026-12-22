using Brutal.ImGuiApi;
using System.Net;
using StarMap.API;

namespace KittenRemoteControl
{
    [StarMapMod]
    public class RemoteControlMain
    {
        private const int Port = 8080;
        private const int TelemachusPort = 8085;
        private NetworkServerManager? _networkServers;
        private ImInputString? _allowedOriginsInput;
        private bool _allowUnsafeLan;
        private string? _startupError;
        private bool _guiDisabled;

        [StarMapAfterGui]
        public void OnAfterUi(double dt)
        {
            // Runs on the main/UI thread each frame — execute work queued by HTTP handler threads
            // (e.g. staging) here so game-state mutations don't race the simulation thread.
            MainThreadDispatcher.Drain();
        }

        [StarMapBeforeGui]
        public void OnBeforeUi(double dt)
        {
            if (_guiDisabled)
                return;

            // If the Brutal.ImGui binding can't resolve at runtime, disable the window rather than
            // throw every frame — the HTTP servers keep working regardless.
            try
            {
                DrawStatusWindow();
            }
            catch (Exception ex)
            {
                _guiDisabled = true;
                Console.WriteLine($"[KittenRemoteControl] Status window disabled (ImGui unavailable): {ex.Message}");
            }
        }

        private void DrawStatusWindow()
        {
            var open = ImGui.Begin("Kitten Remote Control", ImGuiWindowFlags.None);
            if (open)
            {
                ImGui.Text($"Control API: {ListenerStatus(_networkServers?.ControlRunning == true, _networkServers?.ConfiguredAddress, Port)}");
                var telemachusStatus = ListenerStatus(_networkServers?.TelemachusRunning == true, _networkServers?.ConfiguredAddress, TelemachusPort);
                ImGui.Text($"Telemachus: {telemachusStatus}{(_networkServers?.TelemachusRunning == true ? "/telemachus/datalink" : "")}");
                ImGui.Separator();

                if (_allowUnsafeLan || (_networkServers?.ConfiguredAddress is { } address && !IPAddress.IsLoopback(address)))
                    ImGui.Text("WARNING: LAN access has no authentication or TLS. Use only on a trusted network or VPN; origin allowlisting is not authentication.");

                ImGui.Checkbox("Allow LAN access (unauthenticated)", ref _allowUnsafeLan);
                if (_allowedOriginsInput != null)
                    ImGui.InputText("Allowed browser origins (comma-separated)", _allowedOriginsInput,
                        ImGuiInputTextFlags.None, null, IntPtr.Zero);
                ImGui.Text("Example: http://localhost:8000. Blank disables browser-origin access.");
                if (ImGui.Button("Apply network settings"))
                    ApplyNetworkSettings();
                ImGui.Text("Click Apply to restart both servers; settings last for this game session only.");
                if (_networkServers?.LastError is { Length: > 0 } error)
                    ImGui.Text($"Network settings error: {error}");
                if (_startupError is { Length: > 0 } startupError)
                    ImGui.Text($"Network startup error: {startupError}");
                ImGui.Separator();

                var connections = ConnectionTracker.Snapshot();
                if (connections.Count == 0)
                {
                    ImGui.Text("No clients have connected yet.");
                }
                else
                {
                    var now = Environment.TickCount64;
                    ImGui.Text($"Clients ({connections.Count}):");
                    foreach (var c in connections)
                    {
                        var ageSec = (now - c.LastSeenTick) / 1000;
                        var live = now - c.LastSeenTick < 5000 ? "LIVE" : "idle";
                        ImGui.Text($"  [{live}] {c.Ip}:{c.Port}  reqs={c.Count}  {ageSec}s ago  {c.LastRequest}");
                    }
                }
            }

            ImGui.End();
        }

        private void ApplyNetworkSettings()
        {
            if (_networkServers == null || _allowedOriginsInput == null)
                return;

            var bindAddress = _allowUnsafeLan ? IPAddress.Any : IPAddress.Loopback;
            var origins = ServerConfiguration.ParseAllowedOrigins(_allowedOriginsInput.ToString());
            if (_networkServers.Apply(bindAddress, _allowUnsafeLan, origins))
            {
                _startupError = null;
                Console.WriteLine($"Network settings applied: {_networkServers.ConfiguredAddress}");
            }
            else
            {
                Console.WriteLine($"Failed to apply network settings: {_networkServers.LastError}");
            }
        }

        private static string ListenerStatus(bool running, IPAddress? bindAddress, int port)
        {
            if (bindAddress == null)
                return "STOPPED";

            var address = bindAddress.Equals(IPAddress.Any) ? "all IPv4 interfaces" : bindAddress.ToString();
            return running ? $"RUNNING on {address}:{port}" : $"STOPPED (configured {address}:{port})";
        }

        [StarMapAllModsLoaded]
        public void OnFullyLoaded()
        {
            Patcher.Patch();
            MainThreadDispatcher.StartAccepting();
            _networkServers = new NetworkServerManager(CreateControlServer, CreateTelemachusServer);

            // Initialize the built-in TCP HTTP server.
            // We deliberately avoid HttpListener (used by Grapevine) because it relies on the
            // Windows HTTP Server API (http.sys), which is not implemented under Wine/CrossOver.
            try
            {
                var allowedOrigins = ServerConfiguration.AllowedOriginsFromEnvironment();
                _allowedOriginsInput = new ImInputString(1024, string.Join(", ", allowedOrigins));
                var bindAddress = ServerConfiguration.BindAddressFromEnvironment();
                _allowUnsafeLan = !IPAddress.IsLoopback(bindAddress);
                if (_allowUnsafeLan)
                    Console.WriteLine("WARNING: LAN access is unauthenticated and unencrypted. Use only on a trusted network or VPN.");
                if (!_networkServers.Apply(bindAddress, _allowUnsafeLan, allowedOrigins))
                    throw new InvalidOperationException(_networkServers.LastError);

                Console.WriteLine($"Remote Control REST Server started on {bindAddress}:{Port}");
                Console.WriteLine($"Telemachus datalink started on {bindAddress}:{TelemachusPort}/telemachus/datalink");
                Console.WriteLine("Available REST endpoints:");
                Console.WriteLine("  GET/PUT /control/throttle");
                Console.WriteLine("  GET/PUT /control/engineOn");
                Console.WriteLine("  GET/POST /control/thrusters");
                Console.WriteLine("  GET/PUT /control/referenceFrame");
                Console.WriteLine("  GET /control/referenceFrames");
                Console.WriteLine("  GET/PUT /control/flightComputer/attitudeMode");
                Console.WriteLine("  GET /control/flightComputer/attitudeModes");
                Console.WriteLine("  GET/PUT /control/flightComputer/attitudeTrackTarget");
                Console.WriteLine("  GET /control/flightComputer/attitudeTrackTargets");
                Console.WriteLine("  GET/PUT /control/flightComputer/stabilization");
                Console.WriteLine("  GET /telemetry/apoapsis");
                Console.WriteLine("  GET /telemetry/periapsis");
                Console.WriteLine("  GET /telemetry/orbitingBody/meanRadius");
                Console.WriteLine("  GET /telemetry/apoapsis_elevation");
                Console.WriteLine("  GET /telemetry/periapsis_elevation");
                Console.WriteLine("  GET /telemetry/orbitalSpeed");
                Console.WriteLine("  GET /telemetry/propellantMass");
                Console.WriteLine("  GET /telemetry/totalMass");
            }
            catch (Exception ex)
            {
                _startupError = ex.Message;
                Console.WriteLine($"Failed to start network servers: {ex.Message}");
                Console.WriteLine($"Stack trace: {ex.StackTrace}");
            }
        }

        private static TcpHttpServer CreateControlServer(IPAddress bindAddress, string[] allowedOrigins)
        {
            var server = new TcpHttpServer(Port, bindAddress: bindAddress, allowedOrigins: allowedOrigins);
            new RemoteControlResource().RegisterRoutes(server);
            return server;
        }

        private static TcpHttpServer CreateTelemachusServer(IPAddress bindAddress, string[] allowedOrigins)
        {
            var server = new TcpHttpServer(TelemachusPort, bindAddress: bindAddress, allowedOrigins: allowedOrigins);
            new TelemachusDatalink().RegisterRoutes(server);
            return server;
        }

        [StarMapImmediateLoad]
        public void OnImmediatLoad(KSA.Mod definingMod)
        {
        }

        [StarMapUnload]
        public void Unload()
        {
            MainThreadDispatcher.StopAccepting();
            try
            {
                _networkServers?.Dispose();
                _networkServers = null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error stopping REST server: {ex.Message}");
            }

            MainThreadDispatcher.Clear();
            TelemachusDatalink.ResetDeltaV();
            Patcher.Unload();
        }
    }
}
