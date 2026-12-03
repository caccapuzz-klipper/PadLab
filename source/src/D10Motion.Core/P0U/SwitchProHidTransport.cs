// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace D10Motion.Core.P0U;

/// <summary>
/// HID transport for a D10 running in Switch (Nintendo Pro Controller, 057E:2009) mode, over
/// USB or Bluetooth. No driver change is needed: the inbox HID driver is used as-is.
/// </summary>
internal sealed class SwitchProHidTransport : IDisposable
{
    internal const string UsbPathFragment = "vid_057e&pid_2009";
    internal const string BluetoothPathFragment = "vid&0002057e_pid&2009";

    private const int ReadBufferLength = 362;
    private static readonly Guid FallbackHidGuid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private readonly FileStream _stream;
    private readonly int _outputReportLength;
    private readonly object _writeGate = new();
    private readonly Action<string> _log;
    private readonly byte[] _readBuffer;
    private readonly Timer _rumbleRefresh;
    private byte _packetCounter;
    private byte[] _currentRumble = { 0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40 };
    private bool _rumbleActive;
    private Task<int>? _pendingRead;
    private bool _disposed;

    private SwitchProHidTransport(FileStream stream, int outputReportLength, int inputReportLength, string devicePath, bool bluetooth, Action<string> log)
    {
        _stream = stream;
        _outputReportLength = Math.Max(outputReportLength, 49);
        _readBuffer = new byte[Math.Max(inputReportLength, ReadBufferLength)];
        DevicePath = devicePath;
        IsBluetooth = bluetooth;
        InstanceId = InstanceIdFromPath(devicePath);
        _log = log;
        _rumbleRefresh = new Timer(_ => RefreshRumble(), null, Timeout.Infinite, Timeout.Infinite);
    }

    internal string DevicePath { get; }
    internal string InstanceId { get; }
    internal bool IsBluetooth { get; }
    internal SwitchStickCalibration LeftStick { get; private set; } = SwitchStickCalibration.Default;
    internal SwitchStickCalibration RightStick { get; private set; } = SwitchStickCalibration.Default;

    internal static IReadOnlyList<string> EnumeratePaths()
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

