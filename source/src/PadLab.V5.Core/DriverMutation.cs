// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PadLab.V5.Core;

public static class DeviceMutationService
{
    private static readonly TimeSpan RawStateConvergenceTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RawStatePollInterval = TimeSpan.FromMilliseconds(250);

    public static bool IsAdministrator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static MutationExecutionResult Execute(WorkerOperation operation, string targetInstanceId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new MutationExecutionResult(WorkerExitCode.MutationFailed, false, "Windows is required.");
        }

        if (!Environment.Is64BitProcess || !Environment.Is64BitOperatingSystem)
        {
            return new MutationExecutionResult(WorkerExitCode.MutationFailed, false, "V5 mutation requires 64-bit Windows and a 64-bit process.");
        }

        if (!IsAdministrator())
        {
            return new MutationExecutionResult(WorkerExitCode.NotElevated, false, "Mutation worker is not elevated.");
        }

        using Mutex? mutationAuthority = WorkerMutationAuthority.TryAcquire(out string mutationAuthorityError);
        if (mutationAuthority is null)
        {
            return new MutationExecutionResult(WorkerExitCode.StateNotAdmitted, false, mutationAuthorityError);
        }

        if (!V5InstanceId.IsTopLevelCandidate(targetInstanceId))
        {
            return new MutationExecutionResult(WorkerExitCode.InvalidArguments, false, "Worker target is not an exact top-level 045E:028E or 11C0:5506 InstanceId, or 2345:E062 MI_00 receiver interface.");
        }

        RawDeviceState admission = DeviceObserver.ReadExactState(targetInstanceId);
        if (admission.Mode == RawDeviceMode.Absent)
        {
            return new MutationExecutionResult(WorkerExitCode.TargetUnavailable, false, "Exact target is not present.");
        }

        if (admission.Mode == RawDeviceMode.ReadError)
        {
            return new MutationExecutionResult(WorkerExitCode.StateNotAdmitted, false, "Exact target state could not be read reliably; mutation is refused. " + admission.Error);
        }

        DeviceCandidate? target = admission.Device;
        if (target is null || !HasExactHardwareId(target))
        {
            return new MutationExecutionResult(
                WorkerExitCode.StateNotAdmitted,
                false,
                "Exact target does not expose a supported D10 hardware ID (USB\\VID_045E&PID_028E, USB\\VID_11C0&PID_5506 or USB\\VID_2345&PID_E062&MI_00); mutation is refused.");
        }

