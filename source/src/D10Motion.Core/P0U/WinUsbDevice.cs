// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace D10Motion.Core.P0U;

internal sealed class D10WirelessFirmwareUnsupportedException : InvalidOperationException
{
    internal D10WirelessFirmwareUnsupportedException(string message)
        : base(message)
    {
    }
}

internal sealed class WinUsbDevice : IDisposable
{
    private readonly SafeFileHandle _deviceHandle;
    private readonly List<IntPtr> _interfaceHandles;
    private readonly IntPtr _defaultInterface;
    private readonly object _writeGate = new();
    private readonly object _controlGate = new();
    private bool _disposed;

    private WinUsbDevice(
        SafeFileHandle deviceHandle,
        List<IntPtr> interfaceHandles,
        IntPtr defaultInterface,
        DevicePathRecord path,
        List<InterfaceRecord> interfaces)
    {
        _deviceHandle = deviceHandle;
        _interfaceHandles = interfaceHandles;
        _defaultInterface = defaultInterface;
        Path = path;
        Interfaces = interfaces;
    }

    // D10 in Switch (Pro Controller) mode: HID transport presented to the runtime as a wired D10.
    private WinUsbDevice(SwitchProHidTransport proHid)
    {
        _proHid = proHid;
        _deviceHandle = new SafeFileHandle(IntPtr.Zero, ownsHandle: false);
        _interfaceHandles = new List<IntPtr>();
        _defaultInterface = IntPtr.Zero;
        Path = new DevicePathRecord(Guid.Empty, proHid.DevicePath, proHid.InstanceId);
        Interfaces = new List<InterfaceRecord>
        {
            new(0, 0xFF, 0x5D, 0x01, IntPtr.Zero, new List<PipeRecord>
            {
                new(0, 0xFF, 0x5D, 0x01, 0x81, UsbdPipeType.Interrupt, 64, 1, IntPtr.Zero),
                new(0, 0xFF, 0x5D, 0x01, 0x02, UsbdPipeType.Interrupt, 64, 1, IntPtr.Zero)
            }),
            new(2, 0x03, 0x00, 0x00, IntPtr.Zero, new List<PipeRecord>
            {
                new(2, 0x03, 0x00, 0x00, 0x83, UsbdPipeType.Interrupt, 64, 1, IntPtr.Zero)
            })
        };
        Kind = D10DeviceKind.WiredUsb;
    }

    private readonly SwitchProHidTransport? _proHid;

    internal DevicePathRecord Path { get; }
    internal IReadOnlyList<InterfaceRecord> Interfaces { get; }
    internal D10DeviceKind Kind { get; private set; }
    internal bool IsSwitchProHid => _proHid is not null;

    private const string InputOnlyReceiverPrefix = "USB\\VID_2345&PID_E062&MI_00\\";

    /// <summary>True for a device that provides gamepad input and rumble but no IMU stream.</summary>
    internal bool IsInputOnly { get; private set; }
    internal SwitchProHidTransport SwitchPro => _proHid ?? throw new InvalidOperationException("Not a Switch Pro HID device.");
    internal string KindText => _proHid is not null
        ? $"Switch Pro HID ({(_proHid.IsBluetooth ? "Bluetooth" : "USB")}) / IMU 0x30"
        : IsInputOnly
            ? "2.4G receiver / EP81 (no IMU)"
        : Kind == D10DeviceKind.WiredUsb
            ? "USB有线 / EP83"
            : "2.4G V0.5ae / C0-5A+C0-5C";

