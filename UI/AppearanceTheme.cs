using System.IO;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WinPod.UI;

internal sealed record DeviceAppearance(string? Name, string? Finish);

internal sealed record AppearancePreferences
{
    public string Mode { get; init; } = "system";
    public bool LiveMixer { get; init; }
    public bool CustomAccent { get; init; }
    public string Accent { get; init; } = "#0078D4";
    public Dictionary<string, DeviceAppearance> Devices { get; init; } = new();
    static string FilePath => Path.Combine(Wire.Profile, "appearance.json");

    public static AppearancePreferences Load()
    {
        if (!File.Exists(FilePath)) return new();
        try
        {
            var saved = JsonSerializer.Deserialize<AppearancePreferences>(File.ReadAllText(FilePath));
            return saved is { Devices: not null } ? saved : new();
        }
        catch (JsonException)
        {
            File.Copy(FilePath, FilePath + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Wire.Profile);
        string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, FilePath, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

// WinUI's default templates use control-specific keys for their different states.
// Keeping the brushes alive updates controls already on screen, including their thumbs.
internal sealed class AccentPalette
{
    readonly SolidColorBrush fill = new(), hover = new(), pressed = new();
    readonly SolidColorBrush onFill = new(), onPressed = new(), accentText = new();
    public ResourceDictionary Brushes { get; } = new();

    public AccentPalette()
    {
        Register(fill, "AccentFillColorDefaultBrush NavigationViewSelectionIndicatorForeground ListViewItemSelectionIndicatorBrush ListViewItemSelectionIndicatorPointerOverBrush ListViewItemSelectionIndicatorPressedBrush ComboBoxItemPillFillBrush SelectorBarItemPillFill");
        Register(hover, "AccentFillColorSecondaryBrush");
        Register(pressed, "AccentFillColorTertiaryBrush");
        Register(onFill, "TextOnAccentFillColorPrimaryBrush");
        Register(onPressed, "TextOnAccentFillColorSecondaryBrush");
        Register(accentText, "AccentTextFillColorPrimaryBrush AccentTextFillColorSecondaryBrush AccentTextFillColorTertiaryBrush HyperlinkButtonForeground HyperlinkButtonForegroundPointerOver HyperlinkButtonForegroundPressed HyperlinkForeground HyperlinkForegroundPointerOver HyperlinkForegroundPressed");

        RegisterStates(fill, hover, pressed,
            "SliderThumbBackground SliderTrackValueFill AccentButtonBackground ToggleButtonBackgroundChecked ToggleSwitchFillOn ToggleSwitchStrokeOn RadioButtonOuterEllipseCheckedStroke RadioButtonOuterEllipseCheckedFill CheckBoxCheckBackgroundStrokeChecked CheckBoxCheckBackgroundStrokeIndeterminate CheckBoxCheckBackgroundFillChecked CheckBoxCheckBackgroundFillIndeterminate");
        RegisterStates(onFill, onFill, onPressed,
            "AccentButtonForeground ToggleButtonForegroundChecked RadioButtonCheckGlyphFill ToggleSwitchKnobFillOn CheckBoxCheckGlyphForegroundChecked CheckBoxCheckGlyphForegroundIndeterminate");
    }

    void Register(SolidColorBrush brush, string names)
    {
        foreach (string name in names.Split(' ')) Brushes[name] = brush;
    }

    void RegisterStates(SolidColorBrush normal, SolidColorBrush over, SolidColorBrush down, string names)
    {
        foreach (string name in names.Split(' '))
        {
            Brushes[name] = normal;
            Brushes[name + "PointerOver"] = over;
            Brushes[name + "Pressed"] = down;
        }
    }

    public void Update(bool dark, Color? custom, UISettings system)
    {
        Color surface = dark ? Color.FromArgb(255, 32, 32, 32) : Colors.White;
        Color baseColor = custom ?? system.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        baseColor = ContrastColor(baseColor, surface, 3);
        var ink = Brightness(baseColor) > .179 ? Colors.Black : Colors.White;
        fill.Color = baseColor;
        hover.Color = Blend(baseColor, surface, .10);
        pressed.Color = Blend(baseColor, surface, .18);
        onFill.Color = ink;
        onPressed.Color = Brightness(pressed.Color) > .179 ? Colors.Black : Colors.White;
        accentText.Color = ContrastColor(custom ?? system.GetColorValue(dark ? UIColorType.AccentLight3 : UIColorType.AccentDark2), surface, 4.5);
    }

    static double Brightness(Color color)
    {
        static double Linear(byte value)
        {
            double c = value / 255.0;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    static Color ContrastColor(Color color, Color surface, double minimum)
    {
        double background = Brightness(surface);
        Color target = background > .5 ? Colors.Black : Colors.White;
        for (int i = 0; i <= 20; i++)
        {
            var candidate = Blend(color, target, i / 20.0);
            double value = Brightness(candidate);
            if ((Math.Max(value, background) + .05) / (Math.Min(value, background) + .05) >= minimum)
                return candidate;
        }
        return target;
    }

    static Color Blend(Color from, Color to, double amount)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(255, Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }
}
