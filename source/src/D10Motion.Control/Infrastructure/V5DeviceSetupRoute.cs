// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using PadLab.V5.Core;

namespace D10MotionControl.Infrastructure;

public sealed record DriverDeviceInfo(
    string InstanceId,
    string Service,
    string ConnectionKind,
    string DisplayName);

public sealed record DriverModeQueryResult(
    bool DevicePresent,
    bool Ambiguous,
    bool RequiresDeviceSetup,
    int DeviceCount,
    string Service,
    string InstanceId,
    string ConnectionKind,
    string Error,
    IReadOnlyList<DriverDeviceInfo> Devices);

public sealed record DeviceSetupLaunchResult(bool Success, string Error);

internal enum V5PassiveDriverBinding
{
    ReadError,
    OfficialHealthy,
    SystemInboxWinUsb,
    Other
}

public sealed class V5DeviceSetupRoute
{
    public static bool HasPendingOperation => PendingOperationStore.HasPendingOperation;

    public static bool IsDeviceSetupActive
    {
        get
        {
            bool exists = Mutex.TryOpenExisting(V5Constants.GuiAuthorityMutexName, out Mutex? mutex);
            mutex?.Dispose();
            return exists;
        }
    }

    public async Task<DriverModeQueryResult> QueryCurrentModeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<DeviceCandidate> candidates = await Task.Run(DeviceObserver.EnumerateCandidates, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        // Multi-controller: a GUI started with --device only ever sees its own controller.
        string? scopedId = D10Motion.Protocol.Ipc.D10DeviceScope.InstanceId;
        bool scopedToSwitchPro = scopedId is not null && IsSwitchProInstanceId(scopedId);
        if (scopedId is not null)
        {
            candidates = candidates
                .Where(x => x.InstanceId.Equals(scopedId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        if (candidates.Count == 0 && (scopedId is null || scopedToSwitchPro))
        {
            // No D10 in Xbox/WinUSB mode: a D10 in Switch mode (Pro Controller HID) needs no
            // driver change and is opened by the runtime directly, so route it to the P0U backend.
            IReadOnlyList<string> switchProPaths = await Task.Run(SwitchProPresence.EnumeratePaths, cancellationToken);
            if (scopedId is not null)
            {
                switchProPaths = switchProPaths
                    .Where(x => SwitchProPresence.ToInstanceId(x).Equals(scopedId, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }

            if (switchProPaths.Count > 0)
            {
                string path = switchProPaths[0];
                string connection = SwitchProPresence.IsBluetoothPath(path) ? "Bluetooth" : "USB";
                var info = new DriverDeviceInfo(
                    SwitchProPresence.ToInstanceId(path),
                    "WinUSB",
                    "SwitchPro" + connection,
                    "D10 (Switch Pro mode, " + connection + ")");
                return new DriverModeQueryResult(
                    true,
                    false,
                    false,
                    1,
                    "WinUSB",
                    info.InstanceId,
                    info.ConnectionKind,
                    string.Empty,
                    new[] { info });
            }

            return Empty(string.Empty);
        }

        LoadResult<VerifiedDeviceStoreDocument> verified = VerifiedDeviceStore.Load();
        HashSet<string> verifiedIds = verified.IsCorrupt
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : (verified.Value?.VerifiedInstanceIds ?? new List<string>())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        DeviceCandidate[] presentVerified = candidates
            .Where(x => verifiedIds.Contains(x.InstanceId))
            .ToArray();
        DriverDeviceInfo[] devices = presentVerified.Select(ToDriverDeviceInfo).ToArray();

        if (devices.Length == 0)
        {
            return new DriverModeQueryResult(
                true,
                false,
                true,
                candidates.Count,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                Array.Empty<DriverDeviceInfo>());
        }

        if (devices.Length > 1)
        {
            return new DriverModeQueryResult(
                true,
                true,
                false,
                devices.Length,
                "Mixed",
                string.Empty,
                "Multiple",
                $"检测到 {devices.Length} 个已验证 D10；正常 Runtime 不自动选择。",
                devices);
        }

        DeviceCandidate target = presentVerified[0];
        V5PassiveDriverBinding binding = ClassifyPassiveBinding(target, out string error);
        bool requiresDeviceSetup = binding is V5PassiveDriverBinding.ReadError or V5PassiveDriverBinding.Other;
        string service = binding switch
        {
            V5PassiveDriverBinding.OfficialHealthy => "xusb22",
            V5PassiveDriverBinding.SystemInboxWinUsb => "WinUSB",
            _ => string.Empty
        };

        return new DriverModeQueryResult(
            true,
            false,
            requiresDeviceSetup,
            1,
            service,
            target.InstanceId,
            string.Empty,
            error,
            devices);
    }

    public static bool IsSwitchProInstanceId(string instanceId) =>
        instanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase);

    internal static V5PassiveDriverBinding ClassifyPassiveBinding(DeviceCandidate target, out string error)
    {
        error = string.Empty;
        if (!string.IsNullOrWhiteSpace(target.ObservationError))
        {
            error = target.ObservationError;
            return V5PassiveDriverBinding.ReadError;
        }

        if (!target.ProblemCodeKnown)
        {
            error = "Windows did not provide a reliable device problem code.";
            return V5PassiveDriverBinding.ReadError;
        }

        string infLeaf = Path.GetFileName(target.DriverInfPath ?? string.Empty);
        bool healthy = target.ProblemCode == 0;
        bool hasExactHardwareId = D10UsbIdentity.HasSupportedHardwareId(target.HardwareIds);
        bool officialInf = D10UsbIdentity.IsOfficialInfLeaf(infLeaf, target.HardwareIds);

        if (healthy && hasExactHardwareId && officialInf && !target.HasP0UInterface)
        {
            return V5PassiveDriverBinding.OfficialHealthy;
        }

        if (healthy &&
            hasExactHardwareId &&
            target.HasP0UInterface &&
            target.Service.Equals("WinUSB", StringComparison.OrdinalIgnoreCase) &&
            infLeaf.Equals("winusb.inf", StringComparison.OrdinalIgnoreCase))
        {
            return V5PassiveDriverBinding.SystemInboxWinUsb;
        }

        return V5PassiveDriverBinding.Other;
    }

    public DeviceSetupLaunchResult LaunchIntegrated(string? restoreTargetInstanceId = null, string? languageCode = null, bool darkMode = false, string? setupTargetInstanceId = null)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "PadLab.V5.Standalone.exe");
        if (!File.Exists(executable))
        {
            return new DeviceSetupLaunchResult(false, "未找到 PadLab.V5.Standalone.exe。");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("--integrated");
        if (!string.IsNullOrWhiteSpace(languageCode))
        {
            startInfo.ArgumentList.Add("--language");
            startInfo.ArgumentList.Add(languageCode);
        }
        if (darkMode)
            startInfo.ArgumentList.Add("--dark-mode");
        if (!string.IsNullOrWhiteSpace(setupTargetInstanceId))
        {
            startInfo.ArgumentList.Add("--setup-target");
            startInfo.ArgumentList.Add(setupTargetInstanceId);
        }
        if (!string.IsNullOrWhiteSpace(restoreTargetInstanceId))
        {
            startInfo.ArgumentList.Add("--restore-target");
            startInfo.ArgumentList.Add(restoreTargetInstanceId);
        }

        Process? process = Process.Start(startInfo);
        return process is null
            ? new DeviceSetupLaunchResult(false, "无法启动 PadLab Device Setup。")
            : new DeviceSetupLaunchResult(true, string.Empty);
    }

    private static DriverDeviceInfo ToDriverDeviceInfo(DeviceCandidate device) =>
        new(device.InstanceId, device.Service, string.Empty, "EasySMX D10");

    private static DriverModeQueryResult Empty(string error) =>
        new(false, false, false, 0, string.Empty, string.Empty, string.Empty, error, Array.Empty<DriverDeviceInfo>());
}
