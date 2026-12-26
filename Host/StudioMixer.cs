using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using AirToss.Core;

namespace AirToss;

// The host serializes mixer work on MTA workers. The dry EQ bus must be a
// different render endpoint from the HomePod loopback and the audible output.
internal sealed class StudioMixer
{
    record Live(int Pid, string Key, string Name, string Endpoint, int Volume, bool Active);
    record Defaults(string Virtual, Dictionary<int, string> Previous);
    record Relay(string App, string Destination, nint Handle);

    readonly string data = Wire.Profile;
    readonly Dictionary<int, Relay> relays = [];
    readonly Dictionary<(int Pid, string App), string> assigned = [];
    readonly Dictionary<(int Pid, string Key, string Endpoint), int> appliedVolumes = [];

    public volatile string? CaptureOutput;
    public bool DirectMode { get; private set; }
    public string? LoadWarning { get; private set; }

    StudioSettings settings;
    bool connected;
    bool shuttingDown;

    string Config => Path.Combine(data, "audio-studio.json");
    string Recovery => Path.Combine(data, "output-recovery.json");
    internal static bool HasEffectiveRule(MixRule rule) =>
        StudioRouting.HasEffectiveRule(rule.Output, rule.Volume, rule.Eq.Enabled, rule.Eq.HasEffect);

    public bool NeedsTracking => relays.Count > 0 || assigned.Count > 0 || settings.Apps.Values.Any(HasEffectiveRule);

