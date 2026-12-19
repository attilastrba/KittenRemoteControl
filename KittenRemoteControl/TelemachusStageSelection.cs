namespace KittenRemoteControl;

internal static class TelemachusStageSelection
{
    internal static int CurrentFiringStage(ReadOnlySpan<double> thrusts)
    {
        var index = -1;
        var greatestThrust = 0.0;
        for (var i = 0; i < thrusts.Length; i++)
        {
            if (double.IsFinite(thrusts[i]) && thrusts[i] > greatestThrust)
            {
                greatestThrust = thrusts[i];
                index = i;
            }
        }
        return index;
    }
}