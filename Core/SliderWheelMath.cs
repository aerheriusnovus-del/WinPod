namespace AirToss;

public static class SliderWheelMath
{
    public static double StepValue(double current, double minimum, double maximum, double step, int wheelDelta)
    {
        if (!double.IsFinite(minimum) || !double.IsFinite(maximum) || maximum <= minimum)
        {
            return double.IsFinite(minimum) ? minimum : 0;
        }

        double safeCurrent = double.IsFinite(current) ? current : minimum;
        if (wheelDelta == 0 || !double.IsFinite(step) || step <= 0)
        {
            return Math.Clamp(safeCurrent, minimum, maximum);
        }

        double notches = Math.Abs((double)wheelDelta) / 120.0;
        int count = Math.Max(1, (int)Math.Round(notches, MidpointRounding.AwayFromZero));
        double delta = Math.Sign(wheelDelta) * count * step;
        double raw = Math.Clamp(safeCurrent + delta, minimum, maximum);
        double snapped = minimum + Math.Round((raw - minimum) / step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(Math.Round(snapped, 6, MidpointRounding.AwayFromZero), minimum, maximum);
    }

    public static int StepInt(int current, int minimum, int maximum, int step, int wheelDelta) =>
        (int)Math.Round(StepValue(current, minimum, maximum, step, wheelDelta), MidpointRounding.AwayFromZero);
}
