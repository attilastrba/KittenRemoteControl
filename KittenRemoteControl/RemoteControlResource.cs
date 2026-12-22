using System.Globalization;
using System.Linq;
using System.Text.Json;
using KSA;

namespace KittenRemoteControl
{
    /// <summary>
    /// REST API endpoints for remote control of the spacecraft.
    /// Registers its routes on a <see cref="TcpHttpServer"/> (no HttpListener dependency).
    /// </summary>
    public class RemoteControlResource
    {
        /// <summary>Registers every control and telemetry route on the given server.</summary>
        public void RegisterRoutes(TcpHttpServer server)
        {
            // ===== Control =====
            server.MapGet("/control/throttle", GetThrottle);
            server.MapPut("/control/throttle", SetThrottle);
            server.MapGet("/control/engineOn", GetEngineOn);
            server.MapPut("/control/engineOn", SetEngineOn);
            server.MapGet("/control/thrusters", GetThrusters);
            server.MapPost("/control/thrusters", SetThrusters);
            server.MapGet("/control/referenceFrame", GetReferenceFrame);
            server.MapPut("/control/referenceFrame", SetReferenceFrame);
            server.MapGet("/control/referenceFrames", GetReferenceFrames);

            // ===== Flight Computer =====
            server.MapGet("/control/flightComputer/attitudeMode", GetAttitudeMode);
            server.MapPut("/control/flightComputer/attitudeMode", SetAttitudeMode);
            server.MapGet("/control/flightComputer/attitudeModes", GetAttitudeModes);
            server.MapGet("/control/flightComputer/attitudeTrackTarget", GetAttitudeTrackTarget);
            server.MapPut("/control/flightComputer/attitudeTrackTarget", SetAttitudeTrackTarget);
            server.MapGet("/control/flightComputer/attitudeTrackTargets", GetAttitudeTrackTargets);
            server.MapGet("/control/flightComputer/stabilization", GetStabilization);
            server.MapPut("/control/flightComputer/stabilization", SetStabilization);

            // ===== Telemetry =====
            server.MapGet("/telemetry/apoapsis", GetApoapsis);
            server.MapGet("/telemetry/periapsis", GetPeriapsis);
            server.MapGet("/telemetry/orbitingBody/meanRadius", GetMeanRadius);
            server.MapGet("/telemetry/apoapsis_elevation", GetApoapsisElevation);
            server.MapGet("/telemetry/periapsis_elevation", GetPeriapsisElevation);
            server.MapGet("/telemetry/orbitalSpeed", GetOrbitalSpeed);
            server.MapGet("/telemetry/propellantMass", GetPropellantMass);
            server.MapGet("/telemetry/totalMass", GetTotalMass);
        }

        // Helper to build a JSON response.
        private static HttpResponse Json(object data, int statusCode = 200)
            => new() { StatusCode = statusCode, Body = JsonSerializer.Serialize(data) };

        private static HttpResponse ControlError(Exception ex)
            => Json(new { error = ex.Message }, ex switch
            {
                OperationCanceledException => 503,
                InvalidOperationException => 409,
                FormatException or JsonException or ArgumentException => 400,
                _ => 500
            });

        private static T ExecuteControl<T>(HttpRequest request, object vehicle, Func<T> action)
            => ControlCommandExecutor.Execute(vehicle, () => Program.ControlledVehicle, action, request.CancellationToken);

        private static void ExecuteControl(HttpRequest request, object vehicle, Action action)
            => ExecuteControl(request, vehicle, () => { action(); return true; });

        // ===== Control Endpoints =====