    internal static SwitchProHidTransport Open(string path, Action<string> log)
    {
        SafeFileHandle handle = CreateFileW(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException($"Switch Pro HID open failed: {error} {NativeMethods.ErrorMessage(error)}");
        }

        int outputLength = 64;
        int inputLength = 64;
        if (HidD_GetPreparsedData(handle, out IntPtr preparsed))
        {
            try
            {
                if (HidP_GetCaps(preparsed, out HidpCaps caps) == HidpStatusSuccess)
                {
                    outputLength = caps.OutputReportByteLength > 0 ? caps.OutputReportByteLength : outputLength;
                    inputLength = caps.InputReportByteLength > 0 ? caps.InputReportByteLength : inputLength;
                }
            }
            finally
            {
                _ = HidD_FreePreparsedData(preparsed);
            }
        }

        bool bluetooth = path.Contains(BluetoothPathFragment, StringComparison.OrdinalIgnoreCase);
        var stream = new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: true);
        var transport = new SwitchProHidTransport(stream, outputLength, inputLength, path, bluetooth, log);
        try
        {
            transport.Initialize();
            return transport;
        }
        catch
        {
            transport.Dispose();
            throw;
        }
    }

    private void Initialize()
    {
        if (!IsBluetooth)
        {
            // USB: handshake, then keep the link on USB HID (no Bluetooth fallback timeout).
            _ = UsbCommand(0x02, expectReply: true);
            _ = UsbCommand(0x04, expectReply: false);
        }

        bool imu = Subcommand(0x40, new byte[] { 0x01 }, out _);
        bool fullMode = Subcommand(0x03, new byte[] { 0x30 }, out _);
        bool vibration = Subcommand(0x48, new byte[] { 0x01 }, out _);

        if (SpiRead(0x603D, 9, out byte[] leftData))
        {
            SwitchStickCalibration value = SwitchStickCalibration.DecodeLeft(leftData);
            LeftStick = value.IsPlausible ? value : SwitchStickCalibration.Default;
        }

        if (SpiRead(0x6046, 9, out byte[] rightData))
        {
            SwitchStickCalibration value = SwitchStickCalibration.DecodeRight(rightData);
            RightStick = value.IsPlausible ? value : SwitchStickCalibration.Default;
        }

        _log(
            $"Switch Pro HID initialized ({(IsBluetooth ? "Bluetooth" : "USB")}): IMU={(imu ? "ack" : "no-ack")}, " +
            $"fullReport={(fullMode ? "ack" : "no-ack")}, vibration={(vibration ? "ack" : "no-ack")}, " +
            $"leftStick={LeftStick}, rightStick={RightStick}, outputReport={_outputReportLength}.");

        // Full-mode reports must actually arrive; otherwise the device is not usable.
        var stopwatch = Stopwatch.StartNew();
        byte[] buffer = new byte[_readBuffer.Length];
        while (stopwatch.ElapsedMilliseconds < 1500)
        {
            int length = ReadReport(buffer, 300);
            if (length > 0 && buffer[0] == SwitchProReportParser.FullReportId)
            {
                return;
            }
        }

        throw new IOException("Switch Pro controller did not deliver full input reports (0x30) after initialization.");
    }

    /// <summary>Reads one input report. Returns 0 on timeout; throws IOException when the device is gone.</summary>
    internal int ReadReport(byte[] destination, int timeoutMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pendingRead ??= _stream.ReadAsync(_readBuffer, 0, _readBuffer.Length);
        try
        {
            if (!_pendingRead.Wait(timeoutMs))
            {
                return 0;
            }
        }
        catch (AggregateException ex) when (ex.InnerException is not null)
        {
            _pendingRead = null;
            throw ex.InnerException is IOException io ? io : new IOException(ex.InnerException.Message, ex.InnerException);
        }

        int length = _pendingRead.Result;
        _pendingRead = null;
        int copied = Math.Min(length, destination.Length);
        Array.Copy(_readBuffer, destination, copied);
        return copied;
    }

    /// <summary>Accepts the validated 8-byte Xbox 360 rumble packet (00 08 00 large small 00 00 00).</summary>
    internal void SetRumbleFromXbox(byte largeMotor, byte smallMotor)
    {
        byte[] data = new byte[8];
        SwitchProReportParser.EncodeRumbleSide(data.AsSpan(0, 4), largeMotor / 255.0, smallMotor / 255.0);
        SwitchProReportParser.EncodeRumbleSide(data.AsSpan(4, 4), largeMotor / 255.0, smallMotor / 255.0);
        bool active = largeMotor != 0 || smallMotor != 0;
        lock (_writeGate)
        {
            _currentRumble = data;
            _rumbleActive = active;
        }

        WriteRumbleOnly();
        // The Pro Controller stops rumbling unless the state is refreshed periodically.
        _rumbleRefresh.Change(active ? 40 : Timeout.Infinite, active ? 40 : Timeout.Infinite);
    }

    internal void CancelPendingIo()
    {
        try
        {
            _ = CancelIoEx(_stream.SafeFileHandle, IntPtr.Zero);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RefreshRumble()
    {
        try
        {
            bool active;
            lock (_writeGate)
            {
                active = _rumbleActive;
            }

            if (active && !_disposed)
            {
                WriteRumbleOnly();
            }
        }
        catch (Exception ex)
        {
            _log("Switch Pro rumble refresh failed: " + ex.Message);
        }
    }

    private void WriteRumbleOnly()
    {
        lock (_writeGate)
        {
            byte[] report = new byte[_outputReportLength];
            report[0] = 0x10;
            report[1] = NextCounter();
            Array.Copy(_currentRumble, 0, report, 2, 8);
            Write(report);
        }
    }

    private bool UsbCommand(byte command, bool expectReply)
    {
        lock (_writeGate)
        {
            byte[] report = new byte[_outputReportLength];
            report[0] = 0x80;
            report[1] = command;
            Write(report);
        }

        return !expectReply || WaitForReport(r => r[0] == 0x81 && r[1] == command, 1000, out _);
    }

    private bool Subcommand(byte subcommand, byte[] arguments, out byte[] reply)
    {
        lock (_writeGate)
        {
            byte[] report = new byte[_outputReportLength];
            report[0] = 0x01;
            report[1] = NextCounter();
            Array.Copy(_currentRumble, 0, report, 2, 8);
            report[10] = subcommand;
            Array.Copy(arguments, 0, report, 11, arguments.Length);
            Write(report);
        }

        return WaitForReport(r => r[0] == 0x21 && r[14] == subcommand, 1000, out reply);
    }

    private bool SpiRead(uint address, byte size, out byte[] data)
    {
        data = Array.Empty<byte>();
        byte[] args =
        {
            (byte)(address & 0xFF), (byte)((address >> 8) & 0xFF),
            (byte)((address >> 16) & 0xFF), (byte)((address >> 24) & 0xFF), size
        };
        if (!Subcommand(0x10, args, out byte[] reply) || reply.Length < 20 + size)
        {
            return false;
        }

        uint replyAddress = (uint)(reply[15] | (reply[16] << 8) | (reply[17] << 16) | (reply[18] << 24));
        if (replyAddress != address)
        {
            return false;
        }

        data = reply.AsSpan(20, size).ToArray();
        return true;
    }

    private bool WaitForReport(Func<byte[], bool> predicate, int timeoutMs, out byte[] report)
    {
        var stopwatch = Stopwatch.StartNew();
        byte[] buffer = new byte[_readBuffer.Length];
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            int length = ReadReport(buffer, 100);
            if (length >= 20 && predicate(buffer))
            {
                report = buffer.AsSpan(0, length).ToArray();
                return true;
            }
        }

        report = Array.Empty<byte>();
        return false;
    }

    private byte NextCounter()
    {
        byte value = _packetCounter;
        _packetCounter = (byte)((_packetCounter + 1) & 0x0F);
        return value;
    }

    private void Write(byte[] report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_stream.WriteAsync(report, 0, report.Length).Wait(1000))
        {
            throw new IOException("Switch Pro HID write timed out.");
        }
    }

    private static string InstanceIdFromPath(string path)
    {
        // \\?\hid#vid_057e&pid_2009#6&b28e640&0&0000#{guid} -> HID\VID_057E&PID_2009\6&B28E640&0&0000
        string[] parts = path.Split('#');
        return parts.Length >= 3
            ? $"HID\\{parts[1].ToUpperInvariant()}\\{parts[2].ToUpperInvariant()}"
            : path;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _rumbleRefresh.Change(Timeout.Infinite, Timeout.Infinite);
        try
        {
            lock (_writeGate)
            {
                _currentRumble = new byte[] { 0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40 };
                _rumbleActive = false;
            }

            WriteRumbleOnly();
        }
        catch
        {
            // Best effort: the device may already be gone.
        }

        _disposed = true;
        _rumbleRefresh.Dispose();
        CancelPendingIo();
        _stream.Dispose();
    }

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const int HidpStatusSuccess = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        internal int cbSize;
        internal Guid InterfaceClassGuid;
        internal int Flags;
        internal IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        internal ushort Usage;
        internal ushort UsagePage;
        internal ushort InputReportByteLength;
        internal ushort OutputReportByteLength;
        internal ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        internal ushort[] Reserved;
        internal ushort NumberLinkCollectionNodes;
        internal ushort NumberInputButtonCaps;
        internal ushort NumberInputValueCaps;
        internal ushort NumberInputDataIndices;
        internal ushort NumberOutputButtonCaps;
        internal ushort NumberOutputValueCaps;
        internal ushort NumberOutputDataIndices;
        internal ushort NumberFeatureButtonCaps;
        internal ushort NumberFeatureValueCaps;
        internal ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsedData);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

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

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(SafeFileHandle handle, IntPtr overlapped);
}
