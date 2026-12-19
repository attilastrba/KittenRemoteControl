using System.Globalization;

namespace KittenRemoteControl;

internal readonly record struct TelemachusInputScale(double Minimum, double Maximum)
{
    internal static TelemachusInputScale Parse(string value)
    {
        var bounds = value.Split(',');
        if (bounds.Length != 2)
            throw new FormatException("Scale must be specified as min,max");

        var minimum = ParseFinite(bounds[0]);
        var maximum = ParseFinite(bounds[1]);
        if (!double.IsFinite(maximum - minimum) || maximum == minimum)
            throw new FormatException("Scale bounds must have a finite, non-zero range");

        return new(minimum, maximum);
    }

    internal double Apply(string value)
    {
        var input = ParseFinite(value);
        var scaled = (input - Minimum) / (Maximum - Minimum);
        if (!double.IsFinite(scaled))
            throw new FormatException("Scaled input is not finite");
        return scaled;
    }

    private static double ParseFinite(string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            throw new FormatException($"Expected a finite number, got '{value}'");
        return number;
    }
}