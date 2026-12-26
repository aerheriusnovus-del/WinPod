namespace AirToss;

internal record OutputDevice(string Id, string Name, bool Cable, bool Auxiliary, bool Speaker);

internal record MixerApp(string Key, string Name, int Volume, string Actual, bool Active, string Policy = "default");

internal record EqProfile(bool Enabled, double Preamp, double[] Bands)
{
    public static EqProfile Flat => new(false, 0, new double[10]);

    public bool HasEffect => Enabled && (Preamp != 0 || Bands.Any(x => x != 0));

    public void Validate()
    {
        if (Bands is not { Length: 10 } || new[] { Preamp }.Concat(Bands).Any(x => !double.IsFinite(x) || Math.Abs(x) > 12))
        {
            throw new ArgumentException("增益必须在 −12 到 +12 dB 之间。");
        }
    }
}

internal record MixRule(string Output, int? Volume, EqProfile Eq)
{
    public static MixRule Default => new("default", null, EqProfile.Flat);
}

internal sealed class StudioSettings
{
    public const string DirectCableMode = "direct";
    public string Cable { get; set; } = "";
    public string Speaker { get; set; } = "";
    public Dictionary<string, MixRule> Apps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal record StudioView(
    OutputDevice[] Outputs,
    MixerApp[] Apps,
    StudioSettings Settings,
    string DefaultOutput,
    string Cable,
    string Speaker,
    string? Auxiliary);

internal static class Chord
{
    public static (uint Mods, uint Key) Parse(string value)
    {
        if (value.Length == 1 && value[0] is >= 'A' and <= 'Z')
        {
            return (3, value[0]);
        }

        var parts = value.Split(':');
        if (parts.Length != 2 || !uint.TryParse(parts[0], out var m) || !uint.TryParse(parts[1], out var k) ||
            m > 15 || k < 8 || k > 254 ||
            k is 16 or 17 or 18 or 91 or 92 or >= 160 and <= 165 ||
            (m == 0 && k is not (>= 112 and <= 135)))
        {
            throw new ArgumentException("请按下带修饰键的组合键，或单独使用功能键。");
        }
        return (m, k);
    }

    public static string Label(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "未设置";
        }

        var (m, k) = Parse(value);
        var keys = new List<string>();
        if ((m & 2) != 0) keys.Add("Ctrl");
        if ((m & 1) != 0) keys.Add("Alt");
        if ((m & 4) != 0) keys.Add("Shift");
        if ((m & 8) != 0) keys.Add("Win");
        keys.Add(k switch
        {
            >= 48 and <= 57 or >= 65 and <= 90 => ((char)k).ToString(),
            >= 112 and <= 135 => $"F{k - 111}",
            32 => "Space",
            13 => "Enter",
            9 => "Tab",
            27 => "Esc",
            _ => Enum.GetName((ConsoleKey)k) ?? $"VK {k:X2}"
        });
        return string.Join(" + ", keys);
    }
}