        try
        {
            return operation switch
            {
                WorkerOperation.EnterPadLab => EnterPadLab(target, admission),
                WorkerOperation.RestoreOfficial => RestoreOfficial(target, admission),
                _ => new MutationExecutionResult(WorkerExitCode.InvalidArguments, false, "Unsupported worker operation.")
            };
        }
        catch (Exception ex)
        {
            return new MutationExecutionResult(WorkerExitCode.MutationFailed, false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static MutationExecutionResult EnterPadLab(DeviceCandidate target, RawDeviceState state)
    {
        if (state.Mode == RawDeviceMode.SystemInboxWinUsbReady)
        {
            return new MutationExecutionResult(WorkerExitCode.Success, false, "Exact target is already ready in PadLab mode.");
        }

        string infLeaf = Path.GetFileName(target.DriverInfPath ?? string.Empty);
        bool partialSystemWinUsb = target.ProblemCodeKnown &&
                                   target.ProblemCode == 0 &&
                                   HasExactHardwareId(target) &&
                                   target.Service.Equals("WinUSB", StringComparison.OrdinalIgnoreCase) &&
                                   infLeaf.Equals("winusb.inf", StringComparison.OrdinalIgnoreCase);

        bool needReboot = false;
        if (state.Mode == RawDeviceMode.OfficialHealthy)
        {
            string winUsbInf = DriverPathLocator.GetSystemWinUsbInf();
            SupportedInboxWinUsbInstallResult result = SupportedInboxWinUsbInstaller.Install(target.InstanceId, winUsbInf);
            if (!result.Success)
            {
                return new MutationExecutionResult(
                    WorkerExitCode.MutationFailed,
                    false,
                    $"System inbox WinUSB install failed at {result.Phase}: {result.Error}; mutationBoundary={result.MutationBoundaryCrossed}; DiInstall={result.DiInstallDeviceCalled}.");
            }

            needReboot = result.NeedReboot;
        }
        else if (!partialSystemWinUsb)
        {
            return new MutationExecutionResult(
                WorkerExitCode.StateNotAdmitted,
                false,
                $"Enter PadLab is admitted only from healthy official mode or a V5-repairable system WinUSB partial state. Current={state.Mode}; {state.Evidence} {state.Error}");
        }

        try
        {
            P0UInterfaceGuidManager.Add(target.InstanceId);
        }
        catch (Exception ex)
        {
            return new MutationExecutionResult(
                needReboot ? WorkerExitCode.MutationFailedNeedReboot : WorkerExitCode.MutationFailed,
                needReboot,
                "P0U exact-target setup failed after driver mutation: " + ex.Message);
        }

        if (needReboot)
        {
            return new MutationExecutionResult(
                WorkerExitCode.SuccessNeedReboot,
                true,
                "Windows accepted PadLab-mode mutation and requires reboot before final state verification.");
        }

        try
        {
            PnpUtilRunner.RestartExactAndScan(target.InstanceId);
            if (!WaitForExactMode(target.InstanceId, RawDeviceMode.SystemInboxWinUsbReady, RawStateConvergenceTimeout))
            {
                return new MutationExecutionResult(
                    WorkerExitCode.MutationFailed,
                    false,
                    "PadLab-mode mutation did not converge to SystemInboxWinUsbReady within 30 seconds; ownership pending must remain.");
            }
        }
        catch (Exception ex)
        {
            return new MutationExecutionResult(WorkerExitCode.MutationFailed, false, "PadLab-mode restart/convergence failed: " + ex.Message);
        }

        return new MutationExecutionResult(
            WorkerExitCode.Success,
            false,
            "PadLab-mode exact raw state converged; caller must run non-elevated live compatibility proof.");
    }

    private static bool HasExactHardwareId(DeviceCandidate target) =>
        D10UsbIdentity.HasSupportedHardwareId(target.HardwareIds);

    private static MutationExecutionResult RestoreOfficial(DeviceCandidate target, RawDeviceState state)
    {
        if (state.Mode == RawDeviceMode.ReadError)
        {
            return new MutationExecutionResult(WorkerExitCode.StateNotAdmitted, false, "Official restore refused because exact target state is unreadable.");
        }

        bool needReboot = false;

        string infLeaf = Path.GetFileName(target.DriverInfPath ?? string.Empty);
        bool officialBindingHealthy = target.ProblemCodeKnown &&
                                      target.ProblemCode == 0 &&
                                      HasExactHardwareId(target) &&
                                      D10UsbIdentity.IsOfficialInfLeaf(infLeaf, target.HardwareIds);

        if (!officialBindingHealthy)
        {
            try
            {
                string officialInf = D10UsbIdentity.IsComposite(target.HardwareIds)
                    ? DriverPathLocator.FindOfficialCompositeInf()
                    : DriverPathLocator.FindOfficialXboxInf();
                needReboot = ExactPublishedInfInstaller.Install(target.InstanceId, officialInf);
            }
            catch (Exception ex)
            {
                return new MutationExecutionResult(WorkerExitCode.MutationFailed, false, "Official exact restore install failed: " + ex.Message);
            }
        }

        try
        {
            P0UInterfaceGuidManager.Remove(target.InstanceId);
        }
        catch (Exception ex)
        {
            return new MutationExecutionResult(
                needReboot ? WorkerExitCode.MutationFailedNeedReboot : WorkerExitCode.MutationFailed,
                needReboot,
                "P0U exact-target cleanup failed after official restore mutation: " + ex.Message);
        }

        if (needReboot)
        {
            return new MutationExecutionResult(
                WorkerExitCode.SuccessNeedReboot,
                true,
                "Windows accepted official-mode restore and requires reboot before final state verification.");
        }

        try
        {
            PnpUtilRunner.RestartExactAndScan(target.InstanceId);
            if (!WaitForExactMode(target.InstanceId, RawDeviceMode.OfficialHealthy, RawStateConvergenceTimeout))
            {
                return new MutationExecutionResult(
                    WorkerExitCode.MutationFailed,
                    false,
                    "Official-mode restore did not converge to OfficialHealthy within 30 seconds; ownership pending must remain.");
            }
        }
        catch (Exception ex)
        {
            return new MutationExecutionResult(WorkerExitCode.MutationFailed, false, "Official-mode restart/convergence failed: " + ex.Message);
        }

        return new MutationExecutionResult(
            WorkerExitCode.Success,
            false,
            "Official-mode exact raw state converged; caller must re-read actual state.");
    }

    private static bool WaitForExactMode(string instanceId, RawDeviceMode expected, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            RawDeviceState state = DeviceObserver.ReadExactState(instanceId);
            if (state.Mode == expected)
            {
                return true;
            }

            Thread.Sleep(RawStatePollInterval);
        }

        return DeviceObserver.ReadExactState(instanceId).Mode == expected;
    }
}

internal static class WorkerMutationAuthority
{
    private const string MutexName = @"Global\PadLab.V5.Standalone.MutationAuthority.R2";

