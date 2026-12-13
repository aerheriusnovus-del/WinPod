namespace WinPod.Core;

public sealed record AudioDeviceCandidate(string Id, string FriendlyName, string DriverName);

public sealed record ClassifiedOutput(
    string Id,
    string Name,
    bool IsCable,
    bool IsAuxiliary,
    bool IsSpeaker,
    bool Is16Ch);

public sealed record SelectedEndpoints(string Cable, string Speaker, string? Aux, bool DirectMode);

public static class StudioRouting
{
    public const string DirectCableMode = "direct";

    public static bool IsVirtualCableDriver(string? driverName) =>
        !string.IsNullOrEmpty(driverName) &&
        driverName.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase) &&
        driverName.Contains("Cable", StringComparison.OrdinalIgnoreCase);

    public static ClassifiedOutput Classify(AudioDeviceCandidate device)
    {
        bool isVirtualCable = IsVirtualCableDriver(device.DriverName);
        bool isHiFi = device.DriverName.Contains("Hi-Fi Cable", StringComparison.OrdinalIgnoreCase);
        bool is16Ch = isVirtualCable && !isHiFi && device.FriendlyName.Contains("16ch", StringComparison.OrdinalIgnoreCase);
        bool isAuxiliary = is16Ch || isHiFi;
        bool isSpeaker = !isVirtualCable &&
            (device.FriendlyName.Contains("扬声器") ||
             device.FriendlyName.Contains("Speaker", StringComparison.OrdinalIgnoreCase));
        return new ClassifiedOutput(device.Id, device.FriendlyName, isVirtualCable, isAuxiliary, isSpeaker, is16Ch);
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

        string? aux = outputs.FirstOrDefault(d => d.IsAuxiliary && d.Is16Ch && d.Id != cable && d.Id != speaker)?.Id
            ?? outputs.FirstOrDefault(d => d.IsAuxiliary && d.Id != cable && d.Id != speaker)?.Id;

        return new SelectedEndpoints(cable, speaker, aux, directMode);
    }

    public static string? ResolveEqBus(
        IReadOnlyList<ClassifiedOutput> outputs,
        SelectedEndpoints endpoints,
        string destinationId,
        bool connected,
        string? captureOutput)
    {
        bool Usable(string? id) =>
            !string.IsNullOrEmpty(id) &&
            id != destinationId &&
            (!connected || id != captureOutput) &&
            outputs.Any(d => d.Id == id && d.IsCable);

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
            .OrderByDescending(d => d.IsAuxiliary && d.Is16Ch)
            .ThenByDescending(d => d.IsAuxiliary)
            .Select(d => d.Id)
            .FirstOrDefault();
    }
}
