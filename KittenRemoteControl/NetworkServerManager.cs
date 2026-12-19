using System.Net;

namespace KittenRemoteControl;

public sealed class NetworkServerManager : IDisposable
{
    private readonly Func<IPAddress, string[], TcpHttpServer> _createControlServer;
    private readonly Func<IPAddress, string[], TcpHttpServer> _createTelemachusServer;
    private TcpHttpServer? _controlServer;
    private TcpHttpServer? _telemachusServer;
    private IPAddress? _configuredAddress;
    private string[] _allowedOrigins = Array.Empty<string>();
    private bool _disposed;

    public NetworkServerManager(
        Func<IPAddress, string[], TcpHttpServer> createControlServer,
        Func<IPAddress, string[], TcpHttpServer> createTelemachusServer)
    {
        _createControlServer = createControlServer;
        _createTelemachusServer = createTelemachusServer;
    }

    public bool ControlRunning => _controlServer?.IsRunning == true;
    public bool TelemachusRunning => _telemachusServer?.IsRunning == true;
    public IPAddress? ConfiguredAddress => _configuredAddress;
    public string[] AllowedOrigins => _allowedOrigins.ToArray();
    public string? LastError { get; private set; }

    public bool Apply(IPAddress bindAddress, bool allowUnsafeLan, IEnumerable<string>? allowedOrigins)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IPAddress requestedAddress;
        string[] requestedOrigins;
        try
        {
            requestedAddress = ServerConfiguration.ResolveBindAddress(bindAddress.ToString(), allowUnsafeLan);
            requestedOrigins = ServerConfiguration.NormalizeAllowedOrigins(allowedOrigins);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            LastError = ex.Message;
            return false;
        }

        if (_controlServer?.IsRunning == true && _telemachusServer?.IsRunning == true &&
            _configuredAddress?.Equals(requestedAddress) == true &&
            _allowedOrigins.SequenceEqual(requestedOrigins, StringComparer.OrdinalIgnoreCase))
        {
            LastError = null;
            return true;
        }

        TcpHttpServer? nextControl = null;
        TcpHttpServer? nextTelemachus = null;
        try
        {
            nextControl = _createControlServer(requestedAddress, requestedOrigins);
            nextTelemachus = _createTelemachusServer(requestedAddress, requestedOrigins);
        }
        catch (Exception ex)
        {
            DisposeServer(nextControl);
            DisposeServer(nextTelemachus);
            LastError = $"Could not prepare network settings: {ex.Message}";
            return false;
        }

        var previousControl = _controlServer;
        var previousTelemachus = _telemachusServer;
        var restartControl = previousControl?.IsRunning == true;
        var restartTelemachus = previousTelemachus?.IsRunning == true;
        var hadPreviousListeners = restartControl || restartTelemachus;
        string? failure = null;
        MainThreadDispatcher.StopAccepting();
        try
        {
            previousControl?.Stop();
            previousTelemachus?.Stop();
            nextControl.Start();
            nextTelemachus.Start();

            _controlServer = nextControl;
            _telemachusServer = nextTelemachus;
            _configuredAddress = requestedAddress;
            _allowedOrigins = requestedOrigins;
            nextControl = null;
            nextTelemachus = null;
            DisposeServer(previousControl);
            DisposeServer(previousTelemachus);
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            DisposeServer(nextControl);
            DisposeServer(nextTelemachus);

            try
            {
                if (restartControl)
                    previousControl!.Start();
                if (restartTelemachus)
                    previousTelemachus!.Start();
                LastError = hadPreviousListeners
                    ? $"Could not apply network settings: {failure}. Previous active listener state was restored."
                    : $"Could not start network listeners: {failure}. No previous listeners were running.";
            }
            catch (Exception rollbackException)
            {
                StopServer(previousControl);
                StopServer(previousTelemachus);
                LastError = $"Could not apply network settings: {failure}. Restoring the previous listeners also failed: {rollbackException.Message}";
            }

            return false;
        }
        finally
        {
            MainThreadDispatcher.StartAccepting();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        MainThreadDispatcher.StopAccepting();
        StopServer(_controlServer);
        StopServer(_telemachusServer);
        DisposeServer(_controlServer);
        DisposeServer(_telemachusServer);
        _controlServer = null;
        _telemachusServer = null;
        _disposed = true;
    }

    private static void StopServer(TcpHttpServer? server)
    {
        try { server?.Stop(); } catch { }
    }

    private static void DisposeServer(TcpHttpServer? server)
    {
        try { server?.Dispose(); } catch { }
    }
}