    internal static Mutex? TryAcquire(out string error)
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: false, MutexName, out bool createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                error = "Another PadLab V5 mutation worker is already active; refusing concurrent device mutation.";
                return null;
            }

            error = string.Empty;
            return mutex;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            error = "PadLab V5 mutation authority mutex could not be acquired safely: " + ex.Message;
            return null;
        }
    }
}

internal static class DriverPathLocator
{
    internal static string GetSystemWinUsbInf()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "winusb.inf");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Windows system winusb.inf was not found.", path);
        }

        return Path.GetFullPath(path);
    }

    internal static string FindOfficialXboxInf()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
        foreach (string name in new[] { "xusb22.inf", "xbox_360_controller.inf" })
        {
            string path = Path.Combine(root, name);
            if (!File.Exists(path))
            {
                continue;
            }

            string text = File.ReadAllText(path);
            if (text.Contains("VID_045E&PID_028E", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("xusb22", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(path);
            }
        }

        throw new FileNotFoundException("A verifiable Windows official Xbox 360 INF for VID_045E&PID_028E was not found.");
    }

    // The 11C0:5506 D10 revision is a composite device: in official mode Windows binds its parent
    // node to the inbox USB composite driver (usb.inf, USB\COMPOSITE -> usbccgp), which then
    // re-creates the IF0 xusb22 and IF1/IF2 HID children.
    internal static string FindOfficialCompositeInf()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "usb.inf");
        if (File.Exists(path))
        {
            string text = File.ReadAllText(path);
            if (text.Contains("USB\\COMPOSITE", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("usbccgp", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(path);
            }
        }

        throw new FileNotFoundException("A verifiable Windows official USB composite INF (usb.inf, USB\\COMPOSITE) was not found.");
    }
}

internal static class P0UInterfaceGuidManager
{
    private const uint DicsFlagGlobal = 0x00000001;
    private const uint DiregDev = 0x00000001;
    private const int KeyReadWrite = 0x0002001F;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        internal int cbSize;
        internal Guid ClassGuid;
        internal uint DevInst;
        internal IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInfoW(
        IntPtr deviceInfoSet,
        string deviceInstanceId,
        IntPtr hwndParent,
        uint openFlags,
        ref SpDevinfoData deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiOpenDevRegKey(
        IntPtr deviceInfoSet,
        ref SpDevinfoData deviceInfoData,
        uint scope,
        uint hwProfile,
        uint keyType,
        int samDesired);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    internal static void Add(string instanceId) => Update(instanceId, add: true);
    internal static void Remove(string instanceId) => Update(instanceId, add: false);

    private static void Update(string instanceId, bool add)
    {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == InvalidHandleValue)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfoList(P0U) failed.");
        }

