// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Runtime.InteropServices;
using System.Text;

namespace D10MotionControl.Infrastructure;

internal readonly record struct ForegroundProcessSnapshot(IntPtr WindowHandle, uint ProcessId, string ExecutablePath);

internal sealed class ForegroundProcessObserver
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int MaximumExecutablePathCharacters = 32_768;

    public ForegroundProcessSnapshot? TryCapture()
    {
        IntPtr windowHandle = GetForegroundWindow();
        if (windowHandle == IntPtr.Zero)
        {
            return null;
        }

        _ = GetWindowThreadProcessId(windowHandle, out uint processId);
        if (processId == 0)
        {
            return null;
        }

        IntPtr processHandle = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, processId);
        if (processHandle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var path = new StringBuilder(MaximumExecutablePathCharacters);
            uint size = (uint)path.Capacity;
            if (!QueryFullProcessImageName(processHandle, 0, path, ref size) || size == 0)
            {
                return null;
            }

            string executablePath = path.ToString(0, checked((int)size));
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return null;
            }

            return new ForegroundProcessSnapshot(windowHandle, processId, executablePath);
        }
        finally
        {
            _ = CloseHandle(processHandle);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr windowHandle, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr processHandle, uint flags, StringBuilder executablePath, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
