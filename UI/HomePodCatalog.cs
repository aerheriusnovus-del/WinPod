using System.IO;

namespace AirToss.UI;

internal sealed record HomePodColor(string Key, string Name);

internal sealed record HomePodProduct(string Name, string ImagePrefix, HomePodColor[] Colors)
{
    public Uri? ImageUri(string? colorKey)
    {
        if (Colors.Length == 0) return null;
        var color = Colors.FirstOrDefault(option => option.Key == colorKey) ?? Colors[0];
        return new Uri(Path.Combine(AppContext.BaseDirectory, "HomePods", $"{ImagePrefix}-{color.Key}.png"));
    }
}

internal static class HomePodCatalog
{
    static readonly HomePodColor White = new("white", "白色");
    static readonly HomePodColor Midnight = new("midnight", "午夜色");
    static readonly HomePodColor Gray = new("spacegray", "深空灰色");
    static readonly HomePodColor Blue = new("blue", "蓝色");
    static readonly HomePodProduct Mini = new("HomePod mini", "mini", [White, Midnight, Gray, Blue, new("yellow", "黄色"), new("orange", "橙色")]);
    static readonly HomePodProduct Mini2 = new("HomePod mini 2", "mini2", [White, Midnight, Blue, new("pink", "粉色"), new("green", "绿色")]);
    static readonly HomePodProduct Original = new("HomePod（第一代）", "homepod", [White, Gray]);
    static readonly HomePodProduct Second = new("HomePod（第二代）", "homepod2", [White, Midnight]);
    static readonly HomePodProduct Unknown = new("AirPlay 音箱", "", []);

    // DNS-SD model/am identifiers, or the printed hardware model if a receiver reports that instead.
    public static HomePodProduct Resolve(string? model) => model?.Trim().ToLowerInvariant() switch
    {
        "audioaccessory1,1" or "audioaccessory1,2" or "a1639" => Original,
        "audioaccessory5,1" or "audioaccessorysingle5,1" or "a2374" or "a2531" => Mini,
        "audioaccessory6,1" or "a2825" or "a2878" => Second,
        "audioaccessory11,1" or "a3374" => Mini2,
        _ => Unknown
    };
}
