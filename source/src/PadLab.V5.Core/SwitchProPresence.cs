// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Runtime.InteropServices;

namespace PadLab.V5.Core;

/// <summary>
/// Passive detection of a D10 running in Switch (Nintendo Switch Pro Controller) mode.
/// That mode needs no driver change: the runtime reads it through the inbox HID stack.
/// </summary>
public static class SwitchProPresence
{
    public const string UsbPathFragment = "vid_057e&pid_2009";
    public const string BluetoothPathFragment = "vid&0002057e_pid&2009";

    private static readonly Guid FallbackHidGuid = new("4d1e55b2-f16f-11cf-88cb-001111000030");

    /// <summary>Returns the HID interface paths of present Switch Pro controllers.</summary>
    public static IReadOnlyList<string> EnumeratePaths()
    {
        var result = new List<string>();
        Guid guid;
        try
        {
            HidD_GetHidGuid(out guid);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            guid = FallbackHidGuid;
        }

        IntPtr set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == new IntPtr(-1))
        {
            return result;
        }

        try
        {
            for (int index = 0; ; index++)
            {
                var data = new SpDeviceInterfaceData { cbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref data))
                {
                    break;
                }

                _ = SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out int required, IntPtr.Zero);
                if (required <= 0)
                {
                    continue;
                }

                IntPtr detail = Marshal.AllocHGlobal(required);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, required, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4)) ?? string.Empty;
                    if (path.Contains(UsbPathFragment, StringComparison.OrdinalIgnoreCase) ||
                        path.Contains(BluetoothPathFragment, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(path);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            _ = SetupDiDestroyDeviceInfoList(set);
        }

        return result;
    }

    /// <summary>
    /// Converts a HID interface path (\\?\hid#vid_057e&amp;pid_2009#6&amp;...#{guid}) to the
    /// device instance id form (HID\VID_057E&amp;PID_2009\6&amp;...).
    /// </summary>
    public static string ToInstanceId(string path)
    {
        string trimmed = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        int guidStart = trimmed.LastIndexOf("#{", StringComparison.Ordinal);
        if (guidStart > 0)
        {
            trimmed = trimmed[..guidStart];
        }

        return trimmed.Replace('#', '\\').ToUpperInvariant();
    }

    public static bool IsBluetoothPath(string path) =>
        path.Contains(BluetoothPathFragment, StringComparison.OrdinalIgnoreCase);

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        internal int cbSize;
        internal Guid InterfaceClassGuid;
        internal int Flags;
        internal IntPtr Reserved;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, int index, ref SpDeviceInterfaceData data);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, int detailSize, out int requiredSize, IntPtr devInfo);

    [DllImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
