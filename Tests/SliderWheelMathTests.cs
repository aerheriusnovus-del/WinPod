using Xunit;

namespace AirToss.Tests;

public class SliderWheelMathTests
{
    [Theory]
    [InlineData(50, 0, 100, 2, 120, 52)]
    [InlineData(50, 0, 100, 2, -120, 48)]
    [InlineData(50, 0, 100, 2, 240, 54)]
    [InlineData(50, 0, 100, 2, -360, 44)]
    [InlineData(50, 0, 100, 2, 30, 52)]
    [InlineData(50, 0, 100, 2, -40, 48)]
    [InlineData(50, 0, 100, 2, 0, 50)]
    [InlineData(99, 0, 100, 2, 120, 100)]
    [InlineData(1, 0, 100, 2, -120, 0)]
    [InlineData(240, 0, 2000, 10, 120, 250)]
    [InlineData(240, 0, 2000, 10, -120, 230)]
    [InlineData(5, 0, 2000, 10, -120, 0)]
    [InlineData(1995, 0, 2000, 10, 120, 2000)]
    public void StepValue_HandlesStandardMultiAndSmallNotches(
        double current,
        double minimum,
        double maximum,
        double step,
        int delta,
        double expected)
    {
        Assert.Equal(expected, SliderWheelMath.StepValue(current, minimum, maximum, step, delta));
    }

    [Theory]
    [InlineData(0.0, 120, 0.5)]
    [InlineData(0.5, 120, 1.0)]
    [InlineData(-0.5, -120, -1.0)]
    [InlineData(11.5, 240, 12.0)]
    [InlineData(-11.5, -240, -12.0)]
    [InlineData(0.3, 120, 1.0)]
    public void StepValue_SnapsHalfDbEqualizerStepsWithoutDrift(double current, int delta, double expected)
    {
        double result = SliderWheelMath.StepValue(current, -12, 12, 0.5, delta);
        Assert.Equal(expected, result, precision: 6);
    }

    [Fact]
    public void StepInt_ClampsAndStepsVolume()
    {
        Assert.Equal(52, SliderWheelMath.StepInt(50, 0, 100, 2, 120));
        Assert.Equal(0, SliderWheelMath.StepInt(1, 0, 100, 2, -120));
        Assert.Equal(100, SliderWheelMath.StepInt(99, 0, 100, 2, 120));
        Assert.Equal(50, SliderWheelMath.StepInt(50, 0, 100, 2, 0));
    }

    [Fact]
    public void StepValue_HandlesInvalidCurrentOrStep()
    {
        Assert.Equal(2, SliderWheelMath.StepValue(double.NaN, 0, 100, 2, 120));
        Assert.Equal(0, SliderWheelMath.StepValue(double.NaN, 0, 100, 2, 0));
        Assert.Equal(50, SliderWheelMath.StepValue(50, 0, 100, 0, 120));
        Assert.Equal(100, SliderWheelMath.StepValue(120, 0, 100, 2, 0));
    }
}
