// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PadLab.V5.Core;

internal sealed record P0UInterfaceRecord(string DevicePath, string InstanceId);
internal sealed record P0UOpenCheck(bool Success, string DevicePath, string Error);

internal static class P0UInterfaceEnumerator
{
    private static readonly IntPtr InvalidHandleValue = new(-1);
    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const int ErrorNoMoreItems = 259;
    private const int ErrorInsufficientBuffer = 122;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        internal int cbSize;
        internal Guid ClassGuid;
        internal uint DevInst;
        internal IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        internal int cbSize;
        internal Guid InterfaceClassGuid;
        internal int Flags;
        internal UIntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        ref SpDevinfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceIdW(
        IntPtr deviceInfoSet,
        ref SpDevinfoData deviceInfoData,
        StringBuilder deviceInstanceId,
        int deviceInstanceIdSize,
        out int requiredSize);

    [DllImport("setupapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    internal static IReadOnlyList<P0UInterfaceRecord> Enumerate()
    {
        Guid guid = V5Constants.P0UInterfaceGuid;
        IntPtr set = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == InvalidHandleValue)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetClassDevs(P0U) failed.");
        }

        var result = new List<P0UInterfaceRecord>();
        try
        {
            for (uint index = 0; ; index++)
            {
                var interfaceData = new SpDeviceInterfaceData
                {
                    cbSize = Marshal.SizeOf<SpDeviceInterfaceData>()
                };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref interfaceData))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ErrorNoMoreItems)
                    {
                        break;
                    }

                    throw new Win32Exception(error, $"SetupDiEnumDeviceInterfaces failed at index {index}.");
                }

                var devInfo = new SpDevinfoData { cbSize = Marshal.SizeOf<SpDevinfoData>() };
                bool sizeResult = SetupDiGetDeviceInterfaceDetailW(
                    set,
                    ref interfaceData,
                    IntPtr.Zero,
                    0,
                    out uint required,
                    ref devInfo);
                if (!sizeResult)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != ErrorInsufficientBuffer)
                    {
                        throw new Win32Exception(error, "SetupDiGetDeviceInterfaceDetail(size) failed.");
                    }
                }

                if (required == 0)
                {
                    throw new InvalidOperationException("SetupDiGetDeviceInterfaceDetail returned zero required size.");
                }

                IntPtr detail = Marshal.AllocHGlobal(checked((int)required));
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(
                            set,
                            ref interfaceData,
                            detail,
                            required,
                            out _,
                            ref devInfo))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetDeviceInterfaceDetail failed.");
                    }

                    string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4)) ?? string.Empty;
                    var id = new StringBuilder(2048);
                    if (!SetupDiGetDeviceInstanceIdW(set, ref devInfo, id, id.Capacity, out _))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetDeviceInstanceId(P0U) failed.");
                    }

                    if (!string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(id.ToString()))
                    {
                        result.Add(new P0UInterfaceRecord(path, id.ToString()));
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

    internal static P0UOpenCheck TryOpenExact(string instanceId)
    {
        P0UInterfaceRecord[] matches = Enumerate()
            .Where(x => x.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length != 1)
        {
            return new P0UOpenCheck(false, string.Empty, $"Expected exactly one P0U path, actual={matches.Length}.");
        }

        try
        {
            using WinUsbExactDevice _ = WinUsbExactDevice.OpenPath(matches[0]);
            return new P0UOpenCheck(true, matches[0].DevicePath, string.Empty);
        }
        catch (Exception ex)
        {
            return new P0UOpenCheck(false, matches[0].DevicePath, ex.Message);
        }
    }
}

internal enum UsbdPipeType
{
    Control,
    Isochronous,
    Bulk,
    Interrupt
}

internal sealed record PipeRecord(
    byte InterfaceNumber,
    byte PipeId,
    UsbdPipeType PipeType,
    ushort MaximumPacketSize,
    IntPtr InterfaceHandle)
{
    internal bool IsIn => (PipeId & 0x80) != 0;
}

internal sealed class WinUsbExactDevice : IDisposable
{
    private readonly SafeFileHandle _deviceHandle;
    private readonly List<IntPtr> _interfaceHandles;
    private readonly IntPtr _defaultInterface;
    private bool _disposed;

