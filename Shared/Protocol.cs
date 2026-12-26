using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AirToss;

internal record Command(string Action, string? Id = null, int Value = 0, string? Text = null);
internal record Device(
    string Id,
    string Name,
    int Latency,
    string Model = "",
    bool Busy = false,
    bool IsStereo = false,
    bool IsCustomStereo = false,
    bool Complete = true,
    string[]? Members = null);
internal record AutomationPayload(
    bool StartAtLogin,
    bool AutoConnect,
    bool IdleDisconnect,
    int IdleDisconnectMinutes,
    bool IdleScheduleOnly,
    string IdleStart,
    string IdleEnd);
internal record StereoPairPayload(string Name, string PrimaryId, string SecondaryId);
internal record Entry(DateTime Time, string Kind, string Summary, string Details);
internal record Sample(DateTime Time, double? LocalMs, double? NetworkMs, long? Underruns, long? Expired);

internal record Panel(
    string Status,
    bool Active,
    string? Current,
    string? Last,
    Device[] Devices,
    int Latency,
    int? Volume,
    bool CanMute,
    string Hotkey,
    bool HotkeyReady,
    bool Reconnect,
    bool Standby,
    string Rate,
    string? PinDevice,
    Entry[] Events,
    Sample[] Samples,
    long Revision,
    string WindowHotkey = "",
    bool WindowHotkeyReady = false,
    Device? LastDevice = null,
    bool HotkeyToast = true,
    bool AvoidBusy = true,
    bool AutoGameLatency = false,
    string? BusyDeviceId = null,
    string? BusyDeviceName = null,
    bool StartAtLogin = false,
    bool AutoConnect = false,
    bool IdleDisconnect = false,
    int IdleDisconnectMinutes = 15,
    bool IdleScheduleOnly = true,
    string IdleStart = "23:00",
    string IdleEnd = "07:00",
    int? CalibratedOffsetMs = null);

internal record Reply(string? Error = null, Panel? State = null, StudioView? Studio = null);

internal static class Wire
{
    public const uint ShowSettingsMessage = 0x8000 + 0x291;

    static readonly string? TestInstance = Guid.TryParse(
        Environment.GetEnvironmentVariable("AIRTOSS_TEST_INSTANCE")
            ?? Environment.GetEnvironmentVariable("WINPOD_TEST_INSTANCE"),
        out var id)
        ? id.ToString("N")
        : null;

    public static bool IsTestInstance => TestInstance != null;

    public static readonly string Name =
        $"AirToss.v1.{WindowsIdentity.GetCurrent().User!.Value}.{Process.GetCurrentProcess().SessionId}" +
        (TestInstance == null ? "" : "." + TestInstance);

    public static readonly string Profile = TestInstance == null
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirToss")
        : Path.Combine(Path.GetTempPath(), "AirToss-tests", TestInstance);

    public static readonly Encoding Utf8 = new UTF8Encoding(false);

    public static int Budget(string action) => action switch
    {
        "app-rule" or "studio" or "stop" or "connect" => 25,
        _ => 10
    };

    public static async Task<Reply> Send(Command command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Budget(command.Action)));
        using var pipe = new NamedPipeClientStream(
            ".",
            Name,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        await pipe.ConnectAsync(3000, timeout.Token).ConfigureAwait(false);

        using var output = new StreamWriter(pipe, Utf8, leaveOpen: true) { AutoFlush = true };
        using var input = new StreamReader(pipe, Utf8, leaveOpen: true);

        await output.WriteLineAsync(JsonSerializer.Serialize(command).AsMemory(), timeout.Token).ConfigureAwait(false);
        var line = await input.ReadLineAsync(timeout.Token).ConfigureAwait(false) ?? throw new EndOfStreamException();
        return JsonSerializer.Deserialize<Reply>(line) ?? throw new InvalidDataException();
    }
}