    public StudioMixer()
    {
        try
        {
            settings = File.Exists(Config)
                ? JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(Config)) ?? new()
                : new();
            settings.Apps = new Dictionary<string, MixRule>(settings.Apps ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(Config))
                {
                    File.Copy(Config, Config + ".invalid-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
                }
            }
            catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException)
            {
            }
            settings = new();
            LoadWarning = "已保留无法读取的混音配置，当前使用默认值。";
        }
    }

    static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value));
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch (IOException) { }
            }
        }
    }

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [DllImport("AirToss.Audio", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int wp_default(string id, int role);

    [DllImport("AirToss.Audio", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int wp_route(uint pid, string? id);

    [DllImport("AirToss.Audio", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int wp_eq_start(uint pid, string id, double[] gains, out nint handle);

    [DllImport("AirToss.Audio", ExactSpelling = true)]
    static extern void wp_eq_set(nint h, double[] gains);

    [DllImport("AirToss.Audio", ExactSpelling = true)]
    static extern int wp_eq_status(nint h);

    [DllImport("AirToss.Audio", ExactSpelling = true)]
    static extern void wp_eq_stop(nint h);

    [DllImport("AirToss.Audio", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int wp_readroute(uint pid, StringBuilder output, uint length);

    static string Policy(int pid)
    {
        var id = new StringBuilder(512);
        return wp_readroute((uint)pid, id, 512) >= 0 && id.Length > 0 ? id.ToString() : "default";
    }

    static ClassifiedOutput[] ClassifyOutputs()
    {
        using var devices = new MMDeviceEnumerator();
        var list = new List<ClassifiedOutput>();
        foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (d)
            {
                list.Add(StudioRouting.Classify(new(d.ID, d.FriendlyName, d.DeviceFriendlyName)));
            }
        }
        return list.ToArray();
    }

    static OutputDevice[] ToOutputDevices(ClassifiedOutput[] classified) =>
        classified.Select(d => new OutputDevice(d.Id, d.Name, d.IsCable, d.IsAuxiliary, d.IsSpeaker)).ToArray();

    SelectedEndpoints Endpoints(ClassifiedOutput[] list) =>
        StudioRouting.SelectEndpoints(list, settings.Cable, settings.Speaker);

    static string Default(int role = 0)
    {
        using var e = new MMDeviceEnumerator();
        using var d = e.GetDefaultAudioEndpoint(DataFlow.Render, (Role)role);
        return d.ID;
    }

    static string? TryDefault(int role = 0)
    {
        try
        {
            return Default(role);
        }
        catch (COMException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW", ExactSpelling = true)]
    static extern bool QueryImage(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);

    static string? ImagePath(int pid)
    {
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid)
        {
            return null;
        }
        var path = new StringBuilder(1024);
        int size = path.Capacity;
        return QueryImage(process, 0, path, ref size) ? path.ToString() : null;
    }

    static List<Live> Sessions(Action<Live, AudioSessionControl>? visit = null)
    {
        using var devices = new MMDeviceEnumerator();
        var rows = new List<Live>();
        var names = new Dictionary<int, (string Key, string Name)>();

        foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (d)
            {
                var sessions = d.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using var s = sessions[i];
                    Live row;
                    try
                    {
                        int pid = (int)s.GetProcessID;
                        if (pid <= 0 || pid == Environment.ProcessId || s.IsSystemSoundsSession ||
                            s.State == AudioSessionState.AudioSessionStateExpired)
                        {
                            continue;
                        }

                        if (!names.TryGetValue(pid, out var app))
                        {
                            var path = ImagePath(pid);
                            if (path == null)
                            {
                                continue;
                            }
                            var name = Path.GetFileNameWithoutExtension(path);
                            if (name.Equals("airtoss-engine", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("AirToss.Window", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("winpod-engine", StringComparison.OrdinalIgnoreCase) ||
                                name.Equals("WinPod.Window", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            app = (path, name);
                            names[pid] = app;
                        }

                        row = new Live(
                            pid,
                            app.Key,
                            app.Name,
                            d.ID,
                            (int)Math.Round(s.SimpleAudioVolume.Volume * 100),
                            s.State == AudioSessionState.AudioSessionStateActive);
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or COMException)
                    {
                        continue;
                    }

                    rows.Add(row);
                    visit?.Invoke(row, s);
                }
            }
        }
        return rows;
    }

    public StudioView View()
    {
        var classified = ClassifyOutputs();
        var outputs = ToOutputDevices(classified);
        var e = Endpoints(classified);
        var apps = Sessions()
            .GroupBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var a = g.OrderByDescending(r => r.Active).First();
                return new MixerApp(a.Key, a.Name, a.Volume, a.Endpoint, g.Any(r => r.Active), Policy(a.Pid));
            })
            .ToList();

        foreach (var (key, r) in settings.Apps)
        {
            if (!apps.Any(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
            {
                apps.Add(new MixerApp(key, Path.GetFileNameWithoutExtension(key), r.Volume ?? 100, "", false));
            }
        }

        var copy = new StudioSettings
        {
            Cable = settings.Cable,
            Speaker = settings.Speaker,
            Apps = new Dictionary<string, MixRule>(settings.Apps)
        };

        string? effectiveAux = e.Aux ?? StudioRouting.ResolveEqBus(classified, e, e.Speaker, connected, CaptureOutput);
        string cableDisplay = string.Equals(settings.Cable, StudioRouting.DirectCableMode, StringComparison.OrdinalIgnoreCase)
            ? StudioRouting.DirectCableMode
            : e.Cable;

        return new StudioView(
            outputs,
            apps.OrderByDescending(a => a.Active).ThenBy(a => a.Name).ToArray(),
            copy,
            TryDefault() ?? "",
            cableDisplay,
            e.Speaker,
            effectiveAux);
    }

    public void Configure(string cable, string speaker)
    {
        var o = ClassifyOutputs();
        bool validCable = string.IsNullOrEmpty(cable) ||
            string.Equals(cable, StudioRouting.DirectCableMode, StringComparison.OrdinalIgnoreCase) ||
            o.Any(d => d.Id == cable && d.IsCable && !d.IsAuxiliary);
        bool validSpeaker = o.Any(d => d.Id == speaker && !d.IsCable);
        if (!validCable || !validSpeaker)
        {
            throw new ArgumentException("请选择在线的输出设备（或免虚拟声卡直连）和电脑扬声器。");
        }
        if (connected)
        {
            throw new InvalidOperationException("请先断开 HomePod，再更换自动切换的设备。");
        }
        settings.Cable = cable;
        settings.Speaker = speaker;
        Write(Config, settings);
    }

    public void Recover()
    {
        if (File.Exists(Recovery))
        {
            RestoreDefault();
        }
    }

    public void Connect(bool trackImmediately = true)
    {
        if (connected)
        {
            return;
        }
        var classified = ClassifyOutputs();
        var e = Endpoints(classified);
        if (e.DirectMode || e.Cable == "" || e.Speaker == "")
        {
            string currentDefault = TryDefault(0) ?? "";
            bool defaultIsPhysical = currentDefault != "" && classified.Any(d => d.Id == currentDefault && !d.IsCable);
            string directId = defaultIsPhysical ? currentDefault : (e.Speaker != "" ? e.Speaker : currentDefault);
            if (string.IsNullOrEmpty(directId))
            {
                throw new InvalidOperationException("未检测到可用的电脑扬声器或输出设备。");
            }
            connected = true;
            DirectMode = true;
            CaptureOutput = directId;
            assigned.Clear();
            if (trackImmediately && NeedsTracking)
            {
                Track();
            }
            return;
        }

        var previous = new Dictionary<int, string>
        {
            { 0, Default(0) },
            { 1, Default(1) }
        };

        Write(Recovery, new Defaults(e.Cable, previous.ToDictionary(p => p.Key, p => e.Speaker)));
        try
        {
            foreach (var role in previous.Keys)
            {
                Check(wp_default(e.Cable, role));
            }
            connected = true;
            DirectMode = false;
            CaptureOutput = e.Cable;
            assigned.Clear();
            if (trackImmediately && NeedsTracking)
            {
                Track();
            }
        }
        catch
        {
            connected = false;
            DirectMode = false;
            CaptureOutput = null;
            foreach (var (role, id) in previous)
            {
                Check(wp_default(id, role));
            }
            File.Delete(Recovery);
            throw;
        }
    }

    public bool RefreshDirectCapture()
    {
        if (!connected || !DirectMode)
        {
            return false;
        }
        var classified = ClassifyOutputs();
        string currentDefault = TryDefault(0) ?? "";
        if (currentDefault != "" && currentDefault != CaptureOutput && classified.Any(d => d.Id == currentDefault && !d.IsCable))
        {
            CaptureOutput = currentDefault;
            return true;
        }
        return false;
    }

    void RestoreDefault()
    {
        if (!File.Exists(Recovery))
        {
            return;
        }
        Defaults? saved;
        try
        {
            saved = JsonSerializer.Deserialize<Defaults>(File.ReadAllText(Recovery));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            try { File.Copy(Recovery, Recovery + ".invalid-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); }
            catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException) { }
            try { File.Delete(Recovery); } catch (IOException) { }
            return;
        }
        if (saved is null || saved.Previous is null)
        {
            try { File.Delete(Recovery); } catch (IOException) { }
            return;
        }

        var classified = ClassifyOutputs();
        string? fallbackSpeaker = classified.FirstOrDefault(d => !d.IsCable && d.IsSpeaker)?.Id
            ?? classified.FirstOrDefault(d => !d.IsCable)?.Id;
        bool stillOnVirtual = false;

        foreach (var (role, id) in saved.Previous)
        {
            if (TryDefault(role) == saved.Virtual)
            {
                int hr = wp_default(id, role);
                if (hr < 0 && fallbackSpeaker != null && fallbackSpeaker != id)
                {
                    hr = wp_default(fallbackSpeaker, role);
                }
                if (hr < 0 && TryDefault(role) == saved.Virtual)
                {
                    stillOnVirtual = true;
                }
            }
        }
        if (!stillOnVirtual || !classified.Any(d => d.Id == saved.Virtual))
        {
            try { File.Delete(Recovery); } catch (IOException) { }
        }
    }

    public void Disconnect()
    {
        connected = false;
        DirectMode = false;
        CaptureOutput = null;
        RestoreDefault();
        assigned.Clear();
        if (NeedsTracking)
        {
            Track();
        }
    }

    public void Shutdown()
    {
        shuttingDown = true;
        try
        {
            Disconnect();
        }
        finally
        {
            foreach (var r in relays.Values)
            {
                wp_eq_stop(r.Handle);
            }
            relays.Clear();
        }
    }

    string Resolve(string output, SelectedEndpoints e) => output switch
    {
        "homepod" => connected ? (CaptureOutput ?? (e.Cable != "" ? e.Cable : e.Speaker)) : e.Speaker,
        "speaker" => e.Speaker,
        "default" => TryDefault() ?? e.Speaker,
        _ => output
    };

    void StopRelay(int pid)
    {
        if (relays.Remove(pid, out var r))
        {
            wp_eq_stop(r.Handle);
        }
    }

    public void Track()
    {
        var seen = new HashSet<(int, string, string)>();
        var rows = Sessions((a, session) =>
        {
            var key = (a.Pid, a.Key, a.Endpoint);
            seen.Add(key);
            if (settings.Apps.TryGetValue(a.Key, out var rule) &&
                rule.Volume is int v &&
                (!appliedVolumes.TryGetValue(key, out var applied) || v != applied))
            {
                session.SimpleAudioVolume.Volume = v / 100f;
                appliedVolumes[key] = v;
            }
        });

        var classified = ClassifyOutputs();
        var e = Endpoints(classified);

        foreach (var key in appliedVolumes.Keys.Where(k => !seen.Contains(k)).ToArray())
        {
            appliedVolumes.Remove(key);
        }
        foreach (var pid in relays.Keys.ToArray())
        {
            if (!rows.Any(a => a.Pid == pid && a.Active))
            {
                StopRelay(pid);
            }
        }
        foreach (var key in assigned.Keys.ToArray())
        {
            if (!rows.Any(a => a.Pid == key.Pid && a.Key == key.App))
            {
                assigned.Remove(key);
            }
        }

        foreach (var app in rows.GroupBy(a => (a.Pid, a.Key)))
        {
            if (!settings.Apps.TryGetValue(app.Key.Key, out var rule))
            {
                continue;
            }

            var dest = Resolve(rule.Output, e);
            if (!classified.Any(d => d.Id == dest))
            {
                dest = TryDefault() ?? dest;
            }

            string? eqBus = StudioRouting.ResolveEqBus(classified, e, dest, connected, CaptureOutput);
            bool onEqBus = eqBus != null && assigned.TryGetValue(app.Key, out var current) && current == eqBus;
            bool effect = rule.Eq.Enabled && (rule.Eq.HasEffect || onEqBus) && !shuttingDown && eqBus != null && dest != eqBus;
            var route = effect ? eqBus! : rule.Output == "default" ? "" : dest;
            var (pid, key) = app.Key;

            if (!assigned.TryGetValue(app.Key, out var old) || old != route)
            {
                if (Policy(pid) != (route == "" ? "default" : route))
                {
                    Check(wp_route((uint)pid, route));
                }
                assigned[app.Key] = route;
            }

            if (relays.TryGetValue(pid, out var running) &&
                (!effect || running.App != key || running.Destination != dest || wp_eq_status(running.Handle) < 0))
            {
                StopRelay(pid);
            }

            if (effect &&
                !relays.ContainsKey(pid) &&
                app.Any(a => a.Active && a.Endpoint == eqBus) &&
                !app.Any(a => a.Active && a.Endpoint != eqBus))
            {
                var gains = new[] { rule.Eq.Preamp }.Concat(rule.Eq.Bands).ToArray();
                int hr = wp_eq_start((uint)pid, dest, gains, out var h);
                if (hr < 0)
                {
                    Check(wp_route((uint)pid, rule.Output == "default" ? "" : dest));
                    assigned.Remove(app.Key);
                    Check(hr);
                }
                relays[pid] = new Relay(key, dest, h);
            }
        }
    }

    void ApplyRelayGains(string key, EqProfile eq)
    {
        double[] gains = [eq.Preamp, .. eq.Bands];
        foreach (var r in relays.Values.Where(r => r.App.Equals(key, StringComparison.OrdinalIgnoreCase)))
        {
            wp_eq_set(r.Handle, gains);
        }
    }

    public void SetRule(string key, MixRule rule)
    {
        rule.Eq.Validate();
        var o = ClassifyOutputs();
        var e = Endpoints(o);

        if (rule.Volume is < 0 or > 100 ||
            (rule.Output is not ("default" or "speaker" or "homepod") && !o.Any(d => d.Id == rule.Output && !d.IsAuxiliary)))
        {
            throw new ArgumentException("所选输出已不可用。");
        }
        string resolvedDest = Resolve(rule.Output, e);
        if (!o.Any(d => d.Id == resolvedDest))
        {
            resolvedDest = TryDefault() ?? resolvedDest;
        }
        string? eqBus = StudioRouting.ResolveEqBus(o, e, resolvedDest, connected, CaptureOutput);
        if (rule.Eq.HasEffect && eqBus == null)
        {
            throw new InvalidOperationException("逐程序均衡需要独立的虚拟音频通道（请在 Windows 声音设置中启用 CABLE In 16ch，或安装 VB-CABLE）。");
        }
        if (!Path.IsPathFullyQualified(key) || !File.Exists(key))
        {
            throw new ArgumentException("应用文件不可用。");
        }

        var prior = settings.Apps.GetValueOrDefault(key);
        var previous = prior;
        if (previous == null)
        {
            var live = Sessions().FirstOrDefault(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            previous = live == null ? MixRule.Default : new MixRule(Policy(live.Pid), live.Volume, EqProfile.Flat);
        }

        foreach (var entry in appliedVolumes.Keys.Where(k => k.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            appliedVolumes.Remove(entry);
        }

        StudioRouting.ExecuteRuleUpdate(
            applyState: () => settings.Apps[key] = rule,
            track: Track,
            persist: () => Write(Config, settings),
            applyLiveGains: () => ApplyRelayGains(key, rule.Eq),
            restoreState: () =>
            {
                settings.Apps[key] = previous;
                assigned.Clear();
            },
            restoreLiveGains: () => ApplyRelayGains(key, previous.Eq),
            finalizeRollback: () =>
            {
                if (prior == null)
                {
                    settings.Apps.Remove(key);
                }
            });
    }
}
