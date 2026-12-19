using System.Globalization;
using System.Text.Json;
using KSA;

namespace KittenRemoteControl
{
    /// <summary>
    /// Telemachus-compatible "datalink" endpoint (subset).
    ///
    /// GET/POST /telemachus/datalink. Request is a set of label=apiString pairs (query string for
    /// GET, JSON object body for POST). Response is a flat JSON object {"label": value, ...}.
    ///
    /// Implements the common HTTP and WebSocket portions of Telemachus-1 that KSA can represent.
    /// Unknown/unmapped keys return -1 so the MicroBlocks client keeps working while more keys are
    /// added. Number formatting honours the reserved GET params _int / _precision (see FormatValue).
    /// </summary>
    public sealed class TelemachusDatalink
    {
        // Non-empty, always evaluable — the client uses this as the connection heartbeat.
        private const string Version = "1.0.0";

        public void RegisterRoutes(TcpHttpServer server)
        {
            server.MapGet("/telemachus/datalink", Handle);
            server.MapPost("/telemachus/datalink", Handle);
            server.MapPrefixGet("/api/", HandleApi);
            server.MapWebSocket("/datalink", HandleWebSocketAsync);
        }

        private HttpResponse HandleApi(HttpRequest req, string key)
        {
            try
            {
                key = Uri.UnescapeDataString(key.Trim('/'));
                if (key.Length == 0) throw new FormatException("Telemachus API key is required");

                var args = GetQueryValue(req.RawQuery, "args") ?? GetApiArgument(req.RawQuery);
                var api = args == null ? key : $"{key}[{args}]";
                var scale = ParseScaleParameter(req.RawQuery, "scale");
                var precision = ParseIntParameter(req.RawQuery, "precision", -1);
                var asInt = ParseBoolParameter(req.RawQuery, "int");
                var value = FormatValue(Evaluate(api, scale, req.CancellationToken), asInt, precision);
                return Json(new Dictionary<string, object?> { [key] = value });
            }
            catch (FormatException ex) { return Json(new { error = ex.Message }, 400); }
            catch (InvalidOperationException ex) { return Json(new { error = ex.Message }, 409); }
            catch (OperationCanceledException ex) { return Json(new { error = ex.Message }, 503); }
        }

        private async Task HandleWebSocketAsync(HttpRequest request, WebSocketSession session,
            CancellationToken cancellationToken)
        {
            var subscriptions = new HashSet<string>(StringComparer.Ordinal);
            var rate = 500;
            var messageTask = session.ReceiveTextAsync(cancellationToken);
            while (!cancellationToken.IsCancellationRequested)
            {
                var delayTask = Task.Delay(rate, cancellationToken);
                var completed = await Task.WhenAny(messageTask, delayTask).ConfigureAwait(false);
                if (completed == messageTask)
                {
                    var message = await messageTask.ConfigureAwait(false);
                    if (message == null) return;
                    using var doc = JsonDocument.Parse(message);
                    if (doc.RootElement.TryGetProperty("rate", out var rateValue) &&
                        rateValue.TryGetInt32(out var requestedRate))
                        rate = Math.Clamp(requestedRate, 50, 60_000);
                    UpdateSubscriptions(doc.RootElement, subscriptions, add: true);
                    UpdateSubscriptions(doc.RootElement, subscriptions, add: false);
                    messageTask = session.ReceiveTextAsync(cancellationToken);
                }

                if (subscriptions.Count == 0) continue;
                var values = new Dictionary<string, object?>();
                foreach (var api in subscriptions)
                    values[api] = FormatValue(Evaluate(api, null, cancellationToken), false, -1);
                await session.SendTextAsync(JsonSerializer.Serialize(values), cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        private static void UpdateSubscriptions(JsonElement root, HashSet<string> subscriptions, bool add)
        {
            var property = add ? "+" : "-";
            if (!root.TryGetProperty(property, out var values) || values.ValueKind != JsonValueKind.Array)
                return;
            foreach (var value in values.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.String) continue;
                var api = value.GetString();
                if (string.IsNullOrWhiteSpace(api)) continue;
                if (add) subscriptions.Add(api); else subscriptions.Remove(api);
            }
        }

        private HttpResponse Handle(HttpRequest req)
        {
            try
            {
                var data = new List<KeyValuePair<string, string>>();
                bool asInt = false;
                int precision = -1; // -1 = unset => values returned raw/unrounded
                TelemachusInputScale? globalScale = null;

                // Reserved globals (_int/_precision/_scale) come from the GET query only.
                if (!string.IsNullOrEmpty(req.RawQuery))
                    ParseQuery(req.RawQuery, data, ref asInt, ref precision, ref globalScale);

                // POST body: JSON object mapping label -> apiString (no globals here).
                if (!string.IsNullOrWhiteSpace(req.Body) && req.Body.TrimStart().StartsWith("{"))
                    ParseJsonBody(req.Body, data);

                var results = new Dictionary<string, object?>();
                foreach (var kv in data)
                {
                    var value = Evaluate(kv.Value, globalScale, req.CancellationToken);
                    results[kv.Key] = FormatValue(value, asInt, precision);
                }

                return Json(results);
            }
            catch (OperationCanceledException ex)
            {
                return Json(new Dictionary<string, object?> { ["error"] = ex.Message }, 503);
            }
            catch (FormatException ex)
            {
                return Json(new Dictionary<string, object?> { ["error"] = ex.Message }, 400);
            }
            catch (JsonException ex)
            {
                return Json(new Dictionary<string, object?> { ["error"] = ex.Message }, 400);
            }
            catch (InvalidOperationException ex)
            {
                return Json(new Dictionary<string, object?> { ["error"] = ex.Message }, 409);
            }
            catch (Exception ex)
            {
                // The client requires valid JSON starting with '{' to detect a live connection.
                return Json(new Dictionary<string, object?> { ["error"] = ex.Message }, 500);
            }
        }

        private static HttpResponse Json(object body, int statusCode = 200) => new()
        {
            StatusCode = statusCode,
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body)
        };

        private static void ParseQuery(string query, List<KeyValuePair<string, string>> data,
            ref bool asInt, ref int precision, ref TelemachusInputScale? globalScale)
        {
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq < 0) continue; // Telemachus drops params without exactly one '='
                var label = Uri.UnescapeDataString(part[..eq]);
                var api = Uri.UnescapeDataString(part[(eq + 1)..]);

                switch (label)
                {
                    case "_int":
                        if (!bool.TryParse(api, out asInt))
                            throw new FormatException("_int must be true or false");
                        break;
                    case "_precision":
                        if (!int.TryParse(api, NumberStyles.Integer, CultureInfo.InvariantCulture, out precision) || precision is < 0 or > 15)
                            throw new FormatException("_precision must be between 0 and 15");
                        break;
                    case "_scale": globalScale = TelemachusInputScale.Parse(api); break;
                    default:
                        if (!label.StartsWith("_")) data.Add(new(label, api));
                        break;
                }

            }
        }

