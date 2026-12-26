using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AirToss.UI;

internal static class SliderWheelHelper
{
    public static void Attach(Slider slider, double step)
    {
        slider.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (!slider.IsEnabled)
            {
                return;
            }

            int delta = e.GetCurrentPoint(slider).Properties.MouseWheelDelta;
            if (delta == 0)
            {
                return;
            }

            double next = SliderWheelMath.StepValue(slider.Value, slider.Minimum, slider.Maximum, step, delta);
            if (Math.Abs(next - slider.Value) > 1e-6)
            {
                slider.Value = next;
            }

            e.Handled = true;
        }), true);
    }
}