    private static WinUsbDevice? TryOpenSwitchPro(Action<string> log, string? exactInstanceId = null)
    {
        IReadOnlyList<string> paths = SwitchProHidTransport.EnumeratePaths();
        if (exactInstanceId is not null)
        {
            paths = paths
                .Where(x => SwitchProInstanceId(x).Equals(exactInstanceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        if (paths.Count == 0)
        {
            return null;
        }

        if (paths.Count > 1)
        {
            throw new InvalidOperationException(
                $"Multiple Switch Pro HID controllers were found ({paths.Count}). Leave only one connected.");
        }

        log($"Trying Switch Pro HID {paths[0]}");
        SwitchProHidTransport transport = SwitchProHidTransport.Open(paths[0], log);
        log($"Backend auto-detected: Switch Pro HID ({(transport.IsBluetooth ? "Bluetooth" : "USB")}).");
        return new WinUsbDevice(transport);
    }

    /// <summary>HID interface path to the device instance id form used by the device picker.</summary>
    internal static string SwitchProInstanceId(string path)
    {
        string trimmed = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        int guidStart = trimmed.LastIndexOf("#{", StringComparison.Ordinal);
        if (guidStart > 0)
        {
            trimmed = trimmed[..guidStart];
        }

        return trimmed.Replace('#', '\\').ToUpperInvariant();
    }

    internal static WinUsbDevice OpenUnique(Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);

        // Multi-controller: a Service started with --device opens only that controller.
        if (D10Motion.Protocol.Ipc.D10DeviceScope.InstanceId is { } scopedId)
        {
            log($"Device scope: {scopedId}");
            if (scopedId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase))
            {
                return TryOpenSwitchPro(log, scopedId) ?? throw new InvalidOperationException(
                    // Same prefix as the unscoped "nothing connected" case: the runtime waits quietly.
                    "No D10 WinUSB path was published for the selected Switch Pro controller " + scopedId);
            }

            return OpenExact(scopedId, log);
        }
        IReadOnlyList<DevicePathRecord> candidates = DeviceInterfaceEnumerator.EnumerateD10Paths();
        if (candidates.Count == 0)
        {
            WinUsbDevice? switchPro = TryOpenSwitchPro(log);
            if (switchPro is not null)
            {
                return switchPro;
            }

            throw new InvalidOperationException(
                "No D10 WinUSB path was published. Keep exactly one parent " +
                "USB\\VID_045E&PID_028E, USB\\VID_11C0&PID_5506 or USB\\VID_2345&PID_E062&MI_00 node bound to WinUSB.");
        }

        var failures = new List<string>();
        var wirelessFirmwareFailures = new List<string>();
        var openedDevices = new List<WinUsbDevice>();
        bool allFailuresWereNotWinUsb = true;
        IGrouping<string, DevicePathRecord>[] groups = candidates
            .GroupBy(
                x => string.IsNullOrWhiteSpace(x.InstanceId) ? x.DevicePath : x.InstanceId,
                StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (IGrouping<string, DevicePathRecord> group in groups)
        {
            WinUsbDevice? opened = null;
            foreach (DevicePathRecord candidate in group
                         .OrderByDescending(x => x.InterfaceClassGuid == NativeMethods.D10WinUsbInterfaceGuid)
                         .ThenBy(x => x.DevicePath, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    opened = OpenCandidate(candidate, log);
                    break;
                }
                catch (Exception ex)
                {
                    if (ex is not WinUsbInitializationException { ErrorCode: NativeMethods.ERROR_INVALID_PARAMETER })
                    {
                        allFailuresWereNotWinUsb = false;
                    }

                    string failure = $"{candidate.InstanceId} {candidate.InterfaceClassGuid:B}: {ex.Message}";
                    failures.Add(failure);
                    if (ex is D10WirelessFirmwareUnsupportedException)
                    {
                        wirelessFirmwareFailures.Add(failure);
                    }
                }
            }

            if (opened is not null)
            {
                openedDevices.Add(opened);
            }
        }

        if (openedDevices.Count == 0)
        {
            if (failures.Count > 0 && allFailuresWereNotWinUsb)
            {
                throw new D10WinUsbUnavailableException(
                    "D10 is present but its current driver is not an active WinUSB binding.");
            }

            if (groups.Length == 1 && wirelessFirmwareFailures.Count > 0)
            {
                throw new D10WirelessFirmwareUnsupportedException(
                    "The connected D10 2.4G receiver does not expose the required V0.5ae C0/5A + C0/5C capabilities. " +
                    string.Join(" | ", wirelessFirmwareFailures));
            }

            throw new InvalidOperationException(
                "D10 paths were found, but none matched a supported wired or V0.5ae wireless backend. " +
                string.Join(" | ", failures));
        }

        if (openedDevices.Count > 1)
        {
            string instances = string.Join(", ", openedDevices.Select(x => x.Path.InstanceId));
            foreach (WinUsbDevice device in openedDevices)
            {
                device.Dispose();
            }

            throw new InvalidOperationException(
                $"Multiple usable D10 WinUSB devices were found ({instances}). " +
                "Leave only one wired controller or one 2.4G receiver connected.");
        }

        return openedDevices[0];
    }

    internal static WinUsbDevice OpenExact(string instanceId, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ArgumentException("An exact D10 InstanceId is required.", nameof(instanceId));
        }

        ArgumentNullException.ThrowIfNull(log);

        DevicePathRecord[] candidates = DeviceInterfaceEnumerator.EnumerateD10Paths()
            .Where(x => string.Equals(x.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.InterfaceClassGuid == NativeMethods.D10WinUsbInterfaceGuid)
            .ThenBy(x => x.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (candidates.Length == 0)
        {
            throw new D10WinUsbUnavailableException(
                "The requested exact D10 instance does not currently publish a P0U WinUSB path.");
        }

        var failures = new List<string>();
        var wirelessFirmwareFailures = new List<string>();
        bool allFailuresWereNotWinUsb = true;

        foreach (DevicePathRecord candidate in candidates)
        {
            try
            {
                return OpenCandidate(candidate, log);
            }
            catch (Exception ex)
            {
                if (ex is not WinUsbInitializationException { ErrorCode: NativeMethods.ERROR_INVALID_PARAMETER })
                {
                    allFailuresWereNotWinUsb = false;
                }

                string failure = $"{candidate.InstanceId} {candidate.InterfaceClassGuid:B}: {ex.Message}";
                failures.Add(failure);
                if (ex is D10WirelessFirmwareUnsupportedException)
                {
                    wirelessFirmwareFailures.Add(failure);
                }
            }
        }

        if (allFailuresWereNotWinUsb)
        {
            throw new D10WinUsbUnavailableException(
                "The requested exact D10 instance is present but its current driver is not an active WinUSB binding.");
        }

        if (wirelessFirmwareFailures.Count > 0)
        {
            throw new D10WirelessFirmwareUnsupportedException(
                "The requested exact D10 2.4G receiver does not expose the required V0.5ae C0/5A + C0/5C capabilities. " +
                string.Join(" | ", wirelessFirmwareFailures));
        }

        throw new InvalidOperationException(
            "The requested exact D10 WinUSB paths were found, but none matched a supported wired or V0.5ae wireless backend. " +
            string.Join(" | ", failures));
    }

    private static WinUsbDevice OpenCandidate(DevicePathRecord candidate, Action<string> log)
    {
        log($"Trying {candidate.InstanceId} {candidate.InterfaceClassGuid:B} {candidate.DevicePath}");
        SafeFileHandle handle = NativeMethods.CreateFileW(
            candidate.DevicePath,
            NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE | NativeMethods.FILE_SHARE_DELETE,
            IntPtr.Zero,
            NativeMethods.OPEN_EXISTING,
            NativeMethods.FILE_ATTRIBUTE_NORMAL | NativeMethods.FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new InvalidOperationException($"CreateFile {error}: {NativeMethods.ErrorMessage(error)}");
        }

        if (!NativeMethods.WinUsb_Initialize(handle, out IntPtr defaultInterface))
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new WinUsbInitializationException(error);
        }

        var handles = new List<IntPtr> { defaultInterface };
        try
        {
            for (byte associatedIndex = 0; associatedIndex < 16; associatedIndex++)
            {
                if (NativeMethods.WinUsb_GetAssociatedInterface(defaultInterface, associatedIndex, out IntPtr associated))
                {
                    handles.Add(associated);
                    continue;
                }

                int error = Marshal.GetLastWin32Error();
                if (error is NativeMethods.ERROR_NO_MORE_ITEMS or NativeMethods.ERROR_NOT_FOUND)
                {
                    break;
                }

                log(
                    $"WinUsb_GetAssociatedInterface({associatedIndex}) stopped with " +
                    $"{error}: {NativeMethods.ErrorMessage(error)}");
                break;
            }

            var interfaces = new List<InterfaceRecord>();
            foreach (IntPtr interfaceHandle in handles)
            {
                if (!NativeMethods.WinUsb_QueryInterfaceSettings(
                        interfaceHandle,
                        0,
                        out NativeMethods.USB_INTERFACE_DESCRIPTOR descriptor))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException(
                        $"WinUsb_QueryInterfaceSettings failed: {error} " +
                        NativeMethods.ErrorMessage(error));
                }

                var pipes = new List<PipeRecord>();
                for (byte pipeIndex = 0; pipeIndex < descriptor.NumEndpoints; pipeIndex++)
                {
                    if (!NativeMethods.WinUsb_QueryPipe(
                            interfaceHandle,
                            0,
                            pipeIndex,
                            out NativeMethods.WINUSB_PIPE_INFORMATION pipe))
                    {
                        int error = Marshal.GetLastWin32Error();
                        throw new InvalidOperationException(
                            $"WinUsb_QueryPipe failed: {error} " +
                            NativeMethods.ErrorMessage(error));
                    }

                    var record = new PipeRecord(
                        descriptor.InterfaceNumber,
                        descriptor.InterfaceClass,
                        descriptor.InterfaceSubClass,
                        descriptor.InterfaceProtocol,
                        pipe.PipeId,
                        pipe.PipeType,
                        pipe.MaximumPacketSize,
                        pipe.Interval,
                        interfaceHandle);

                    bool supportsTransferPolicies =
                        record.PipeType is UsbdPipeType.Bulk or UsbdPipeType.Interrupt;
                    if (supportsTransferPolicies)
                    {
                        uint timeoutMs = 1000;
                        SetUInt32PipePolicyOrThrow(
                            record,
                            NativeMethods.PIPE_TRANSFER_TIMEOUT,
                            ref timeoutMs);
                    }

                    if (record.IsIn && supportsTransferPolicies)
                    {
                        byte enabled = 1;
                        SetBytePipePolicyOrThrow(
                            record,
                            NativeMethods.AUTO_CLEAR_STALL,
                            ref enabled);
                    }

                    if (supportsTransferPolicies)
                    {
                        byte resetOnResume = 1;
                        SetBytePipePolicyOrThrow(
                            record,
                            NativeMethods.RESET_PIPE_ON_RESUME,
                            ref resetOnResume);
                    }

                    pipes.Add(record);
                }

                interfaces.Add(new InterfaceRecord(
                    descriptor.InterfaceNumber,
                    descriptor.InterfaceClass,
                    descriptor.InterfaceSubClass,
                    descriptor.InterfaceProtocol,
                    interfaceHandle,
                    pipes));
            }

            var device = new WinUsbDevice(
                handle,
                handles,
                defaultInterface,
                candidate,
                interfaces);

            _ = device.GetEp81InputPipe();
            _ = device.GetEp02OutputPipe();

            PipeRecord? ep83 = device.TryGetEp83InputPipe();
            if (ep83 is null &&
                candidate.InstanceId.StartsWith(InputOnlyReceiverPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // 2345:E062 receiver: buttons/sticks/triggers on EP81 and rumble on EP02, no IMU
                // (it stalls C0/5A and C0/5C), so it runs as a wired D10 without a motion source.
                device.Kind = D10DeviceKind.WiredUsb;
                device.IsInputOnly = true;
                log("Backend auto-detected: 2.4G receiver 2345:E062 (EP81 + EP02, no IMU).");
                return device;
            }

            if (ep83 is not null)
            {
                device.Kind = D10DeviceKind.WiredUsb;
                log(
                    $"Backend auto-detected: wired USB. " +
                    $"IF{ep83.InterfaceNumber}/EP{ep83.PipeId:X2} is present.");
                return device;
            }

            byte[] motionProbe;
            byte[] mirrorProbe;
            try
            {
                motionProbe = device.ReadVendorControl(0x5A, D10WirelessParser.MotionLength);
                mirrorProbe = device.ReadVendorControl(0x5C, D10WirelessParser.RfMirrorLength);
            }
            catch (Exception ex)
            {
                // Some 045E:028E receivers (seen: serial 5F4A18B7) stall C0/5A and C0/5C like the
                // 2345:E062 one: run them input-only (EP81 Xbox 360 report + EP02 rumble, no IMU).
                device.Kind = D10DeviceKind.WiredUsb;
                device.IsInputOnly = true;
                log($"Backend auto-detected: 2.4G receiver without IMU (C0/5A stalled: {ex.Message}).");
                return device;
            }

            if (!D10WirelessParser.TryParseMotion(
                    motionProbe,
                    D10SpecialButtons.Neutral,
                    out _,
                    out string? motionError))
            {
                throw new D10WirelessFirmwareUnsupportedException(
                    "C0/5A capability probe failed: " + motionError);
            }

            if (!D10WirelessParser.TryParseRfMirror(
                    mirrorProbe,
                    D10SpecialButtons.Neutral,
                    out _,
                    out _,
                    out string? mirrorError))
            {
                throw new D10WirelessFirmwareUnsupportedException(
                    "C0/5C capability probe failed: " + mirrorError);
            }

            device.Kind = D10DeviceKind.WirelessV05ae;
            log(
                "Backend auto-detected: 2.4G V0.5ae. " +
                "EP81 + EP02 + C0/5A(12) + C0/5C(64) passed.");
            return device;
        }
        catch
        {
            foreach (IntPtr interfaceHandle in handles.AsEnumerable().Reverse())
            {
                _ = NativeMethods.WinUsb_Free(interfaceHandle);
            }

            handle.Dispose();
            throw;
        }
    }

    internal PipeRecord GetEp81InputPipe()
    {
        PipeRecord? pipe = Interfaces
            .SelectMany(x => x.Pipes)
            .FirstOrDefault(x =>
                x.InterfaceNumber == 0 &&
                x.PipeId == 0x81 &&
                x.IsIn);

        return pipe ?? throw new InvalidOperationException(
            "IF0/EP81 was not found on the WinUSB D10 device.");
    }

    internal PipeRecord GetEp02OutputPipe()
    {
        PipeRecord? pipe = Interfaces
            .SelectMany(x => x.Pipes)
            .FirstOrDefault(x =>
                x.InterfaceNumber == 0 &&
                x.PipeId == 0x02 &&
                !x.IsIn);

        return pipe ?? throw new InvalidOperationException(
            "IF0/EP02 output pipe was not found on the WinUSB D10 device.");
    }

    internal PipeRecord GetEp83InputPipe() =>
        TryGetEp83InputPipe() ?? throw new InvalidOperationException(
            "IF2/EP83 was not found on this D10 backend.");

    internal PipeRecord? TryGetEp83InputPipe() =>
        Interfaces
            .SelectMany(x => x.Pipes)
            .FirstOrDefault(x =>
                x.InterfaceNumber == 2 &&
                x.PipeId == 0x83 &&
                x.IsIn);

    internal byte[] ReadVendorControl(byte request, int length)
    {
        if (_proHid is not null)
        {
            throw new InvalidOperationException("Vendor control transfers are not available on the Switch Pro HID backend.");
        }

        if (length <= 0 || length > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        ThrowIfDisposed();
        var setup = new NativeMethods.WINUSB_SETUP_PACKET
        {
            RequestType = 0xC0,
            Request = request,
            Value = 0,
            Index = 0,
            Length = checked((ushort)length)
        };

        byte[] buffer = new byte[length];
        lock (_controlGate)
        {
            ThrowIfDisposed();
            if (!NativeMethods.WinUsb_ControlTransfer(
                    _defaultInterface,
                    setup,
                    buffer,
                    checked((uint)buffer.Length),
                    out uint transferred,
                    IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                throw new WinUsbTransferException($"C0/{request:X2}", error);
            }

            if (transferred != buffer.Length)
            {
                throw new IOException(
                    $"C0/{request:X2} transferred {transferred}/{buffer.Length} bytes.");
            }
        }

        return buffer;
    }

    internal void WriteRumblePacket(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length != 8 ||
            payload[0] != 0x00 ||
            payload[1] != 0x08 ||
            payload[2] != 0x00)
        {
            throw new ArgumentException(
                "Only the validated 8-byte Xbox 360 rumble packet is allowed.",
                nameof(payload));
        }

        if (_proHid is not null)
        {
            ThrowIfDisposed();
            _proHid.SetRumbleFromXbox(payload[3], payload[4]);
            return;
        }

        PipeRecord pipe = GetEp02OutputPipe();
        lock (_writeGate)
        {
            ThrowIfDisposed();
            if (!NativeMethods.WinUsb_WritePipe(
                    pipe.InterfaceHandle,
                    pipe.PipeId,
                    payload,
                    checked((uint)payload.Length),
                    out uint transferred,
                    IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                throw new WinUsbTransferException("WinUsb_WritePipe IF0/EP02", error);
            }

            if (transferred != payload.Length)
            {
                throw new IOException(
                    $"WinUsb_WritePipe IF0/EP02 transferred " +
                    $"{transferred}/{payload.Length} bytes.");
            }
        }
    }

    internal void AbortPipe(PipeRecord pipe)
    {
        if (_proHid is not null)
        {
            _proHid.CancelPendingIo();
            return;
        }

        _ = NativeMethods.WinUsb_AbortPipe(pipe.InterfaceHandle, pipe.PipeId);
        _ = NativeMethods.CancelIoEx(_deviceHandle, IntPtr.Zero);
    }

    internal bool TryResetPipe(PipeRecord pipe, out int errorCode)
    {
        ThrowIfDisposed();
        if (_proHid is not null)
        {
            errorCode = 0;
            return true;
        }

        if (NativeMethods.WinUsb_ResetPipe(pipe.InterfaceHandle, pipe.PipeId))
        {
            errorCode = 0;
            return true;
        }

        errorCode = Marshal.GetLastWin32Error();
        return false;
    }

    internal void CancelAllIo()
    {
        if (_proHid is not null)
        {
            _proHid.CancelPendingIo();
            return;
        }

        _ = NativeMethods.CancelIoEx(_deviceHandle, IntPtr.Zero);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WinUsbDevice));
        }
    }

    private static void SetUInt32PipePolicyOrThrow(PipeRecord pipe, uint policy, ref uint value)
    {
        if (NativeMethods.WinUsb_SetPipePolicyUInt32(
                pipe.InterfaceHandle,
                pipe.PipeId,
                policy,
                sizeof(uint),
                ref value))
        {
            return;
        }

        int error = Marshal.GetLastWin32Error();
        throw new InvalidOperationException(
            $"WinUsb_SetPipePolicy IF{pipe.InterfaceNumber}/EP{pipe.PipeId:X2} " +
            $"Policy={policy} failed: {error} {NativeMethods.ErrorMessage(error)}");
    }

    private static void SetBytePipePolicyOrThrow(PipeRecord pipe, uint policy, ref byte value)
    {
        if (NativeMethods.WinUsb_SetPipePolicyByte(
                pipe.InterfaceHandle,
                pipe.PipeId,
                policy,
                sizeof(byte),
                ref value))
        {
            return;
        }

        int error = Marshal.GetLastWin32Error();
        throw new InvalidOperationException(
            $"WinUsb_SetPipePolicy IF{pipe.InterfaceNumber}/EP{pipe.PipeId:X2} " +
            $"Policy={policy} failed: {error} {NativeMethods.ErrorMessage(error)}");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_proHid is not null)
        {
            _proHid.Dispose();
            return;
        }

        foreach (PipeRecord pipe in Interfaces.SelectMany(x => x.Pipes).Where(x => x.IsIn))
        {
            _ = NativeMethods.WinUsb_AbortPipe(pipe.InterfaceHandle, pipe.PipeId);
        }

        _ = NativeMethods.CancelIoEx(_deviceHandle, IntPtr.Zero);
        foreach (IntPtr interfaceHandle in _interfaceHandles.AsEnumerable().Reverse())
        {
            _ = NativeMethods.WinUsb_Free(interfaceHandle);
        }

        _deviceHandle.Dispose();
    }
}
