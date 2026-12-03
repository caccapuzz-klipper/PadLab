// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace D10Motion.Core.P0U;

internal sealed class HighResolutionSlotTimer : IDisposable
{
    private readonly SafeWaitHandle _handle;
    private bool _disposed;

    private HighResolutionSlotTimer(SafeWaitHandle handle)
    {
        _handle = handle;
    }

    internal string TimerType => "CREATE_WAITABLE_TIMER_HIGH_RESOLUTION";

    internal static HighResolutionSlotTimer Create()
    {
        SafeWaitHandle handle = NativeMethods.CreateWaitableTimerExW(
            IntPtr.Zero,
            null,
            NativeMethods.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            NativeMethods.TIMER_MODIFY_STATE | NativeMethods.SYNCHRONIZE);
        if (handle.IsInvalid)
        {
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "CreateWaitableTimerExW(high-resolution) failed.");
        }

        return new HighResolutionSlotTimer(handle);
    }

    internal void WaitUntilQpc(long targetQpc, CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(HighResolutionSlotTimer));
        }
        cancellationToken.ThrowIfCancellationRequested();

        long nowQpc = Stopwatch.GetTimestamp();
        long remainingQpc = targetQpc - nowQpc;
        if (remainingQpc <= 0)
        {
            return;
        }

        Int128 numerator = (Int128)remainingQpc * 10_000_000;
        long relative100Ns = checked((long)((numerator + Stopwatch.Frequency - 1) / Stopwatch.Frequency));
        long dueTime = -Math.Max(1L, relative100Ns);
        if (!NativeMethods.SetWaitableTimerEx(
                _handle,
                ref dueTime,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                0))
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "SetWaitableTimerEx failed.");
        }

        uint result = NativeMethods.WaitForSingleObject(_handle, NativeMethods.INFINITE);
        if (result == NativeMethods.WAIT_OBJECT_0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        if (result == NativeMethods.WAIT_FAILED)
        {
            throw new Win32Exception(
                System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "WaitForSingleObject(high-resolution timer) failed.");
        }

        throw new Win32Exception($"Unexpected high-resolution timer wait result 0x{result:X8}.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_handle.IsInvalid)
        {
            NativeMethods.CancelWaitableTimer(_handle);
        }
        _handle.Dispose();
    }
}
