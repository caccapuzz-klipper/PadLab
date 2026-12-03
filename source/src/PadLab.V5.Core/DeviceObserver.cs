// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PadLab.V5.Core;

public static class DeviceObserver
{
    public static IReadOnlyList<DeviceCandidate> EnumerateCandidates()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("V5 device observation requires Windows.");
        }

        IReadOnlySet<string> p0uIds = P0UInterfaceEnumerator.Enumerate()
            .Select(x => x.InstanceId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return NativePnP.EnumeratePresentUsbDevices()
            .Where(x => V5InstanceId.IsTopLevelCandidate(x.InstanceId))
            .GroupBy(x => x.InstanceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(x =>
            {
                ObservationValue<string> driverInf = x.ProblemCodeKnown && x.ProblemCode == 28 && string.IsNullOrEmpty(x.DriverKey)
                    ? new ObservationValue<string>(string.Empty, string.Empty)
                    : ReadDriverInfPath(x.DriverKey);
                string observationError = JoinErrors(x.ObservationError, driverInf.Error);
                return new DeviceCandidate(
                    x.InstanceId,
                    x.ClassGuid,
                    x.Service,
                    driverInf.Value,
                    x.HardwareIds,
                    x.ProblemCode,
                    x.ProblemCodeKnown,
                    p0uIds.Contains(x.InstanceId),
                    observationError);
            })
            .OrderBy(x => x.InstanceId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static DeviceCandidate? GetExact(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        DeviceCandidate[] matches = EnumerateCandidates()
            .Where(x => x.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidOperationException($"Exact target appeared {matches.Length} times: {instanceId}")
        };
    }

    public static RawDeviceState ReadExactState(string instanceId)
    {
        try
        {
            DeviceCandidate? target = GetExact(instanceId);
            if (target is null)
            {
                return new RawDeviceState(RawDeviceMode.Absent, null, "Target is not present.", string.Empty);
            }

            return ClassifyObservedTarget(target);
        }
        catch (Exception ex)
        {
            return new RawDeviceState(RawDeviceMode.ReadError, null, string.Empty, ex.Message);
        }
    }

    internal static RawDeviceState ClassifyObservedTarget(DeviceCandidate target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (!string.IsNullOrWhiteSpace(target.ObservationError))
        {
            return new RawDeviceState(
                RawDeviceMode.ReadError,
                target,
                $"InstanceId={target.InstanceId}",
                target.ObservationError);
        }

        if (!target.ProblemCodeKnown)
        {
            return new RawDeviceState(
                RawDeviceMode.ReadError,
                target,
                "ProblemCode could not be read.",
                "Windows did not provide a reliable device problem code.");
        }

        string infLeaf = Path.GetFileName(target.DriverInfPath ?? string.Empty);
        bool healthy = target.ProblemCode == 0;
        bool hasExactHardwareId = D10UsbIdentity.HasSupportedHardwareId(target.HardwareIds);
        if (target.ProblemCode == 28 && hasExactHardwareId)
        {
            return new RawDeviceState(RawDeviceMode.DriverMissing, target,
                "Windows Code 28: driver not installed.", string.Empty);
        }

        bool officialInf = D10UsbIdentity.IsOfficialInfLeaf(infLeaf, target.HardwareIds);
        bool officialBinding = healthy && hasExactHardwareId && officialInf;

        if (officialBinding && !target.HasP0UInterface)
        {
            return new RawDeviceState(
                RawDeviceMode.OfficialHealthy,
                target,
                $"Service={target.Service}; INF={target.DriverInfPath}; ProblemCode=0; P0U=false",
                string.Empty);
        }

        if (officialBinding && target.HasP0UInterface)
        {
            return new RawDeviceState(
                RawDeviceMode.PartialOrOther,
                target,
                $"Official binding is healthy but stale P0U interface state remains; Service={target.Service}; INF={target.DriverInfPath}; ProblemCode=0; P0U=true",
                string.Empty);
        }

        if (healthy && hasExactHardwareId && target.HasP0UInterface)
        {
            P0UOpenCheck open = P0UInterfaceEnumerator.TryOpenExact(target.InstanceId);
            if (open.Success)
            {
                if (target.Service.Equals("WinUSB", StringComparison.OrdinalIgnoreCase) &&
                    infLeaf.Equals("winusb.inf", StringComparison.OrdinalIgnoreCase))
                {
                    return new RawDeviceState(
                        RawDeviceMode.SystemInboxWinUsbReady,
                        target,
                        $"Service=WinUSB; INF=winusb.inf; P0U={open.DevicePath}; ProblemCode=0",
                        string.Empty);
                }

                return new RawDeviceState(
                    RawDeviceMode.ExistingWinUsbProbeEligible,
                    target,
                    $"P0U exact-open succeeded; Service={target.Service}; INF={target.DriverInfPath}",
                    string.Empty);
            }
        }

        return new RawDeviceState(
            RawDeviceMode.PartialOrOther,
            target,
            $"Service={target.Service}; INF={target.DriverInfPath}; HardwareIds={string.Join("|", target.HardwareIds)}; ProblemCode={target.ProblemCode}; P0U={target.HasP0UInterface}",
            string.Empty);
    }

    private sealed record ObservationValue<T>(T Value, string Error);

    private static string JoinErrors(params string[] errors) =>
        string.Join(" | ", errors.Where(x => !string.IsNullOrWhiteSpace(x)));

    private static ObservationValue<string> ReadDriverInfPath(string driverKey)
    {
        if (string.IsNullOrWhiteSpace(driverKey))
        {
            return new ObservationValue<string>(string.Empty, "SPDRP_DRIVER was empty; DriverInfPath is unknown.");
        }

        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverKey}", writable: false);
            if (key is null)
            {
                return new ObservationValue<string>(string.Empty, $"Driver software key could not be opened for {driverKey}.");
            }

            string infPath = key.GetValue("InfPath") as string ?? string.Empty;
            return string.IsNullOrWhiteSpace(infPath)
                ? new ObservationValue<string>(string.Empty, $"Driver InfPath is missing/empty for {driverKey}.")
                : new ObservationValue<string>(infPath, string.Empty);
        }
        catch (Exception ex)
        {
            return new ObservationValue<string>(string.Empty, $"Driver InfPath read failed for {driverKey}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static class NativePnP
    {
        private static readonly IntPtr InvalidHandleValue = new(-1);
        private const uint DigcfPresent = 0x00000002;
        private const uint DigcfAllClasses = 0x00000004;
        private const int ErrorNoMoreItems = 259;
        private const int ErrorInsufficientBuffer = 122;
        private const int ErrorNotFound = 1168;
        private const uint DevpropTypeString = 0x12;
        private static readonly Guid DevicePropertyFormat = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
        private const int CrSuccess = 0;
        private const uint SpdrpHardwareId = 0x00000001;
        private const uint SpdrpService = 0x00000004;
        private const uint SpdrpDriver = 0x00000009;

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDevinfoData
        {
            internal int cbSize;
            internal Guid ClassGuid;
            internal uint DevInst;
            internal IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(
            IntPtr classGuid,
            string? enumerator,
            IntPtr hwndParent,
            uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInfo(
            IntPtr deviceInfoSet,
            uint memberIndex,
            ref SpDevinfoData deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInstanceIdW(
            IntPtr deviceInfoSet,
            ref SpDevinfoData deviceInfoData,
            StringBuilder deviceInstanceId,
            int deviceInstanceIdSize,
            out int requiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceRegistryPropertyW(
            IntPtr deviceInfoSet,
            ref SpDevinfoData deviceInfoData,
            uint property,
            out uint propertyRegDataType,
            byte[]? propertyBuffer,
            uint propertyBufferSize,
            out uint requiredSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct Devpropkey
        {
            internal Guid FormatId;
            internal uint PropertyId;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDevicePropertyW(
            IntPtr deviceInfoSet, ref SpDevinfoData deviceInfoData, ref Devpropkey propertyKey,
            out uint propertyType, byte[] propertyBuffer, uint propertyBufferSize,
            out uint requiredSize, uint flags);

        [DllImport("setupapi.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_Status(
            out uint status,
            out uint problemNumber,
            uint devInst,
            int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_Parent(out uint parentDevInst, uint devInst, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_IDW(uint devInst, char[] buffer, int bufferLength, int flags);

        private static bool IsVirtualBusDevice(uint devInst)
        {
            if (CM_Get_Parent(out uint parent, devInst, 0) != CrSuccess)
            {
                return false;
            }

            char[] buffer = new char[400];
            if (CM_Get_Device_IDW(parent, buffer, buffer.Length, 0) != CrSuccess)
            {
                return false;
            }

            string parentId = new string(buffer).TrimEnd('\0');
            return parentId.StartsWith("ROOT" + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        internal sealed record DeviceRecord(
            string InstanceId,
            Guid ClassGuid,
            string Service,
            string DriverKey,
            IReadOnlyList<string> HardwareIds,
            int ProblemCode,
            bool ProblemCodeKnown,
            string ObservationError);

        internal static IReadOnlyList<DeviceRecord> EnumeratePresentUsbDevices()
        {
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, "USB", IntPtr.Zero, DigcfPresent | DigcfAllClasses);
            if (set == InvalidHandleValue)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetClassDevs(USB) failed.");
            }

            var result = new List<DeviceRecord>();
            try
            {
                for (uint index = 0; ; index++)
                {
                    var data = new SpDevinfoData { cbSize = Marshal.SizeOf<SpDevinfoData>() };
                    if (!SetupDiEnumDeviceInfo(set, index, ref data))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == ErrorNoMoreItems)
                        {
                            break;
                        }

                        throw new Win32Exception(error, $"SetupDiEnumDeviceInfo failed at index {index}.");
                    }

                    string instanceId = GetInstanceId(set, ref data);
                    if (IsVirtualBusDevice(data.DevInst))
                    {
                        // ViGEm's virtual Xbox 360 pad (created by PadLab itself) reports the same
                        // USB\VID_045E&PID_028E id as a real D10 but hangs off a ROOT bus node.
                        continue;
                    }

                    int statusResult = CM_Get_DevNode_Status(out _, out uint problem, data.DevInst, 0);
                    bool missingDriver = statusResult == CrSuccess && problem == 28 && V5InstanceId.IsTopLevelCandidate(instanceId);
                    ObservationValue<string> service = missingDriver
                        ? GetOptionalDriverProperty(set, ref data, 6, "DEVPKEY_Device_Service")
                        : GetStringProperty(set, ref data, SpdrpService, "SPDRP_SERVICE");
                    ObservationValue<string> driverKey = missingDriver
                        ? GetOptionalDriverProperty(set, ref data, 11, "DEVPKEY_Device_Driver")
                        : GetStringProperty(set, ref data, SpdrpDriver, "SPDRP_DRIVER");
                    ObservationValue<IReadOnlyList<string>> hardwareIds = GetMultiStringProperty(set, ref data, SpdrpHardwareId, "SPDRP_HARDWAREID");
                    string problemError = statusResult == CrSuccess
                        ? string.Empty
                        : $"CM_Get_DevNode_Status failed: CR=0x{statusResult:X8}.";
                    result.Add(new DeviceRecord(
                        instanceId,
                        data.ClassGuid,
                        service.Value,
                        driverKey.Value,
                        hardwareIds.Value,
                        statusResult == CrSuccess ? unchecked((int)problem) : -1,
                        statusResult == CrSuccess,
                        JoinErrors(service.Error, driverKey.Error, hardwareIds.Error, problemError)));
                }
            }
            finally
            {
                _ = SetupDiDestroyDeviceInfoList(set);
            }

            return result;
        }

        private static string GetInstanceId(IntPtr set, ref SpDevinfoData data)
        {
            var id = new StringBuilder(2048);
            if (!SetupDiGetDeviceInstanceIdW(set, ref data, id, id.Capacity, out _))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetDeviceInstanceId failed.");
            }

            return id.ToString();
        }

        private static ObservationValue<IReadOnlyList<string>> GetMultiStringProperty(
            IntPtr set,
            ref SpDevinfoData data,
            uint property,
            string propertyName)
        {
            byte[] buffer = new byte[1024];
            if (!SetupDiGetDeviceRegistryPropertyW(
                    set,
                    ref data,
                    property,
                    out _,
                    buffer,
                    checked((uint)buffer.Length),
                    out uint required))
            {
                int error = Marshal.GetLastWin32Error();
                if (error != ErrorInsufficientBuffer || required == 0)
                {
                    return new ObservationValue<IReadOnlyList<string>>(
                        Array.Empty<string>(),
                        $"{propertyName} read failed: Win32={error}.");
                }

                buffer = new byte[checked((int)required)];
                if (!SetupDiGetDeviceRegistryPropertyW(
                        set,
                        ref data,
                        property,
                        out _,
                        buffer,
                        checked((uint)buffer.Length),
                        out required))
                {
                    int retryError = Marshal.GetLastWin32Error();
                    return new ObservationValue<IReadOnlyList<string>>(
                        Array.Empty<string>(),
                        $"{propertyName} retry failed: Win32={retryError}.");
                }
            }

            int length = checked((int)Math.Min(required, (uint)buffer.Length));
            string value = Encoding.Unicode.GetString(buffer, 0, length);
            string[] values = value.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return values.Length == 0
                ? new ObservationValue<IReadOnlyList<string>>(Array.Empty<string>(), $"{propertyName} was empty.")
                : new ObservationValue<IReadOnlyList<string>>(values, string.Empty);
        }

        // Code 28 allows a genuinely absent driver property, not a failed read.
        private static ObservationValue<string> GetOptionalDriverProperty(
            IntPtr set, ref SpDevinfoData data, uint propertyId, string propertyName)
        {
            var key = new Devpropkey { FormatId = DevicePropertyFormat, PropertyId = propertyId };
            byte[] buffer = new byte[512];
            bool ok = SetupDiGetDevicePropertyW(set, ref data, ref key, out uint type, buffer,
                (uint)buffer.Length, out uint required, 0);
            if (!ok && Marshal.GetLastWin32Error() == ErrorInsufficientBuffer && required > 0)
            {
                buffer = new byte[checked((int)required)];
                ok = SetupDiGetDevicePropertyW(set, ref data, ref key, out type, buffer,
                    (uint)buffer.Length, out required, 0);
            }
            if (!ok)
            {
                int error = Marshal.GetLastWin32Error();
                return new ObservationValue<string>(string.Empty,
                    error == ErrorNotFound ? string.Empty : $"{propertyName} read failed: Win32={error}.");
            }
            if (type != DevpropTypeString)
            {
                return new ObservationValue<string>(string.Empty, $"{propertyName} has unexpected property type {type}.");
            }
            string value = Encoding.Unicode.GetString(buffer, 0, checked((int)required)).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(value)
                ? new ObservationValue<string>(string.Empty, $"{propertyName} was empty.")
                : new ObservationValue<string>(value, string.Empty);
        }

        private static ObservationValue<string> GetStringProperty(
            IntPtr set,
            ref SpDevinfoData data,
            uint property,
            string propertyName)
        {
            byte[] buffer = new byte[512];
            if (!SetupDiGetDeviceRegistryPropertyW(
                    set,
                    ref data,
                    property,
                    out _,
                    buffer,
                    checked((uint)buffer.Length),
                    out uint required))
            {
                int error = Marshal.GetLastWin32Error();
                if (error != ErrorInsufficientBuffer || required == 0)
                {
                    return new ObservationValue<string>(string.Empty, $"{propertyName} read failed: Win32={error}.");
                }

                buffer = new byte[checked((int)required)];
                if (!SetupDiGetDeviceRegistryPropertyW(
                        set,
                        ref data,
                        property,
                        out _,
                        buffer,
                        checked((uint)buffer.Length),
                        out required))
                {
                    int retryError = Marshal.GetLastWin32Error();
                    return new ObservationValue<string>(string.Empty, $"{propertyName} retry failed: Win32={retryError}.");
                }
            }

            int length = checked((int)Math.Min(required, (uint)buffer.Length));
            string value = Encoding.Unicode.GetString(buffer, 0, length).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(value)
                ? new ObservationValue<string>(string.Empty, $"{propertyName} was empty.")
                : new ObservationValue<string>(value, string.Empty);
        }
    }
}
