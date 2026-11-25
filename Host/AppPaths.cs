namespace WinPod.Services;
internal static class AppPaths
{
    public static string DataDirectory => WinPod.Wire.Profile;
    public static Action<string>? Diagnostic;
    public static void Log(string message) => Diagnostic?.Invoke(message);
}