        private HttpResponse GetThrottle(HttpRequest request)
        {
            try
            {
                var throttle = ManualControlHelper.GetManualControlValue<float>("EngineThrottle");
                return Json(new { throttle });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse SetThrottle(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                if (vehicle == null)
                    return Json(new { error = "No vehicle controlled" }, 409);

                var body = request.Body;
                float throttle;

                // Try to parse as JSON object with "throttle" property, or as plain number.
                if (body.Contains("throttle"))
                {
                    var json = JsonDocument.Parse(body);
                    throttle = json.RootElement.GetProperty("throttle").GetSingle();
                }
                else
                {
                    throttle = float.Parse(body, NumberStyles.Float, CultureInfo.InvariantCulture);
                }

                if (!float.IsFinite(throttle) || throttle is < 0.0f or > 1.0f)
                {
                    return Json(new { error = $"Throttle must be between 0.0 and 1.0, got {throttle}" }, 400);
                }

                ExecuteControl(request, vehicle, () => ManualControlHelper.SetManualControlValue("EngineThrottle", throttle));
                return Json(new { success = true, throttle });
            }
            catch (Exception ex)
            {
                return ControlError(ex);
            }
        }

        private HttpResponse GetEngineOn(HttpRequest request)
        {
            try
            {
                var engineOn = ManualControlHelper.GetManualControlValue<bool>("EngineOn");
                return Json(new { engineOn });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse SetEngineOn(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                if (vehicle == null)
                    return Json(new { error = "No vehicle controlled" }, 409);

                var body = request.Body;
                bool engineOn;

                // Try to parse as JSON object with "engineOn" property, or as plain boolean/number.
                if (body.Contains("engineOn"))
                {
                    var json = JsonDocument.Parse(body);
                    engineOn = json.RootElement.GetProperty("engineOn").GetBoolean();
                }
                else
                {
                    engineOn = body.Trim() switch
                    {
                        "1" => true,
                        "0" => false,
                        var value when bool.TryParse(value, out var parsed) => parsed,
                        _ => throw new FormatException("Engine state must be true, false, 1, or 0")
                    };
                }

                ExecuteControl(request, vehicle, () => ManualControlHelper.SetManualControlValue("EngineOn", engineOn));
                return Json(new { success = true, engineOn });
            }
            catch (Exception ex)
            {
                return ControlError(ex);
            }
        }

        // ===== Thruster endpoints =====

        private HttpResponse GetThrusters(HttpRequest request)
        {
            try
            {
                // Read the combined ThrusterCommandFlags from the private inputs struct.
                var flagsObj = ManualControlHelper.GetManualControlValue<object>("ThrusterCommandFlags");
                var flags = flagsObj is ThrusterMapFlags f ? f : ThrusterMapFlags.None;

                var thrusters = Enum.GetValues<ThrusterMapFlags>()
                    .Cast<ThrusterMapFlags>()
                    .Where(x => x != ThrusterMapFlags.None)
                    .ToDictionary(x => x.ToString(), x => flags.HasFlag(x));

                return Json(new { thrusters });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse SetThrusters(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                if (vehicle == null)
                    return Json(new { error = "No vehicle controlled" }, 409);

                var body = request.Body;
                JsonElement thrusterObj;

                // Accept either a top-level object with a "thrusters" property or the object itself.
                if (body.Contains("\"thrusters\""))
                {
                    var json = JsonDocument.Parse(body);
                    thrusterObj = json.RootElement.GetProperty("thrusters");
                }
                else
                {
                    var json = JsonDocument.Parse(body);
                    thrusterObj = json.RootElement;
                }

                if (thrusterObj.ValueKind != JsonValueKind.Object)
                {
                    return Json(new { error = "Request must be a JSON object mapping thruster names to boolean/number values" }, 400);
                }

                var updates = new Dictionary<ThrusterMapFlags, bool>();
                var unknownKeys = new System.Collections.Generic.List<string>();

                foreach (var prop in thrusterObj.EnumerateObject())
                {
                    var name = prop.Name;
                    if (!Enum.TryParse<ThrusterMapFlags>(name, true, out var flag))
                    {
                        unknownKeys.Add(name);
                        continue;
                    }

                    var val = prop.Value;
                    bool on;

                    if (val.ValueKind == JsonValueKind.True || val.ValueKind == JsonValueKind.False)
                    {
                        on = val.GetBoolean();
                    }
                    else if (val.ValueKind == JsonValueKind.Number)
                    {
                        on = val.GetDouble() != 0.0;
                    }
                    else if (val.ValueKind == JsonValueKind.String)
                    {
                        var s = val.GetString();
                        on = s == "1" || s!.Equals("true", StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        unknownKeys.Add(name);
                        continue;
                    }

                    updates[flag] = on;
                }

                if (unknownKeys.Count > 0)
                {
                    return Json(new { error = "Unknown thruster keys", unknown = unknownKeys }, 400);
                }

                var newFlags = ExecuteControl(request, vehicle, () =>
                {
                    var currentObj = ManualControlHelper.GetManualControlValue<object>("ThrusterCommandFlags");
                    var flags = currentObj is ThrusterMapFlags current ? current : ThrusterMapFlags.None;
                    foreach (var update in updates)
                    {
                        if (update.Value) flags |= update.Key;
                        else flags &= ~update.Key;
                    }
                    ManualControlHelper.SetManualControlValue("ThrusterCommandFlags", flags);
                    return flags;
                });

                var thrusters = Enum.GetValues<ThrusterMapFlags>()
                    .Cast<ThrusterMapFlags>()
                    .Where(x => x != ThrusterMapFlags.None)
                    .ToDictionary(x => x.ToString(), x => newFlags.HasFlag(x));

                return Json(new { success = true, thrusters });
            }
            catch (Exception ex)
            {
                return ControlError(ex);
            }
        }

        private HttpResponse GetReferenceFrame(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                if (vehicle == null)
                {
                    return Json(new { frame = "None", frameId = -1 });
                }

                var frame = vehicle.NavBallData.Frame;
                return Json(new { frame = frame.ToString(), frameId = (int)frame });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse SetReferenceFrame(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                if (vehicle == null)
                {
                    return Json(new { error = "No vehicle controlled" }, 409);
                }

                var frame = ParseEnumBody<VehicleReferenceFrame>(request.Body, "frame");

                // KSA's own navball-frame buttons call SetEnum(frame): it applies RateHold and
                // updates the navball frame together. Setting the frame alone can be recomputed
                // by the game on the next simulation step, which looks like a brief flash.
                ExecuteControl(request, vehicle, () => vehicle.SetEnum(frame));

                return Json(new { success = true, frame = frame.ToString(), frameId = (int)frame });
            }
            catch (Exception ex)
            {
                return ControlError(ex);
            }
        }

        private HttpResponse GetReferenceFrames(HttpRequest request)
        {
            try
            {
                var names = Enum.GetNames<VehicleReferenceFrame>();
                var values = Enum.GetValues<VehicleReferenceFrame>();
                var frames = names.Select((name, i) => new { name, value = (int)values[i] }).ToArray();
                return Json(new { frames });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        /// <summary>Parse {"property": "Name"|number}, a bare name, or a bare number.</summary>
        private static T ParseEnumBody<T>(string body, string property) where T : struct, Enum
        {
            var trimmed = body.Trim();
            if (trimmed.Contains($"\"{property}\"", StringComparison.Ordinal))
            {
                using var json = JsonDocument.Parse(trimmed);
                var value = json.RootElement.GetProperty(property);
                return value.ValueKind == JsonValueKind.Number
                    ? (T)Enum.ToObject(typeof(T), value.GetInt32())
                    : Enum.Parse<T>(value.GetString()!, true);
            }
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
                return (T)Enum.ToObject(typeof(T), numeric);
            return Enum.Parse<T>(trimmed, true);
        }

        // ===== Flight Computer Endpoints =====

        private HttpResponse GetAttitudeMode(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var mode = vehicle?.FlightComputer.AttitudeMode;
                var target = vehicle?.FlightComputer.AttitudeTrackTarget;
                return Json(new
                {
                    attitudeMode = mode?.ToString(),
                    modeId = (int?)mode,
                    attitudeTrackTarget = target?.ToString(),
                    targetId = (int?)target,
                    stabilization = vehicle?.IsStabilizationOn() ?? false
                });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse SetAttitudeMode(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                if (vehicle == null)
                {
                    return Json(new { error = "No vehicle controlled" }, 409);
                }

                var mode = ParseEnumBody<FlightComputerAttitudeMode>(request.Body, "mode");

                // Use KSA's enum-selection handler so its flight-computer state is updated
                // consistently; changing stabilization is a separate control operation.
                ExecuteControl(request, vehicle, () => vehicle.SetEnum(mode));
                return Json(new { success = true, attitudeMode = mode.ToString(), modeId = (int)mode });
            }
            catch (Exception ex)
            {
                return ControlError(ex);
            }
        }

        private HttpResponse GetAttitudeModes(HttpRequest request)
        {
            try
            {
                var names = Enum.GetNames<FlightComputerAttitudeMode>();
                var values = Enum.GetValues<FlightComputerAttitudeMode>();
                var modes = names.Select((name, i) => new { name, value = (int)values[i] }).ToArray();
                return Json(new { modes });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetAttitudeTrackTarget(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var target = vehicle?.FlightComputer.AttitudeTrackTarget;
                return Json(new { attitudeTrackTarget = target?.ToString(), targetId = (int?)target });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetAttitudeTrackTargets(HttpRequest request)
        {
            try
            {
                var names = Enum.GetNames<FlightComputerAttitudeTrackTarget>();
                var values = Enum.GetValues<FlightComputerAttitudeTrackTarget>();
                var targets = names.Select((name, i) => new { name, value = (int)values[i] }).ToArray();
                return Json(new { targets });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse SetAttitudeTrackTarget(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                if (vehicle == null)
                    return Json(new { error = "No vehicle controlled" }, 409);

                var target = ParseEnumBody<FlightComputerAttitudeTrackTarget>(request.Body, "target");

                // Match KSA's direction groups to their reference frame, as its UI does.
                var targetFrame = target switch
                {
                    FlightComputerAttitudeTrackTarget.Forward or
                    FlightComputerAttitudeTrackTarget.Backward or
                    FlightComputerAttitudeTrackTarget.Up or
                    FlightComputerAttitudeTrackTarget.Down => VehicleReferenceFrame.EnuBody,

                    FlightComputerAttitudeTrackTarget.Ahead or
                    FlightComputerAttitudeTrackTarget.Behind or
                    FlightComputerAttitudeTrackTarget.RadialOut or
                    FlightComputerAttitudeTrackTarget.RadialIn => VehicleReferenceFrame.Lvlh,

                    FlightComputerAttitudeTrackTarget.Prograde or
                    FlightComputerAttitudeTrackTarget.Retrograde or
                    FlightComputerAttitudeTrackTarget.Normal or
                    FlightComputerAttitudeTrackTarget.AntiNormal or
                    FlightComputerAttitudeTrackTarget.Outward or
                    FlightComputerAttitudeTrackTarget.Inward => VehicleReferenceFrame.VlfBody,

                    FlightComputerAttitudeTrackTarget.PositiveDv or
                    FlightComputerAttitudeTrackTarget.NegativeDv => VehicleReferenceFrame.BurnBody,

                    FlightComputerAttitudeTrackTarget.Toward or
                    FlightComputerAttitudeTrackTarget.Away or
                    FlightComputerAttitudeTrackTarget.Antivel or
                    FlightComputerAttitudeTrackTarget.Align => VehicleReferenceFrame.Dock,

                    _ => (VehicleReferenceFrame?)null
                };
                ExecuteControl(request, vehicle, () =>
                {
                    // KSA applies flight-computer UI commands through this queue. Direct SetEnum
                    // changes can be overwritten by the next physics snapshot copied to Vehicle.
                    if (targetFrame.HasValue)
                    {
                        InputEvents.FlightComputerInputBuffer.Add(new InputEvents.FlightComputerInputData
                        {
                            Vehicle = vehicle,
                            EnumValue = targetFrame.Value
                        });
                    }
                    InputEvents.FlightComputerInputBuffer.Add(new InputEvents.FlightComputerInputData
                    {
                        Vehicle = vehicle,
                        EnumValue = target
                    });
                });
                return Json(new { success = true, attitudeTrackTarget = target.ToString(), targetId = (int)target });
            }
            catch (Exception ex)
            {
                return ControlError(ex);
            }
        }

        private HttpResponse GetStabilization(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                return Json(new { stabilization = vehicle?.IsStabilizationOn() ?? false });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse SetStabilization(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                if (vehicle == null)
                {
                    return Json(new { error = "No vehicle controlled" }, 409);
                }

                var body = request.Body;
                bool stabilization;

                // Try to parse as JSON or plain value.
                if (body.Contains("stabilization"))
                {
                    var json = JsonDocument.Parse(body);
                    stabilization = json.RootElement.GetProperty("stabilization").GetBoolean();
                }
                else
                {
                    stabilization = body.Trim() is "1" or "true" or "True";
                }

                ExecuteControl(request, vehicle, () => vehicle.SetStabilization(stabilization));
                return Json(new { success = true, stabilization });
            }
            catch (Exception ex)
            {
                return ControlError(ex);
            }
        }

        // ===== Telemetry Endpoints =====

        private HttpResponse GetApoapsis(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var orbit = vehicle?.Orbit;
                if (orbit == null)
                {
                    return Json(new { apoapsis = 0.0 });
                }

                var val = (object)orbit.Apoapsis;
                var apoapsis = val is IConvertible ? Convert.ToDouble(val, CultureInfo.InvariantCulture) : 0.0;
                return Json(new { apoapsis });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetPeriapsis(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var orbit = vehicle?.Orbit;
                if (orbit == null)
                {
                    return Json(new { periapsis = 0.0 });
                }

                var val = (object)orbit.Periapsis;
                var periapsis = val is IConvertible ? Convert.ToDouble(val, CultureInfo.InvariantCulture) : 0.0;
                return Json(new { periapsis });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetMeanRadius(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var radius = OrbitTelemetry.MeanRadius(vehicle?.Orbit?.Parent);
                return Json(new { meanRadius = radius });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetApoapsisElevation(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var orbit = vehicle?.Orbit;
                if (orbit == null)
                {
                    return Json(new { apoapsisElevation = 0.0 });
                }

                var apoVal = orbit.Apoapsis;
                var radiusVal = OrbitTelemetry.MeanRadius(orbit.Parent);
                var elevation = apoVal - radiusVal;

                return Json(new { apoapsisElevation = elevation });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetPeriapsisElevation(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var orbit = vehicle?.Orbit;
                if (orbit == null)
                {
                    return Json(new { periapsisElevation = 0.0 });
                }

                var periVal = orbit.Periapsis;
                var radiusVal = OrbitTelemetry.MeanRadius(orbit.Parent);
                var elevation = periVal - radiusVal;

                return Json(new { periapsisElevation = elevation });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetOrbitalSpeed(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var speed = vehicle?.OrbitalSpeed;
                var orbitalSpeed = speed.HasValue ? Convert.ToDouble(speed, CultureInfo.InvariantCulture) : 0.0;
                return Json(new { orbitalSpeed });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetPropellantMass(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var mass = vehicle?.PropellantMass;
                var propellantMass = mass.HasValue ? Convert.ToDouble(mass, CultureInfo.InvariantCulture) : 0.0;
                return Json(new { propellantMass });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }

        private HttpResponse GetTotalMass(HttpRequest request)
        {
            try
            {
                var vehicle = Program.ControlledVehicle;
                var mass = vehicle?.TotalMass;
                var totalMass = mass.HasValue ? Convert.ToDouble(mass, CultureInfo.InvariantCulture) : 0.0;
                return Json(new { totalMass });
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message }, 500);
            }
        }
    }
}
