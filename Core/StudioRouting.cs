namespace AirToss.Core;

public sealed record AudioDeviceCandidate(string Id, string FriendlyName, string DriverName);

public sealed record ClassifiedOutput(
    string Id,
    string Name,
    bool IsCable,
    bool IsAuxiliary,
    bool IsSpeaker,
    bool Is16Ch,
    string DriverName = "");

public sealed record SelectedEndpoints(string Cable, string Speaker, string? Aux, bool DirectMode);

public static class StudioRouting
{
    public const string DirectCableMode = "direct";

    public static bool IsVirtualCableDriver(string? driverName) =>
        !string.IsNullOrEmpty(driverName) &&
        driverName.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase) &&
        driverName.Contains("Cable", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns true if two endpoints share the same endpoint ID or the same VB-Audio virtual cable driver wave pin.</summary>
    public static bool Conflicts(ClassifiedOutput? left, ClassifiedOutput? right)
    {
        if (left is null || right is null) return false;
        if (left.Id == right.Id) return true;
        return left.IsCable &&
            right.IsCable &&
            !string.IsNullOrEmpty(left.DriverName) &&
            string.Equals(left.DriverName, right.DriverName, StringComparison.OrdinalIgnoreCase);
    }

    public static ClassifiedOutput Classify(AudioDeviceCandidate device)
    {
        bool isVirtualCable = IsVirtualCableDriver(device.DriverName);
        bool isHiFi = device.DriverName.Contains("Hi-Fi Cable", StringComparison.OrdinalIgnoreCase);
        bool is16Ch = isVirtualCable && !isHiFi && device.FriendlyName.Contains("16ch", StringComparison.OrdinalIgnoreCase);
        bool isAuxiliary = is16Ch || isHiFi;
        bool isSpeaker = !isVirtualCable &&
            (device.FriendlyName.Contains("扬声器") ||
             device.FriendlyName.Contains("Speaker", StringComparison.OrdinalIgnoreCase));
        return new ClassifiedOutput(device.Id, device.FriendlyName, isVirtualCable, isAuxiliary, isSpeaker, is16Ch, device.DriverName);
    }

    public static SelectedEndpoints SelectEndpoints(
        IReadOnlyList<ClassifiedOutput> outputs,
        string selectedCable,
        string selectedSpeaker)
    {
        string speaker = outputs.FirstOrDefault(d => d.Id == selectedSpeaker && !d.IsCable)?.Id
            ?? outputs.FirstOrDefault(d => d.IsSpeaker)?.Id
            ?? outputs.FirstOrDefault(d => !d.IsCable)?.Id
            ?? "";

        string cable;
        bool directMode;
        if (string.Equals(selectedCable, DirectCableMode, StringComparison.OrdinalIgnoreCase))
        {
            cable = "";
            directMode = true;
        }
        else
        {
            cable = outputs.FirstOrDefault(d => d.Id == selectedCable && d.IsCable && !d.IsAuxiliary)?.Id
                ?? outputs.FirstOrDefault(d => d.IsCable && !d.IsAuxiliary)?.Id
                ?? "";
            directMode = cable.Length == 0;
        }

        var cableDevice = cable.Length > 0 ? outputs.FirstOrDefault(d => d.Id == cable) : null;
        string? aux = outputs.FirstOrDefault(d => d.IsAuxiliary && !d.Is16Ch && d.Id != speaker && !Conflicts(d, cableDevice))?.Id
            ?? outputs.FirstOrDefault(d => d.IsAuxiliary && d.Id != speaker && !Conflicts(d, cableDevice))?.Id
            ?? (cableDevice is not null
                ? outputs.FirstOrDefault(d => d.IsCable && d.Id != speaker && !Conflicts(d, cableDevice))?.Id
                : null);

        return new SelectedEndpoints(cable, speaker, aux, directMode);
    }

    public static bool HasEffectiveRule(string? output, int? volume, bool eqEnabled, bool eqHasEffect) =>
        !string.Equals(output, "default", StringComparison.OrdinalIgnoreCase) ||
        (volume is int v && v != 100) ||
        (eqEnabled && eqHasEffect);

    /// <summary>
    /// Applies a mixer rule update and rolls back both persisted state and live EQ gains on failure.
    /// </summary>
    public static void ExecuteRuleUpdate(
        Action applyState,
        Action track,
        Action persist,
        Action applyLiveGains,
        Action restoreState,
        Action restoreLiveGains,
        Action finalizeRollback)
    {
        try
        {
            applyState();
            track();
            persist();
            applyLiveGains();
        }
        catch
        {
            restoreState();
            try
            {
                track();
                restoreLiveGains();
            }
            finally
            {
                finalizeRollback();
            }
            throw;
        }
    }

    public static string? ResolveEqBus(
        IReadOnlyList<ClassifiedOutput> outputs,
        SelectedEndpoints endpoints,
        string destinationId,
        bool connected,
        string? captureOutput)
    {
        var destDevice = outputs.FirstOrDefault(d => d.Id == destinationId);
        var captureDevice = !string.IsNullOrEmpty(captureOutput)
            ? outputs.FirstOrDefault(d => d.Id == captureOutput)
            : null;

        bool Usable(string? id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            var candidate = outputs.FirstOrDefault(d => d.Id == id && d.IsCable);
            if (candidate is null) return false;
            return !Conflicts(candidate, destDevice) &&
                (!connected || !Conflicts(candidate, captureDevice));
        }

        if (Usable(endpoints.Aux))
        {
            return endpoints.Aux;
        }
        if (Usable(endpoints.Cable))
        {
            return endpoints.Cable;
        }
        return outputs
            .Where(d => d.IsCable && Usable(d.Id))
            .OrderByDescending(d => d.IsAuxiliary && !d.Is16Ch)
            .ThenByDescending(d => d.IsAuxiliary)
            .Select(d => d.Id)
            .FirstOrDefault();
    }
}