    private WinUsbExactDevice(
        SafeFileHandle deviceHandle,
        List<IntPtr> interfaceHandles,
        IntPtr defaultInterface,
        P0UInterfaceRecord path,
        IReadOnlyList<PipeRecord> pipes)
    {
        _deviceHandle = deviceHandle;
        _interfaceHandles = interfaceHandles;
        _defaultInterface = defaultInterface;
        Path = path;
        Pipes = pipes;
    }

    internal P0UInterfaceRecord Path { get; }
    internal IReadOnlyList<PipeRecord> Pipes { get; }

    internal static WinUsbExactDevice OpenExact(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        P0UInterfaceRecord[] matches = P0UInterfaceEnumerator.Enumerate()
            .Where(x => x.InstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (matches.Length != 1)
        {
            throw new InvalidOperationException($"Expected exactly one P0U interface for exact target, actual={matches.Length}.");
        }

        return OpenPath(matches[0]);
    }

    internal static WinUsbExactDevice OpenPath(P0UInterfaceRecord path)
    {
        SafeFileHandle handle = NativeMethods.CreateFileW(
            path.DevicePath,
            NativeMethods.GenericRead | NativeMethods.GenericWrite,
            NativeMethods.FileShareRead | NativeMethods.FileShareWrite | NativeMethods.FileShareDelete,
            IntPtr.Zero,
            NativeMethods.OpenExisting,
            NativeMethods.FileAttributeNormal | NativeMethods.FileFlagOverlapped,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "CreateFile(P0U) failed.");
        }

        if (!NativeMethods.WinUsb_Initialize(handle, out IntPtr defaultInterface))
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "WinUsb_Initialize failed.");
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
                if (error is NativeMethods.ErrorNoMoreItems or NativeMethods.ErrorNotFound)
                {
                    break;
                }

