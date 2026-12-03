// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.IO;
using D10Motion.Protocol.Ipc;
using PadLab.V5.Core;

namespace D10MotionControl.Infrastructure;

public enum PickerDeviceState
{
    Ready,
    NeedsSetup,
    Open
}

public sealed record PickerDevice(
    string InstanceId,
    string Name,
    string Connection,
    bool HasGyro,
    PickerDeviceState State,
    BatteryStatus? Battery = null);

/// <summary>
/// Multi-controller: lists every supported controller that is plugged in, for the device picker.
/// </summary>
public static class DeviceCatalog
{
    // Must match App.ProfileAuthorityMutexName: a scoped GUI holds this mutex while it is open.
    public const string ProfileAuthorityMutexName = "Local\\D10MotionControl.ProfileAuthority.v1";
    public const string ActivateEventName = "Local\\D10MotionControl.Activate.v1";

    public static IReadOnlyList<PickerDevice> Enumerate(bool english)
    {
        var result = new List<PickerDevice>();

        IReadOnlyList<DeviceCandidate> candidates;
        try { candidates = DeviceObserver.EnumerateCandidates(); }
        catch { candidates = Array.Empty<DeviceCandidate>(); }

        HashSet<string> verifiedIds;
        try
        {
            LoadResult<VerifiedDeviceStoreDocument> verified = VerifiedDeviceStore.Load();
            verifiedIds = verified.IsCorrupt
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : (verified.Value?.VerifiedInstanceIds ?? new List<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            verifiedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        foreach (DeviceCandidate candidate in candidates)
        {
            string id = candidate.InstanceId;
            bool ready = false;
            if (verifiedIds.Contains(id))
            {
                V5PassiveDriverBinding binding = V5DeviceSetupRoute.ClassifyPassiveBinding(candidate, out _);
                ready = binding is V5PassiveDriverBinding.OfficialHealthy or V5PassiveDriverBinding.SystemInboxWinUsb;
            }

            (string name, string connection, bool gyro) = Describe(id, english);
            result.Add(new PickerDevice(id, name, connection, gyro, StateFor(id, ready)));
        }

        IReadOnlyList<string> switchPro;
        try { switchPro = SwitchProPresence.EnumeratePaths(); }
        catch { switchPro = Array.Empty<string>(); }

        foreach (string path in switchPro)
        {
            string id = SwitchProPresence.ToInstanceId(path);
            if (result.Any(x => x.InstanceId.Equals(id, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string link = SwitchProPresence.IsBluetoothPath(path) ? "Bluetooth" : "USB";
            result.Add(new PickerDevice(
                id,
                "EasySMX D10",
                english ? $"Switch Pro mode · {link}" : $"Switch Pro 模式 · {link}",
                true,
                StateFor(id, ready: true),
                BatteryStatusStore.ReadFor(id)));
        }

        return result;
    }

    private static (string Name, string Connection, bool Gyro) Describe(string id, bool english)
    {
        if (id.Contains("VID_2345&PID_E062", StringComparison.OrdinalIgnoreCase))
        {
            return ("EasySMX D10", english ? "2.4 GHz receiver · no gyro" : "2.4G 接收器 · 无体感", false);
        }

        if (id.Contains("VID_11C0&PID_5506", StringComparison.OrdinalIgnoreCase))
        {
            return ("EasySMX D10", english ? "USB · Xbox mode" : "USB · Xbox 模式", false);
        }

        // 045E:028E is either a D10 (with IMU) or a 2.4 GHz receiver without one; the runtime tells
        // them apart when it opens the device, so the card does not promise a gyro.
        return ("EasySMX D10", english ? "Xbox mode · USB / 2.4 GHz" : "Xbox 模式 · USB / 2.4G", false);
    }

    private static PickerDeviceState StateFor(string id, bool ready)
    {
        if (IsOpen(id))
        {
            return PickerDeviceState.Open;
        }

        return ready ? PickerDeviceState.Ready : PickerDeviceState.NeedsSetup;
    }

    public static bool IsOpen(string id)
    {
        bool exists = Mutex.TryOpenExisting(D10DeviceScope.ScopeFor(ProfileAuthorityMutexName, id), out Mutex? mutex);
        mutex?.Dispose();
        return exists;
    }

    /// <summary>Starts (or brings to front) the PadLab window bound to one controller.</summary>
    public static bool LaunchDeviceWindow(string id, out string error)
    {
        error = string.Empty;
        try
        {
            if (EventWaitHandle.TryOpenExisting(D10DeviceScope.ScopeFor(ActivateEventName, id), out EventWaitHandle? activate))
            {
                using (activate)
                {
                    activate.Set();
                }

                return true;
            }

            string executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "D10MotionControl.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add(D10DeviceScope.DeviceArgument);
            startInfo.ArgumentList.Add(id);
            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                error = "Windows did not start PadLab.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Starts the device picker, or brings it to front if it is already open.</summary>
    public const string PickerBoundsArgument = "--picker-bounds";

    public static void ShowPicker(System.Windows.Rect? bounds = null)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out EventWaitHandle? activate))
            {
                using (activate)
                {
                    activate.Set();
                }

                return;
            }

            string executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "D10MotionControl.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false
            };
            if (bounds is { IsEmpty: false } rect)
            {
                startInfo.ArgumentList.Add(PickerBoundsArgument);
                startInfo.ArgumentList.Add(string.Join(",",
                    new[] { rect.Left, rect.Top, rect.Width, rect.Height }
                        .Select(x => ((int)Math.Round(x)).ToString(System.Globalization.CultureInfo.InvariantCulture))));
            }

            using Process? _ = Process.Start(startInfo);
        }
        catch
        {
            // Opening the picker is a convenience; the current device window stays usable.
        }
    }
}
