using System.IO;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace AirToss.UI;

internal sealed record DeviceAppearance(string? Name, string? Finish);

internal sealed record AppearancePreferences
{
    public string Mode { get; init; } = "system";
    public bool LiveMixer { get; init; }
    public bool CustomAccent { get; init; }
    public string Accent { get; init; } = "#0078D4";
    public string ChartKpi { get; init; } = "p95";
    public string ChartScale { get; init; } = "smart";
    public int ChartWindowMinutes { get; init; } = 5;
    public string ChartSeries { get; init; } = "both";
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
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(FilePath))
                    File.Copy(FilePath, FilePath + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"), true);
            }
            catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException)
            {
            }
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
            "SliderThumbBackground SliderTrackValueFill AccentButtonBackground ToggleSwitchFillOn ToggleSwitchStrokeOn RadioButtonOuterEllipseCheckedStroke RadioButtonOuterEllipseCheckedFill CheckBoxCheckBackgroundStrokeChecked CheckBoxCheckBackgroundStrokeIndeterminate CheckBoxCheckBackgroundFillChecked CheckBoxCheckBackgroundFillIndeterminate");
        RegisterStates(onFill, onFill, onPressed,
            "AccentButtonForeground RadioButtonCheckGlyphFill ToggleSwitchKnobFillOn CheckBoxCheckGlyphForegroundChecked CheckBoxCheckGlyphForegroundIndeterminate");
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
        Color surface = dark ? Color.FromArgb(255, 28, 28, 30) : Colors.White;
        Color seed = custom ?? system.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        Color baseColor = EnforceFillContrast(seed, surface);
        var ink = InkFor(baseColor);
        fill.Color = baseColor;
        hover.Color = Blend(baseColor, surface, .10);
        pressed.Color = Blend(baseColor, surface, .18);
        onFill.Color = ink;
        onPressed.Color = InkFor(pressed.Color);
        accentText.Color = ContrastColor(custom ?? system.GetColorValue(dark ? UIColorType.AccentLight3 : UIColorType.AccentDark2), surface, 4.5);
    }

    static Color InkFor(Color fillColor) =>
        ContrastRatio(fillColor, Colors.White) >= ContrastRatio(fillColor, Colors.Black)
            ? Colors.White
            : Colors.Black;

    static double Brightness(Color color)
    {
        static double Linear(byte value)
        {
            double c = value / 255.0;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    static double ContrastRatio(Color a, Color b)
    {
        double la = Brightness(a), lb = Brightness(b);
        return (Math.Max(la, lb) + .05) / (Math.Min(la, lb) + .05);
    }

    static Color EnforceFillContrast(Color seed, Color surface)
    {
        Color preferredInk = InkFor(seed);
        if (ContrastRatio(seed, preferredInk) >= 4.5 && ContrastRatio(seed, surface) >= 3.0)
        {
            return seed;
        }

        // Shift toward contrast target until text reaches WCAG AA (>= 4.5:1) and button >= 3.0:1 vs surface.
        Color primaryTarget = preferredInk == Colors.White ? Colors.Black : Colors.White;
        for (int i = 1; i <= 40; i++)
        {
            var candidate = Blend(seed, primaryTarget, i / 40.0);
            if (ContrastRatio(candidate, preferredInk) >= 4.5 && ContrastRatio(candidate, surface) >= 3.0)
            {
                return candidate;
            }
        }
        return ContrastColor(seed, surface, 4.5);
    }

    static Color ContrastColor(Color color, Color surface, double minimum)
    {
        double background = Brightness(surface);
        Color target = background > .5 ? Colors.Black : Colors.White;
        for (int i = 0; i <= 40; i++)
        {
            var candidate = Blend(color, target, i / 40.0);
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
