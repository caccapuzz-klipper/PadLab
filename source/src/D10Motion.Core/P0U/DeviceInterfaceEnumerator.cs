// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Runtime.InteropServices;
using System.Text;

namespace D10Motion.Core.P0U;

internal static class DeviceInterfaceEnumerator
{
    private static readonly IntPtr InvalidHandle = new(-1);

    // 045E:028E = original D10 revision; 11C0:5506 = composite D10 revision (EP83 without IMU);
    // 2345:E062 MI_00 = 2.4 GHz receiver XInput interface (EP81/EP02 only, no IMU).
    private static readonly (string PathFragment, string InstancePrefix)[] SupportedIds =
    {
        ("vid_045e&pid_028e#", "USB\\VID_045E&PID_028E\\"),
        ("vid_11c0&pid_5506#", "USB\\VID_11C0&PID_5506\\"),
        ("vid_2345&pid_e062&mi_00#", "USB\\VID_2345&PID_E062&MI_00\\")
    };

    internal static IReadOnlyList<DevicePathRecord> EnumerateD10Paths()
    {
        var result = new List<DevicePathRecord>();
        // Only the P0U-owned interface is a valid WinUSB candidate.
        // The generic USB interface also exists while xusb22 is active and must never
        // be passed to WinUsb_Initialize (that produced the misleading error 87).
        EnumerateGuid(NativeMethods.D10WinUsbInterfaceGuid, result);
        return result
            .Where(x => SupportedIds.Any(id =>
                        x.DevicePath.Contains(id.PathFragment, StringComparison.OrdinalIgnoreCase) ||
                        x.InstanceId.StartsWith(id.InstancePrefix, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(x => x.DevicePath, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First())
            .ToList();
    }

    private static void EnumerateGuid(Guid guid, List<DevicePathRecord> result)
    {
        IntPtr set = NativeMethods.SetupDiGetClassDevsW(
            ref guid,
            null,
            IntPtr.Zero,
            NativeMethods.DIGCF_PRESENT | NativeMethods.DIGCF_DEVICEINTERFACE);
        if (set == InvalidHandle)
        {
            return;
        }

        try
        {
            for (uint index = 0; ; index++)
            {
                var interfaceData = new NativeMethods.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = Marshal.SizeOf<NativeMethods.SP_DEVICE_INTERFACE_DATA>()
                };
                if (!NativeMethods.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref interfaceData))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == NativeMethods.ERROR_NO_MORE_ITEMS)
                    {
                        break;
                    }

                    continue;
                }

                var devInfo = new NativeMethods.SP_DEVINFO_DATA
                {
                    cbSize = Marshal.SizeOf<NativeMethods.SP_DEVINFO_DATA>()
                };
                _ = NativeMethods.SetupDiGetDeviceInterfaceDetailW(
                    set,
                    ref interfaceData,
                    IntPtr.Zero,
                    0,
                    out uint required,
                    ref devInfo);
                if (required == 0)
                {
                    continue;
                }

                IntPtr detail = Marshal.AllocHGlobal((int)required);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!NativeMethods.SetupDiGetDeviceInterfaceDetailW(
                        set,
                        ref interfaceData,
                        detail,
                        required,
                        out _,
                        ref devInfo))
                    {
                        continue;
                    }

                    string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4)) ?? string.Empty;
                    var id = new StringBuilder(1024);
                    string instanceId = NativeMethods.SetupDiGetDeviceInstanceIdW(
                        set,
                        ref devInfo,
                        id,
                        id.Capacity,
                        out _)
                        ? id.ToString()
                        : string.Empty;
                    result.Add(new DevicePathRecord(guid, path, instanceId));
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            NativeMethods.SetupDiDestroyDeviceInfoList(set);
        }
    }
}
