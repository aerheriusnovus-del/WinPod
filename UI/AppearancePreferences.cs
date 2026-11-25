using System.IO;
using System.Text.Json;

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
        try {
            var saved = JsonSerializer.Deserialize<AppearancePreferences>(File.ReadAllText(FilePath));
            return saved is { Devices: not null } ? saved : new();
        } catch (JsonException) {
            File.Copy(FilePath, FilePath + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Wire.Profile);
        string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, FilePath, true);
        } finally {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