        private static string? GetQueryValue(string query, string name)
        {
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq < 0) continue;
                if (string.Equals(Uri.UnescapeDataString(part[..eq]), name, StringComparison.OrdinalIgnoreCase))
                    return Uri.UnescapeDataString(part[(eq + 1)..]);
            }
            return null;
        }

        private static string? GetApiArgument(string query)
        {
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq < 0) continue;
                var name = Uri.UnescapeDataString(part[..eq]);
                if (name is "scale" or "precision" or "int") continue;
                return Uri.UnescapeDataString(part[(eq + 1)..]);
            }
            return null;
        }

        private static TelemachusInputScale? ParseScaleParameter(string query, string name)
        {
            var value = GetQueryValue(query, name);
            return value == null ? null : TelemachusInputScale.Parse(value);
        }

        private static int ParseIntParameter(string query, string name, int fallback)
        {
            var value = GetQueryValue(query, name);
            if (value == null) return fallback;
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ||
                result is < 0 or > 15)
                throw new FormatException($"{name} must be between 0 and 15");
            return result;
        }

        private static bool ParseBoolParameter(string query, string name)
        {
            var value = GetQueryValue(query, name);
            if (value == null) return false;
            if (!bool.TryParse(value, out var result))
                throw new FormatException($"{name} must be true or false");
            return result;
        }

        private static void ParseJsonBody(string body, List<KeyValuePair<string, string>> data)
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var api = prop.Value.ValueKind == JsonValueKind.String
                    ? prop.Value.GetString() ?? ""
                    : prop.Value.GetRawText();
                data.Add(new(prop.Name, api));
            }
        }

        /// <summary>Parse "name[args]|scale:min,max" and dispatch to a KSA getter/command.</summary>
        private object Evaluate(string api, TelemachusInputScale? globalScale, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(api)) return -1;

            var core = api;
            var pipe = api.IndexOf('|');
            var scale = globalScale;
            if (pipe >= 0)
            {
                core = api[..pipe];
                var mod = api[(pipe + 1)..];
                if (!mod.StartsWith("scale:", StringComparison.Ordinal))
                    throw new FormatException($"Unsupported Telemachus modifier '{mod}'");
                scale = TelemachusInputScale.Parse(mod["scale:".Length..]);
            }

            // name + [args]. Empty brackets "[]" yield a single empty-string arg (Telemachus quirk).
            var name = core;
            var args = Array.Empty<string>();
            var lb = core.IndexOf('[');
            if (lb >= 0)
            {
                if (!core.EndsWith("]", StringComparison.Ordinal))
                    throw new FormatException("Malformed Telemachus argument list");
                name = core[..lb];
                var inner = core[(lb + 1)..^1];
                args = inner.Split(','); // "" -> [""], matching Telemachus
            }
            else if (core.Contains(']'))
            {
                throw new FormatException("Malformed Telemachus argument list");
            }

            // Input scaling: map the first numeric arg from [min,max] to [0,1].
            if (scale.HasValue && args.Length >= 1 &&
                double.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                args = (string[])args.Clone();
                args[0] = scale.Value.Apply(args[0]).ToString("R", CultureInfo.InvariantCulture);
            }

            return Dispatch(name, args, cancellationToken);
        }

        private object Dispatch(string name, string[] args, CancellationToken cancellationToken)
        {
            switch (name)
            {
                case "a.version":
                    return Version;
                case "a.mods":
                    return new Dictionary<string, bool>();
                case "a.api":
                    return SupportedApiKeys;

                case "v.altitude":
                {
                    var vehicle = Program.ControlledVehicle;
                    if (vehicle == null) return -1;
                    return vehicle.NavBallData.Altitude; // navball altitude (m ASL), matches HUD
                }
                case "v.speed":
                case "v.surfaceSpeed":
                case "v.obtSpeed":
                case "o.orbitalSpeed":
                    return Program.ControlledVehicle?.OrbitalSpeed ?? -1;
                case "v.mass":
                    return Program.ControlledVehicle?.TotalMass ?? -1;
                case "f.throttle":
                    return ManualControlHelper.GetManualControlValue<float>("EngineThrottle");
                case "f.engineState":
                    return ManualControlHelper.GetManualControlValue<bool>("EngineOn");
                case "t.isPaused":
                case "p.paused":
                    return false;

                case "o.ApA": return AltitudeAsl(apoapsis: true, km: false);   // apoapsis ASL (m)
                case "o.PeA": return AltitudeAsl(apoapsis: false, km: false);  // periapsis ASL (m)
                case "o.ApAkm": return AltitudeAsl(apoapsis: true, km: true);  // apoapsis ASL (km, non-stock)
                case "o.PeAkm": return AltitudeAsl(apoapsis: false, km: true); // periapsis ASL (km, non-stock)

                case "o.ApR": { var o = Program.ControlledVehicle?.Orbit; return o == null ? -1 : o.Apoapsis; }   // apoapsis radius (m)
                case "o.PeR": { var o = Program.ControlledVehicle?.Orbit; return o == null ? -1 : o.Periapsis; }  // periapsis radius (m)

                case "f.stage": // fire the next stage (KSA: activate next sequence)
                {
                    if (args.Length != 0)
                        throw new FormatException("f.stage does not accept arguments");
                    var targetVehicle = Program.ControlledVehicle;
                    if (targetVehicle == null)
                        throw new InvalidOperationException("No vehicle controlled");
                    ControlCommandExecutor.Execute(targetVehicle, () => Program.ControlledVehicle,
                        () => targetVehicle.Parts.SequenceList.ActivateNextSequence(targetVehicle), cancellationToken);
                    return 0;
                }

                // Delta-v (m/s), computed by KSA per stage and in total.
                case "dv.totalDVActual":
                {
                    var v = Program.ControlledVehicle;
                    return v == null ? -1 : (double)v.Parts.PerformanceSequences.TotalDeltaV;
                }
                case "dv.stageDVActual":    return args.Length == 0 ? StageDeltaV().current : -1;
                case "dv.stageMaxDVActual": return args.Length == 0 ? StageDeltaV().max : -1;

                // Not a stock Telemachus key, but follows the same action-group toggle convention
                // (no arg -> toggle, [true]/[false] -> set). Turns the engine on/off.
                case "f.engine":
                {
                    if (args.Length > 1)
                        throw new FormatException("f.engine accepts at most one argument");
                    var parsed = args.Length == 0 ? null : ParseBool(args[0]);
                    if (args.Length == 1 && parsed == null)
                        throw new FormatException("f.engine argument must be true, false, 1, or 0");
                    var targetVehicle = Program.ControlledVehicle;
                    if (targetVehicle == null)
                        throw new InvalidOperationException("No vehicle controlled");
                    ControlCommandExecutor.Execute(targetVehicle, () => Program.ControlledVehicle, () =>
                    {
                        var target = parsed ?? !ManualControlHelper.GetManualControlValue<bool>("EngineOn");
                        ManualControlHelper.SetManualControlValue("EngineOn", target);
                    }, cancellationToken);
                    return 0;
                }

                case "f.setThrottle":
                {
                    if (args.Length != 1 ||
                        !double.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ||
                        !double.IsFinite(t))
                        throw new FormatException("f.setThrottle requires one finite numeric argument");
                    t = Math.Clamp(t, 0.0, 1.0);
                    var targetVehicle = Program.ControlledVehicle;
                    if (targetVehicle == null)
                        throw new InvalidOperationException("No vehicle controlled");
                    ControlCommandExecutor.Execute(targetVehicle, () => Program.ControlledVehicle, () =>
                    {
                        ManualControlHelper.SetManualControlValue("EngineThrottle", (float)t);
                    }, cancellationToken);
                    return 0; // action success
                }

                default:
                    return -1; // unknown / not yet mapped -> missing sentinel
            }
        }

        private static readonly object SupportedApiKeys = new[]
        {
            "a.api", "a.mods", "a.version", "v.altitude", "v.speed", "v.surfaceSpeed",
            "v.obtSpeed", "v.mass", "f.throttle", "f.engineState", "o.ApA", "o.PeA", "o.ApR", "o.PeR", "o.orbitalSpeed",
            "dv.totalDVActual", "dv.stageDVActual", "dv.stageMaxDVActual", "f.setThrottle",
            "f.stage", "f.engine", "t.isPaused", "p.paused"
        };

        // Apoapsis/periapsis altitude above sea level = orbit radius - body mean (sea-level) radius.
        // Orbit.Apoapsis/Periapsis are radii from the body centre; the sea-level radius lives on the
        // concrete body (PlanetaryBody/StellarBody.MeanRadius), read via reflection off Parent since
        // the IParentBody interface doesn't expose it. (GetNearSurfaceRadius() is ~167 km too big.)
        // Returns -1 with no orbit. km=true divides by 1000.
        private static object AltitudeAsl(bool apoapsis, bool km)
        {
            var orbit = Program.ControlledVehicle?.Orbit;
            if (orbit == null) return -1;
            var radius = apoapsis ? orbit.Apoapsis : orbit.Periapsis;
            var alt = radius - OrbitTelemetry.MeanRadius(orbit.Parent);
            return km ? alt / 1000.0 : alt;
        }

        private static readonly StageDeltaVTracker DeltaVTracker = new();

        internal static void ResetDeltaV() => DeltaVTracker.Reset();

        // Active-stage delta-v (m/s): max is the highest value observed while this stage remains
        // identifiable; it is not necessarily the ignition value if polling started during a burn.
        private static (double current, double max) StageDeltaV()
        {
            var vehicle = Program.ControlledVehicle;
            if (vehicle == null) return DeltaVTracker.Update(null, -1, -1);
            var span = vehicle.Parts.PerformanceSequences.PerformanceSequences;
            var idx = CurrentStageIndex(span);
            if (idx < 0) return DeltaVTracker.Update(null, -1, -1);
            var current = (double)span[idx].DeltaV;
            return DeltaVTracker.Update(vehicle, idx, current);
        }

        // Index of the "current" stage in the performance list: the one currently firing (max thrust).
        // The current stage is unknown while idle because KSA does not expose a reliable current index.
        // (SequenceList.ActiveSequence pointed at a spent/idle stage, so we detect by thrust instead.)
        private static int CurrentStageIndex(System.ReadOnlySpan<SequencePerformance> span)
        {
            var thrusts = new double[span.Length];
            for (var i = 0; i < span.Length; i++) thrusts[i] = span[i].Thrust;
            return TelemachusStageSelection.CurrentFiringStage(thrusts);
        }

        // Parse a Telemachus-style boolean arg: true/false (any case) or 1/0. null if unparseable.
        private static bool? ParseBool(string s)
        {
            if (bool.TryParse(s, out var b)) return b;
            s = s.Trim();
            if (s == "1") return true;
            if (s == "0") return false;
            return null;
        }

        /// <summary>
        /// Telemachus output formatting: only rounds when _precision >= 0; when _int is also set,
        /// returns (long)(round(value, precision) * 10^precision). Strings/bools pass through.
        /// </summary>
        private static object? FormatValue(object value, bool asInt, int precision)
        {
            if (value is string || value is bool) return value;
            // Non-numeric values (e.g. the r.resourceNameList array) pass through unformatted.
            if (value is not (int or long or short or byte or sbyte or uint or ulong or ushort or float or double or decimal))
                return value;

            var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (precision < 0 || precision > 15) return d; // raw

            var r = Math.Round(d, precision, MidpointRounding.AwayFromZero);
            if (asInt) return (long)(r * Math.Pow(10, precision));
            return r;
        }
    }
}
