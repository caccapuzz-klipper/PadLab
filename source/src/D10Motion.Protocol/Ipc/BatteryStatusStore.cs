// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Globalization;

namespace D10Motion.Protocol.Ipc;

/// <summary>Battery level as the controller reports it (Switch Pro report 0x30, byte 2).</summary>
public enum BatteryLevel
{
    Empty = 0,
    Critical = 2,
    Low = 4,
    Medium = 6,
    Full = 8
}

public sealed record BatteryStatus(BatteryLevel Level, bool Charging, DateTimeOffset UpdatedUtc)
{
    /// <summary>Approximate percentage for display (the controller only reports five steps).</summary>
    public int Percent => Level switch
    {
        BatteryLevel.Full => 100,
        BatteryLevel.Medium => 75,
        BatteryLevel.Low => 50,
        BatteryLevel.Critical => 25,
        _ => 5
    };
}

/// <summary>
/// The Service writes the battery level of its controller to battery.txt in the controller's data
/// folder; the GUI and the device picker read it. A file keeps this out of the IPC contract, so
/// GUIs and Services of different builds never disagree about it.
/// </summary>
public static class BatteryStatusStore
{
    private const string FileName = "battery.txt";
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(20);

    public static void Write(string dataRoot, BatteryLevel level, bool charging)
    {
        try
        {
            Directory.CreateDirectory(dataRoot);
            string path = Path.Combine(dataRoot, FileName);
            string temporary = path + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(
                temporary,
                string.Join(";",
                    ((int)level).ToString(CultureInfo.InvariantCulture),
                    charging ? "1" : "0",
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            // Battery display is informational; never disturb the input path for it.
        }
    }

    public static void Clear(string dataRoot)
    {
        try { File.Delete(Path.Combine(dataRoot, FileName)); } catch { }
    }

    public static BatteryStatus? Read(string dataRoot)
    {
        try
        {
            string path = Path.Combine(dataRoot, FileName);
            if (!File.Exists(path))
            {
                return null;
            }

            string[] parts = File.ReadAllText(path).Trim().Split(';');
            if (parts.Length != 3 ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) ||
                !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long seconds))
            {
                return null;
            }

            var updated = DateTimeOffset.FromUnixTimeSeconds(seconds);
            if (DateTimeOffset.UtcNow - updated > StaleAfter)
            {
                return null;
            }

            return new BatteryStatus((BatteryLevel)Math.Clamp(level & ~1, 0, 8), parts[1] == "1", updated);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Battery of another controller (used by the device picker).</summary>
    public static BatteryStatus? ReadFor(string instanceId) =>
        Read(Path.Combine(D10DeviceScope.GlobalDataRoot, "devices", D10DeviceScope.KeyFor(instanceId)));
}