                break;
            }

            var pipes = new List<PipeRecord>();
            foreach (IntPtr interfaceHandle in handles)
            {
                if (!NativeMethods.WinUsb_QueryInterfaceSettings(interfaceHandle, 0, out NativeMethods.UsbInterfaceDescriptor descriptor))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "WinUsb_QueryInterfaceSettings failed.");
                }

                for (byte pipeIndex = 0; pipeIndex < descriptor.NumEndpoints; pipeIndex++)
                {
                    if (!NativeMethods.WinUsb_QueryPipe(interfaceHandle, 0, pipeIndex, out NativeMethods.WinUsbPipeInformation pipe))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "WinUsb_QueryPipe failed.");
                    }

                    var record = new PipeRecord(
                        descriptor.InterfaceNumber,
                        pipe.PipeId,
                        pipe.PipeType,
                        pipe.MaximumPacketSize,
                        interfaceHandle);

                    if (record.PipeType is UsbdPipeType.Bulk or UsbdPipeType.Interrupt)
                    {
                        uint timeoutMs = 1000;
                        if (!NativeMethods.WinUsb_SetPipePolicyUInt32(
                                record.InterfaceHandle,
                                record.PipeId,
                                NativeMethods.PipeTransferTimeout,
                                sizeof(uint),
                                ref timeoutMs))
                        {
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "WinUsb_SetPipePolicy(timeout) failed.");
                        }

                        if (record.IsIn)
                        {
                            byte enabled = 1;
                            _ = NativeMethods.WinUsb_SetPipePolicyByte(
                                record.InterfaceHandle,
                                record.PipeId,
                                NativeMethods.AutoClearStall,
                                sizeof(byte),
                                ref enabled);
                        }
                    }

                    pipes.Add(record);
                }
            }

            return new WinUsbExactDevice(handle, handles, defaultInterface, path, pipes);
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

    internal PipeRecord? FindPipe(byte interfaceNumber, byte pipeId, bool isIn) =>
        Pipes.FirstOrDefault(x => x.InterfaceNumber == interfaceNumber && x.PipeId == pipeId && x.IsIn == isIn);

    internal bool TryReadPipe(PipeRecord pipe, byte[] buffer, out uint transferred, out string error)
    {
        ThrowIfDisposed();
        if (NativeMethods.WinUsb_ReadPipe(
                pipe.InterfaceHandle,
                pipe.PipeId,
                buffer,
                checked((uint)buffer.Length),
                out transferred,
                IntPtr.Zero))
        {
            error = string.Empty;
            return true;
        }

        int code = Marshal.GetLastWin32Error();
        error = $"WinUsb_ReadPipe failed: {code} {new Win32Exception(code).Message}";
        return false;
    }

    internal byte[] ControlRead(byte request, int length)
    {
        ThrowIfDisposed();
        var setup = new NativeMethods.WinUsbSetupPacket
        {
            RequestType = 0xC0,
            Request = request,
            Value = 0,
            Index = 0,
            Length = checked((ushort)length)
        };
        byte[] buffer = new byte[length];
        if (!NativeMethods.WinUsb_ControlTransfer(
                _defaultInterface,
                setup,
                buffer,
                checked((uint)buffer.Length),
                out uint transferred,
                IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"C0/{request:X2} failed.");
        }

        if (transferred != buffer.Length)
        {
            throw new IOException($"C0/{request:X2} transferred {transferred}/{buffer.Length} bytes.");
        }

        return buffer;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WinUsbExactDevice));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ = NativeMethods.CancelIoEx(_deviceHandle, IntPtr.Zero);
        foreach (IntPtr interfaceHandle in _interfaceHandles.AsEnumerable().Reverse())
        {
            _ = NativeMethods.WinUsb_Free(interfaceHandle);
        }

        _deviceHandle.Dispose();
    }

    private static class NativeMethods
    {
        internal const uint GenericRead = 0x80000000;
        internal const uint GenericWrite = 0x40000000;
        internal const uint FileShareRead = 0x00000001;
        internal const uint FileShareWrite = 0x00000002;
        internal const uint FileShareDelete = 0x00000004;
        internal const uint OpenExisting = 3;
        internal const uint FileAttributeNormal = 0x00000080;
        internal const uint FileFlagOverlapped = 0x40000000;
        internal const int ErrorNoMoreItems = 259;
        internal const int ErrorNotFound = 1168;
        internal const uint PipeTransferTimeout = 3;
        internal const uint AutoClearStall = 2;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        internal struct UsbInterfaceDescriptor
        {
            internal byte Length;
            internal byte DescriptorType;
            internal byte InterfaceNumber;
            internal byte AlternateSetting;
            internal byte NumEndpoints;
            internal byte InterfaceClass;
            internal byte InterfaceSubClass;
            internal byte InterfaceProtocol;
            internal byte Interface;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct WinUsbPipeInformation
        {
            internal UsbdPipeType PipeType;
            internal byte PipeId;
            internal ushort MaximumPacketSize;
            internal byte Interval;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        internal struct WinUsbSetupPacket
        {
            internal byte RequestType;
            internal byte Request;
            internal ushort Value;
            internal ushort Index;
            internal ushort Length;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFileW(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CancelIoEx(SafeFileHandle handle, IntPtr overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_Free(IntPtr interfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_GetAssociatedInterface(
            IntPtr interfaceHandle,
            byte associatedInterfaceIndex,
            out IntPtr associatedInterfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_QueryInterfaceSettings(
            IntPtr interfaceHandle,
            byte alternateInterfaceNumber,
            out UsbInterfaceDescriptor descriptor);

        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_QueryPipe(
            IntPtr interfaceHandle,
            byte alternateInterfaceNumber,
            byte pipeIndex,
            out WinUsbPipeInformation pipeInformation);

        [DllImport("winusb.dll", EntryPoint = "WinUsb_SetPipePolicy", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_SetPipePolicyUInt32(
            IntPtr interfaceHandle,
            byte pipeId,
            uint policyType,
            uint valueLength,
            ref uint value);

        [DllImport("winusb.dll", EntryPoint = "WinUsb_SetPipePolicy", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_SetPipePolicyByte(
            IntPtr interfaceHandle,
            byte pipeId,
            uint policyType,
            uint valueLength,
            ref byte value);

        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_ReadPipe(
            IntPtr interfaceHandle,
            byte pipeId,
            [Out] byte[] buffer,
            uint bufferLength,
            out uint lengthTransferred,
            IntPtr overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WinUsb_ControlTransfer(
            IntPtr interfaceHandle,
            WinUsbSetupPacket setupPacket,
            [Out] byte[] buffer,
            uint bufferLength,
            out uint lengthTransferred,
            IntPtr overlapped);
    }
}
