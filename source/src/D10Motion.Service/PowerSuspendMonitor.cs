// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace D10Motion.Service;

/// <summary>
/// Process-level suspend notification for the headless Service. The Service exits on suspend;
/// the GUI resume path starts a fresh process/session instead of trusting pre-suspend handles.
/// </summary>
internal sealed class PowerSuspendMonitor : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint PbtApmSuspend = 0x0004;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint DeviceNotifyCallbackRoutine(IntPtr context, uint eventType, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceNotifySubscribeParameters
    {
        internal DeviceNotifyCallbackRoutine Callback;
        internal IntPtr Context;
    }

    private readonly Action _onSuspend;
    private readonly DeviceNotifyCallbackRoutine _callback;
    private IntPtr _parameters;
    private IntPtr _registration;
    private bool _disposed;

    private PowerSuspendMonitor(Action onSuspend)
    {
        _onSuspend = onSuspend;
        _callback = OnPowerEvent;
        var parameters = new DeviceNotifySubscribeParameters
        {
            Callback = _callback,
            Context = IntPtr.Zero
        };
        _parameters = Marshal.AllocHGlobal(Marshal.SizeOf<DeviceNotifySubscribeParameters>());
        Marshal.StructureToPtr(parameters, _parameters, fDeleteOld: false);
        uint result = PowerRegisterSuspendResumeNotification(
            DeviceNotifyCallback,
            _parameters,
            out _registration);
        if (result != 0)
        {
            Dispose();
            throw new Win32Exception(checked((int)result));
        }
    }

    internal static PowerSuspendMonitor? TryCreate(Action onSuspend, Action<string> warning)
    {
        try
        {
            return new PowerSuspendMonitor(onSuspend);
        }
        catch (Exception ex)
        {
            warning("Suspend/resume notification registration failed; GUI power hook remains available: " + ex.Message);
            return null;
        }
    }

    private uint OnPowerEvent(IntPtr context, uint eventType, IntPtr setting)
    {
        if (eventType == PbtApmSuspend)
        {
            try { _onSuspend(); } catch { }
        }
        return 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        if (_registration != IntPtr.Zero)
        {
            _ = PowerUnregisterSuspendResumeNotification(_registration);
            _registration = IntPtr.Zero;
        }
        if (_parameters != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_parameters);
            _parameters = IntPtr.Zero;
        }
        GC.KeepAlive(_callback);
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerRegisterSuspendResumeNotification(
        uint flags,
        IntPtr recipient,
        out IntPtr registrationHandle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registrationHandle);
}