        var dev = new SpDevinfoData { cbSize = Marshal.SizeOf<SpDevinfoData>() };
        try
        {
            if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref dev))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiOpenDeviceInfo(P0U) failed.");
            }

            IntPtr rawKey = SetupDiOpenDevRegKey(set, ref dev, DicsFlagGlobal, 0, DiregDev, KeyReadWrite);
            if (rawKey == InvalidHandleValue)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiOpenDevRegKey(device hardware key) failed.");
            }

            using var safeHandle = new SafeRegistryHandle(rawKey, ownsHandle: true);
            using RegistryKey hardwareKey = RegistryKey.FromHandle(safeHandle);

            string p0u = V5Constants.P0UInterfaceGuid.ToString("B").ToUpperInvariant();
            string[] current = ReadGuids(hardwareKey);
            string[] otherBefore = current
                .Where(x => !x.Equals(p0u, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            string[] next = add
                ? otherBefore.Append(p0u).ToArray()
                : otherBefore;

            if (next.Length == 0)
            {
                hardwareKey.DeleteValue("DeviceInterfaceGUIDs", throwOnMissingValue: false);
            }
            else
            {
                hardwareKey.SetValue("DeviceInterfaceGUIDs", next, RegistryValueKind.MultiString);
            }

            hardwareKey.Flush();
            string[] verified = ReadGuids(hardwareKey);
            int p0uCount = verified.Count(x => x.Equals(p0u, StringComparison.OrdinalIgnoreCase));
            string[] otherAfter = verified
                .Where(x => !x.Equals(p0u, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if ((add && p0uCount != 1) || (!add && p0uCount != 0))
            {
                throw new InvalidOperationException(add
                    ? "P0U DeviceInterfaceGUIDs add did not verify exactly once."
                    : "P0U DeviceInterfaceGUIDs remove did not verify.");
            }

            if (!otherBefore.SequenceEqual(otherAfter, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("P0U DeviceInterfaceGUIDs update changed unrelated GUID values.");
            }
        }
        finally
        {
            _ = SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static string[] ReadGuids(RegistryKey key)
    {
        object? value = key.GetValue("DeviceInterfaceGUIDs", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value switch
        {
            null => Array.Empty<string>(),
            string[] items when items.All(x => !string.IsNullOrWhiteSpace(x)) => items,
            string[] => throw new InvalidOperationException("DeviceInterfaceGUIDs contains an empty value; refusing to normalize unrelated registry data."),
            _ => throw new InvalidOperationException("DeviceInterfaceGUIDs is not REG_MULTI_SZ; refusing to overwrite an unexpected registry value type.")
        };
    }
}

internal static class PnpUtilRunner
{
    internal static void RestartExactAndScan(string instanceId)
    {
        _ = Run(new[] { "/restart-device", instanceId }, TimeSpan.FromSeconds(30), allowFailure: true);
        _ = Run(new[] { "/scan-devices" }, TimeSpan.FromSeconds(30), allowFailure: false);
    }

    private static ProcessResult Run(IEnumerable<string> arguments, TimeSpan timeout, bool allowFailure)
    {
        string executable = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start pnputil.exe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(checked((int)timeout.TotalMilliseconds)))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            try { process.WaitForExit(5000); } catch { }
            throw new TimeoutException("pnputil.exe timed out.");
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0 && !allowFailure)
        {
            throw new InvalidOperationException($"pnputil.exe exited {process.ExitCode}: {stdout} {stderr}");
        }

        return new ProcessResult(process.ExitCode, stdout, stderr);
    }

    private sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);
}

internal static class ExactPublishedInfInstaller
{
    private const uint DiEnumSingleInf = 0x00010000;
    private const uint DiQuietInstall = 0x00800000;
    private const uint SpditCompatDriver = 2;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        internal int cbSize;
        internal Guid ClassGuid;
        internal uint DevInst;
        internal IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SpDevinstallParams
    {
        internal int cbSize;
        internal uint Flags;
        internal uint FlagsEx;
        internal IntPtr hwndParent;
        internal IntPtr InstallMsgHandler;
        internal IntPtr InstallMsgHandlerContext;
        internal IntPtr FileQueue;
        internal IntPtr ClassInstallReserved;
        internal uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DriverPath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SpDrvinfoData
    {
        internal int cbSize;
        internal uint DriverType;
        internal IntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string MfgName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string ProviderName;
        internal System.Runtime.InteropServices.ComTypes.FILETIME DriverDate;
        internal ulong DriverVersion;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string instanceId, IntPtr hwndParent, uint openFlags, ref SpDevinfoData devInfo);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetSelectedDevice(IntPtr set, ref SpDevinfoData devInfo);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, ref SpDevinfoData devInfo, ref SpDevinstallParams install);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, ref SpDevinfoData devInfo, ref SpDevinstallParams install);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref SpDevinfoData devInfo, uint driverType);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref SpDevinfoData devInfo, uint driverType, uint index, ref SpDrvinfoData driver);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetSelectedDriverW(IntPtr set, ref SpDevinfoData devInfo, ref SpDrvinfoData driver);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDriverInfoList(IntPtr set, ref SpDevinfoData devInfo, uint driverType);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("newdev.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DiInstallDevice(
        IntPtr hwndParent,
        IntPtr set,
        ref SpDevinfoData devInfo,
        ref SpDrvinfoData driver,
        uint flags,
        [MarshalAs(UnmanagedType.Bool)] out bool needReboot);

    internal static bool Install(string instanceId, string publishedInfPath)
    {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == InvalidHandleValue)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfoList(restore) failed.");
        }

        var dev = new SpDevinfoData { cbSize = Marshal.SizeOf<SpDevinfoData>() };
        bool listBuilt = false;
        try
        {
            Check(SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref dev), "SetupDiOpenDeviceInfo(restore)");
            Check(SetupDiSetSelectedDevice(set, ref dev), "SetupDiSetSelectedDevice(restore)");

            var install = new SpDevinstallParams
            {
                cbSize = Marshal.SizeOf<SpDevinstallParams>(),
                DriverPath = string.Empty
            };
            Check(SetupDiGetDeviceInstallParamsW(set, ref dev, ref install), "SetupDiGetDeviceInstallParams(restore)");
            install.Flags |= DiEnumSingleInf | DiQuietInstall;
            install.DriverPath = publishedInfPath;
            Check(SetupDiSetDeviceInstallParamsW(set, ref dev, ref install), "SetupDiSetDeviceInstallParams(restore)");
            Check(SetupDiBuildDriverInfoList(set, ref dev, SpditCompatDriver), "SetupDiBuildDriverInfoList(restore)");
            listBuilt = true;

            var driver = new SpDrvinfoData
            {
                cbSize = Marshal.SizeOf<SpDrvinfoData>(),
                Description = string.Empty,
                MfgName = string.Empty,
                ProviderName = string.Empty
            };
            Check(SetupDiEnumDriverInfoW(set, ref dev, SpditCompatDriver, 0, ref driver), "SetupDiEnumDriverInfo(restore)");
            Check(SetupDiSetSelectedDriverW(set, ref dev, ref driver), "SetupDiSetSelectedDriver(restore)");
            Check(DiInstallDevice(IntPtr.Zero, set, ref dev, ref driver, 0, out bool needReboot), "DiInstallDevice(restore)");
            return needReboot;
        }
        finally
        {
            if (listBuilt)
            {
                _ = SetupDiDestroyDriverInfoList(set, ref dev, SpditCompatDriver);
            }

            _ = SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static void Check(bool ok, string operation)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), operation);
        }
    }
}

