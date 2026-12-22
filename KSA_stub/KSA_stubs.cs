// Minimal compile-time stub of the KSA types used by KittenRemoteControl.
//
// IMPORTANT: member KIND (field vs property vs method), SIGNATURES and enum VALUES here must
// match the real KSA.dll exactly. The mod binds to the real assembly at runtime by member
// reference, so e.g. declaring a real field as a property emits a get_X() call that the runtime
// cannot find ("MissingMethodException"). These definitions mirror KSA.dll (KSA 2026.7.x).
using System;

namespace KSA
{
    public static class Program
    {
        // Real KSA: a public static FIELD (not a property).
        public static Vehicle? ControlledVehicle;

        // Real KSA: a public static PROPERTY (get) — current controlled-vehicle altitude in km.
        public static double CurrentAltitudeKm { get; set; }
    }

    public class Mod
    {
    }

    public class Vehicle
    {
        public Orbit? Orbit { get; set; }
        public FlightComputer FlightComputer { get; set; } = new FlightComputer();

        private NavBallData _navBallData;
        // Real KSA: a ref READONLY property over a NavBallData struct. The getter return carries an
        // InAttribute modreq; declaring plain `ref` here emits a getter signature the runtime can't
        // bind ("Method not found: KSA.NavBallData ByRef ... get_NavBallData()").
        public ref readonly NavBallData NavBallData => ref _navBallData;

        public double OrbitalSpeed { get; set; }
        public float PropellantMass { get; set; }
        public float TotalMass { get; set; }

        // Real KSA: public field. Root of the part/staging tree.
        public PartTree Parts = new PartTree();

        // Private field accessed by reflection in ManualControlHelper.
        private ManualControlInputs _manualControlInputs;

        public void SetNavBallFrame(VehicleReferenceFrame frame) { /* noop in stub */ }
        public void SetStabilization(bool on) { /* noop in stub */ }
        public bool IsStabilizationOn() => FlightComputer.AttitudeMode == FlightComputerAttitudeMode.Auto;

        // Real KSA: the flight-computer GUI calls SetEnum with a boxed enum to apply a selection.
        // Using it (instead of poking fields directly) keeps the autopilot state consistent.
        public void SetEnum(object value)
        {
            switch (value)
            {
                case VehicleReferenceFrame frame:
                    FlightComputer.RateHold(frame);
                    _navBallData.Frame = frame;
                    break;
                case FlightComputerAttitudeMode mode:
                    FlightComputer.AttitudeMode = mode;
                    break;
                case FlightComputerAttitudeTrackTarget target:
                    FlightComputer.TrackTarget(target);
                    break;
            }
        }
    }

    public class Orbit
    {
        public double Apoapsis { get; set; }
        public double Periapsis { get; set; }
        public IParentBody? Parent { get; set; }
    }

    public interface IParentBody
    {
        double GetNearSurfaceRadius();
    }

    // Staging: real KSA fires the next stage via SequenceList.ActivateNextSequence(vehicle),
    // reached from the vehicle's part tree (Vehicle.Parts.SequenceList).
    public class PartTree
    {
        public SequenceList SequenceList = new SequenceList();
        public SequencePerformanceList PerformanceSequences = new SequencePerformanceList();
    }

    public class SequenceList
    {
        public void ActivateNextSequence(Vehicle vehicle) { /* noop in stub */ }
    }

    // Per-stage performance. Real KSA: a struct with many fields; we read propellant + delta-v.
    public struct SequencePerformance
    {
        public float DeltaV;   // stage delta-v (m/s)
        public float Thrust;   // stage thrust (N) — >0 means this stage is firing
    }

    public class SequencePerformanceList
    {
        // Real KSA: property returning ReadOnlySpan<SequencePerformance> by value.
        public System.ReadOnlySpan<SequencePerformance> PerformanceSequences => default;
        // Total delta-v across all stages (m/s).
        public float TotalDeltaV => 0;
    }

    public class FlightComputer
    {
        // Real KSA: public FIELDS (not properties).
        public FlightComputerAttitudeMode AttitudeMode;
        public FlightComputerAttitudeTrackTarget AttitudeTrackTarget;
        public void RateHold(VehicleReferenceFrame frame) { AttitudeMode = FlightComputerAttitudeMode.Auto; }
        public void TrackTarget(FlightComputerAttitudeTrackTarget target)
        {
            AttitudeMode = FlightComputerAttitudeMode.Auto;
            AttitudeTrackTarget = target;
        }
    }

    public enum FlightComputerAttitudeMode
    {
        Manual = 0,
        Auto = 1,
    }

    // "Attitude Track" / orientation selection in the KSA flight computer. Values mirror KSA.dll.
    public enum FlightComputerAttitudeTrackTarget
    {
        None = 0,
        Custom = 1,
        Forward = 2,
        Backward = 3,
        Up = 4,
        Down = 5,
        Ahead = 6,
        Behind = 7,
        RadialOut = 8,
        RadialIn = 9,
        Prograde = 10,
        Retrograde = 11,
        Normal = 12,
        AntiNormal = 13,
        Outward = 14,
        Inward = 15,
        PositiveDv = 16,
        NegativeDv = 17,
        Toward = 18,
        Away = 19,
        Antivel = 20,
        Align = 21,
    }

    // Real KSA: a struct; Frame and Altitude are public fields.
    public struct NavBallData
    {
        public VehicleReferenceFrame Frame;
        public double Altitude;
    }

    public enum VehicleReferenceFrame
    {
        EclBody = 0,
        EnuBody = 1,
        Lvlh = 2,
        VlfBody = 3,
        BurnBody = 4,
        Dock = 5,
    }

    // Manual control inputs struct, accessed via reflection in ManualControlHelper.
    public struct ManualControlInputs
    {
        public bool EngineOn;
        public float EngineThrottle;
        public ThrusterMapFlags ThrusterCommandFlags;
    }

    [Flags]
    public enum ThrusterMapFlags
    {
        None = 0,
        RollRight = 2,
        RollLeft = 4,
        PitchUp = 8,
        PitchDown = 16,
        YawRight = 32,
        YawLeft = 64,
        TranslateForward = 128,
        TranslateBackward = 256,
        TranslateRight = 512,
        TranslateLeft = 1024,
        TranslateDown = 2048,
        TranslateUp = 4096,
    }

    // Compile-time mirror of the public KSA input queue used by the flight-computer UI.
    public static class InputEvents
    {
        public interface IApplicable
        {
            void Apply();
        }

        public struct TypedBuffer<T> where T : struct, IApplicable
        {
            public int Count;
            public void Add(T data) { }
        }

        public struct FlightComputerInputData : IApplicable
        {
            public Vehicle Vehicle;
            public bool Toggle;
            public Enum EnumValue;
            public SoundReference? Sound;

            public void Apply() { }
        }

        // Real KSA: public static FIELD of the nested TypedBuffer<FlightComputerInputData> type.
        public static TypedBuffer<FlightComputerInputData> FlightComputerInputBuffer = new();
    }

    // The queue event carries a nullable SoundReference even though this endpoint leaves it null.
    public class SoundReference
    {
    }
}