internal sealed record SupportedInboxWinUsbInstallResult(
    bool Success,
    bool NeedReboot,
    bool MutationBoundaryCrossed,
    bool SelectedDriverApplied,
    bool DiInstallDeviceCalled,
    string Phase,
    string Error);

internal static class SupportedInboxWinUsbInstaller
{
    private const uint DiEnumSingleInf = 0x00010000;
    private const uint DiQuietInstall = 0x00800000;
    private const uint DiFlagsExAllowExcludedDrivers = 0x00000800;
    private const uint SpditClassDriver = 1;
    private const uint DiodInheritClassDrivers = 0x00000002;
    private const int ErrorNoMoreItems = 259;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        internal int cbSize;
        internal Guid ClassGuid;
        internal uint DevInst;
        internal IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SpDevinstallParams
    {
        internal int cbSize;
        internal uint Flags;
        internal uint FlagsEx;
        internal IntPtr hwndParent;
        internal IntPtr InstallMsgHandler;
        internal IntPtr InstallMsgHandlerContext;
        internal IntPtr FileQueue;
        internal IntPtr ClassInstallReserved;
        internal uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DriverPath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SpDrvinfoData
    {
        internal int cbSize;
        internal uint DriverType;
        internal IntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string MfgName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string ProviderName;
        internal System.Runtime.InteropServices.ComTypes.FILETIME DriverDate;
        internal ulong DriverVersion;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SpDrvinfoDetailData
    {
        internal int cbSize;
        internal System.Runtime.InteropServices.ComTypes.FILETIME InfDate;
        internal uint CompatIDsOffset;
        internal uint CompatIDsLength;
        internal IntPtr Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string SectionName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string InfFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string DrvDescription;
        internal char HardwareID;
    }

    private sealed record DriverDetail(string SectionName, string InfFileName, string HardwareId);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, IntPtr devInfo, ref SpDevinstallParams install);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDeviceInstallParamsW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstallParamsForDeviceW(IntPtr set, ref SpDevinfoData devInfo, ref SpDevinstallParams install);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, IntPtr devInfo, ref SpDevinstallParams install);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiSetDeviceInstallParamsW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetDeviceInstallParamsForDeviceW(IntPtr set, ref SpDevinfoData devInfo, ref SpDevinstallParams install);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiBuildDriverInfoList(IntPtr set, IntPtr devInfo, uint driverType);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDriverInfoW(IntPtr set, IntPtr devInfo, uint driverType, uint index, ref SpDrvinfoData driver);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDriverInfoDetailW(IntPtr set, IntPtr devInfo, ref SpDrvinfoData driver, IntPtr detailBuffer, uint detailBufferSize, out uint requiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDriverInfoDetailW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDriverInfoDetailForDeviceW(IntPtr set, ref SpDevinfoData devInfo, ref SpDrvinfoData driver, IntPtr detailBuffer, uint detailBufferSize, out uint requiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetSelectedDriverW(IntPtr set, IntPtr devInfo, ref SpDrvinfoData driver);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiSetSelectedDriverW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetSelectedDriverForDeviceW(IntPtr set, ref SpDevinfoData devInfo, ref SpDrvinfoData driver);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string instanceId, IntPtr hwndParent, uint openFlags, ref SpDevinfoData devInfo);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetSelectedDriverW(IntPtr set, ref SpDevinfoData devInfo, ref SpDrvinfoData driver);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDriverInfoList(IntPtr set, IntPtr devInfo, uint driverType);

    [DllImport("setupapi.dll", SetLastError = true, EntryPoint = "SetupDiDestroyDriverInfoList")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDriverInfoListForDevice(IntPtr set, ref SpDevinfoData devInfo, uint driverType);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("newdev.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DiInstallDevice(
        IntPtr hwndParent,
        IntPtr set,
        ref SpDevinfoData devInfo,
        ref SpDrvinfoData driver,
        uint flags,
        [MarshalAs(UnmanagedType.Bool)] out bool needReboot);

    internal static SupportedInboxWinUsbInstallResult Install(string instanceId, string winUsbInfPath)
    {
        IntPtr set = IntPtr.Zero;
        var dev = new SpDevinfoData();
        bool deviceOpened = false;
        bool mutationBoundary = false;
        bool selectedApplied = false;
        bool diInstallCalled = false;
        string phase = "BUILD_GLOBAL_DRIVER_LIST";
        try
        {
            set = CreateGlobalDriverSet(winUsbInfPath);

            phase = "OPEN_EXACT_WITH_INHERITED_CLASS_DRIVERS";
            dev = new SpDevinfoData { cbSize = Marshal.SizeOf<SpDevinfoData>() };
            Check(SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, DiodInheritClassDrivers, ref dev), "SetupDiOpenDeviceInfo(DIOD_INHERIT_CLASSDRVS)");
            deviceOpened = true;

            var perDeviceInstall = new SpDevinstallParams
            {
                cbSize = Marshal.SizeOf<SpDevinstallParams>(),
                DriverPath = string.Empty
            };
            Check(SetupDiGetDeviceInstallParamsForDeviceW(set, ref dev, ref perDeviceInstall), "SetupDiGetDeviceInstallParams(device)");
            perDeviceInstall.Flags |= DiQuietInstall;
            Check(SetupDiSetDeviceInstallParamsForDeviceW(set, ref dev, ref perDeviceInstall), "SetupDiSetDeviceInstallParams(device)");

            var inherited = new SpDrvinfoData
            {
                cbSize = Marshal.SizeOf<SpDrvinfoData>(),
                Description = string.Empty,
                MfgName = string.Empty,
                ProviderName = string.Empty
            };
            Check(SetupDiGetSelectedDriverW(set, ref dev, ref inherited), "SetupDiGetSelectedDriver(device)");
            DriverDetail inheritedDetail = GetDeviceDriverDetail(set, ref dev, ref inherited);
            if (!IsExactWinUsbModel(inherited, inheritedDetail, winUsbInfPath))
            {
                throw new InvalidOperationException(
                    $"Inherited selected driver is not exact WinUSB model: Provider={inherited.ProviderName}; Section={inheritedDetail.SectionName}; HardwareId={inheritedDetail.HardwareId}; Inf={inheritedDetail.InfFileName}");
            }

            phase = "SET_SELECTED_DRIVER_EXACT";
            mutationBoundary = true;
            Check(SetupDiSetSelectedDriverForDeviceW(set, ref dev, ref inherited), "SetupDiSetSelectedDriver(exact)");
            selectedApplied = true;

            phase = "DI_INSTALL_DEVICE";
            diInstallCalled = true;
            Check(DiInstallDevice(IntPtr.Zero, set, ref dev, ref inherited, 0, out bool needReboot), "DiInstallDevice(WinUSB)");
            return new SupportedInboxWinUsbInstallResult(true, needReboot, mutationBoundary, selectedApplied, diInstallCalled, "COMPLETED", string.Empty);
        }
        catch (Exception ex)
        {
            return new SupportedInboxWinUsbInstallResult(false, false, mutationBoundary, selectedApplied, diInstallCalled, phase, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            if (set != IntPtr.Zero && set != InvalidHandleValue)
            {
                if (deviceOpened)
                {
                    _ = SetupDiDestroyDriverInfoListForDevice(set, ref dev, SpditClassDriver);
                }

                _ = SetupDiDestroyDriverInfoList(set, IntPtr.Zero, SpditClassDriver);
                _ = SetupDiDestroyDeviceInfoList(set);
            }
        }
    }

    private static IntPtr CreateGlobalDriverSet(string winUsbInfPath)
    {
        IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (set == InvalidHandleValue)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfoList(classless) failed.");
        }

        try
        {
            var install = new SpDevinstallParams
            {
                cbSize = Marshal.SizeOf<SpDevinstallParams>(),
                DriverPath = string.Empty
            };
            Check(SetupDiGetDeviceInstallParamsW(set, IntPtr.Zero, ref install), "SetupDiGetDeviceInstallParams(global)");
            install.Flags |= DiEnumSingleInf | DiQuietInstall;
            install.FlagsEx |= DiFlagsExAllowExcludedDrivers;
            install.DriverPath = winUsbInfPath;
            Check(SetupDiSetDeviceInstallParamsW(set, IntPtr.Zero, ref install), "SetupDiSetDeviceInstallParams(global)");
            Check(SetupDiBuildDriverInfoList(set, IntPtr.Zero, SpditClassDriver), "SetupDiBuildDriverInfoList(global)");

            var exact = new List<(SpDrvinfoData Driver, DriverDetail Detail)>();
            for (uint index = 0; ; index++)
            {
                var driver = new SpDrvinfoData
                {
                    cbSize = Marshal.SizeOf<SpDrvinfoData>(),
                    Description = string.Empty,
                    MfgName = string.Empty,
                    ProviderName = string.Empty
                };
                if (!SetupDiEnumDriverInfoW(set, IntPtr.Zero, SpditClassDriver, index, ref driver))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ErrorNoMoreItems)
                    {
                        break;
                    }

                    throw new Win32Exception(error, "SetupDiEnumDriverInfo(global) failed.");
                }

                DriverDetail detail = GetGlobalDriverDetail(set, ref driver);
                if (IsExactWinUsbModel(driver, detail, winUsbInfPath))
                {
                    exact.Add((driver, detail));
                }
            }

            if (exact.Count != 1)
            {
                throw new InvalidOperationException($"winusb.inf exact model count must be 1, actual={exact.Count}.");
            }

            SpDrvinfoData selectedDriver = exact[0].Driver;
            Check(SetupDiSetSelectedDriverW(set, IntPtr.Zero, ref selectedDriver), "SetupDiSetSelectedDriver(global)");
            return set;
        }
        catch
        {
            _ = SetupDiDestroyDriverInfoList(set, IntPtr.Zero, SpditClassDriver);
            _ = SetupDiDestroyDeviceInfoList(set);
            throw;
        }
    }

    private static DriverDetail GetGlobalDriverDetail(IntPtr set, ref SpDrvinfoData driver)
    {
        _ = SetupDiGetDriverInfoDetailW(set, IntPtr.Zero, ref driver, IntPtr.Zero, 0, out uint required);
        if (required == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetDriverInfoDetail(global,size) failed.");
        }

        IntPtr buffer = Marshal.AllocHGlobal(checked((int)required));
        try
        {
            for (int i = 0; i < checked((int)required); i++)
            {
                Marshal.WriteByte(buffer, i, 0);
            }
            Marshal.WriteInt32(buffer, Marshal.SizeOf<SpDrvinfoDetailData>());
            Check(SetupDiGetDriverInfoDetailW(set, IntPtr.Zero, ref driver, buffer, required, out _), "SetupDiGetDriverInfoDetail(global)");
            return DetailFromBuffer(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static DriverDetail GetDeviceDriverDetail(IntPtr set, ref SpDevinfoData dev, ref SpDrvinfoData driver)
    {
        _ = SetupDiGetDriverInfoDetailForDeviceW(set, ref dev, ref driver, IntPtr.Zero, 0, out uint required);
        if (required == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetDriverInfoDetail(device,size) failed.");
        }

        IntPtr buffer = Marshal.AllocHGlobal(checked((int)required));
        try
        {
            for (int i = 0; i < checked((int)required); i++)
            {
                Marshal.WriteByte(buffer, i, 0);
            }
            Marshal.WriteInt32(buffer, Marshal.SizeOf<SpDrvinfoDetailData>());
            Check(SetupDiGetDriverInfoDetailForDeviceW(set, ref dev, ref driver, buffer, required, out _), "SetupDiGetDriverInfoDetail(device)");
            return DetailFromBuffer(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static DriverDetail DetailFromBuffer(IntPtr buffer)
    {
        SpDrvinfoDetailData detail = Marshal.PtrToStructure<SpDrvinfoDetailData>(buffer);
        int hardwareOffset = Marshal.OffsetOf<SpDrvinfoDetailData>(nameof(SpDrvinfoDetailData.HardwareID)).ToInt32();
        string hardwareId = Marshal.PtrToStringUni(IntPtr.Add(buffer, hardwareOffset)) ?? string.Empty;
        return new DriverDetail(detail.SectionName ?? string.Empty, detail.InfFileName ?? string.Empty, hardwareId);
    }

    private static bool IsExactWinUsbModel(SpDrvinfoData driver, DriverDetail detail, string requestedInf)
    {
        return (driver.ProviderName ?? string.Empty).StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) &&
               detail.SectionName.Equals("WINUSB", StringComparison.OrdinalIgnoreCase) &&
               detail.HardwareId.Equals("USB\\MS_COMP_WINUSB", StringComparison.OrdinalIgnoreCase) &&
               Path.GetFileName(detail.InfFileName).Equals(Path.GetFileName(requestedInf), StringComparison.OrdinalIgnoreCase);
    }

    private static void Check(bool ok, string operation)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), operation);
        }
    }
}
