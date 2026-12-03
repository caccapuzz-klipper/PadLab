// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Core.P0U;

internal sealed record DevicePathRecord(Guid InterfaceClassGuid, string DevicePath, string InstanceId);

internal enum D10DeviceKind
{
    WiredUsb,
    WirelessV05ae
}

internal sealed record PipeRecord(
    int InterfaceNumber,
    byte InterfaceClass,
    byte InterfaceSubClass,
    byte InterfaceProtocol,
    byte PipeId,
    UsbdPipeType PipeType,
    ushort MaximumPacketSize,
    byte Interval,
    IntPtr InterfaceHandle)
{
    internal bool IsIn => (PipeId & 0x80) != 0;
}

internal sealed record InterfaceRecord(
    int InterfaceNumber,
    byte InterfaceClass,
    byte InterfaceSubClass,
    byte InterfaceProtocol,
    IntPtr Handle,
    IReadOnlyList<PipeRecord> Pipes);

internal readonly record struct D10GamepadState(
    ushort Buttons,
    byte LeftTrigger,
    byte RightTrigger,
    short LeftThumbX,
    short LeftThumbY,
    short RightThumbX,
    short RightThumbY)
{
    internal static D10GamepadState Neutral => default;

    internal D10GamepadState WithLeftThumbX(short value) => this with { LeftThumbX = value };

    internal D10GamepadState WithTilt(D10Motion.Protocol.Contracts.MotionProfile profile, short horizontal, short vertical) =>
        WithMotionStick(profile.TiltRightStick, profile.TiltHorizontalEnabled, profile.TiltVerticalEnabled, profile.TiltKeepMappedStick, horizontal, vertical);

    internal D10GamepadState WithGyroStick(D10Motion.Protocol.Contracts.MotionProfile profile, double horizontal, double vertical)
    {
        if (profile.GyroStickRightStick)
        {
            var (x, y) = D10Motion.Protocol.Contracts.GyroStickResponseMapping.Compose(profile, RightThumbX, RightThumbY, horizontal, vertical);
            return this with { RightThumbX = x, RightThumbY = y };
        }
        var (lx, ly) = D10Motion.Protocol.Contracts.GyroStickResponseMapping.Compose(profile, LeftThumbX, LeftThumbY, horizontal, vertical);
        return this with { LeftThumbX = lx, LeftThumbY = ly };
    }

    private D10GamepadState WithMotionStick(bool right, bool horizontalEnabled, bool verticalEnabled, bool keep, short horizontal, short vertical) =>
        right
            ? this with { RightThumbX = horizontalEnabled ? ComposeTilt(RightThumbX, horizontal, keep) : RightThumbX,
                          RightThumbY = verticalEnabled ? ComposeTilt(RightThumbY, vertical, keep) : RightThumbY }
            : this with { LeftThumbX = horizontalEnabled ? ComposeTilt(LeftThumbX, horizontal, keep) : LeftThumbX,
                          LeftThumbY = verticalEnabled ? ComposeTilt(LeftThumbY, vertical, keep) : LeftThumbY };

    private static short ComposeTilt(short mapped, short motion, bool keep) =>
        keep ? (short)Math.Clamp((int)mapped + motion, short.MinValue, short.MaxValue) : motion;

    internal D10GamepadState MaskPhysicalSticks(int mask) => this with
    {
        LeftThumbX = (mask & 1) != 0 ? (short)0 : LeftThumbX,
        LeftThumbY = (mask & 1) != 0 ? (short)0 : LeftThumbY,
        RightThumbX = (mask & 2) != 0 ? (short)0 : RightThumbX,
        RightThumbY = (mask & 2) != 0 ? (short)0 : RightThumbY
    };

    internal string CompactText =>
        $"Buttons=0x{Buttons:X4} LT={LeftTrigger,3} RT={RightTrigger,3} " +
        $"LX={LeftThumbX,6} LY={LeftThumbY,6} RX={RightThumbX,6} RY={RightThumbY,6}";
}

internal readonly record struct MotionAxes(
    short Ax,
    short Ay,
    short Az,
    short Gx,
    short Gy,
    short Gz,
    D10SpecialButtons Buttons);

internal readonly record struct D10SpecialButtons(
    bool M,
    bool M1,
    bool M2,
    bool Up,
    bool Down,
    bool Left,
    bool Right)
{
    internal static D10SpecialButtons Neutral => default;

    internal D10SpecialButtons WithDirections(ushort xinputButtons) => this with
    {
        Up = (xinputButtons & 0x0001) != 0,
        Down = (xinputButtons & 0x0002) != 0,
        Left = (xinputButtons & 0x0004) != 0,
        Right = (xinputButtons & 0x0008) != 0
    };
}

internal readonly record struct AccelObservation(
    double AngleDegrees,
    double MagnitudeG,
    double AxG,
    double AyG,
    double AzG);

internal readonly record struct AccelDiagnosticObservation(
    AccelObservation Current,
    double PlanarAxAzAngleDegrees,
    double PitchAngleDegrees);

internal readonly record struct MotionSnapshot(
    long Sequence,
    long QpcTicks,
    MotionAxes Axes,
    long TimingGeneration,
    long MotionInputGeneration);

internal sealed record OutputChangeRecord(
    long Sequence,
    long QpcTicks,
    double ElapsedMilliseconds,
    D10GamepadState PhysicalState,
    D10GamepadState OutputState,
    bool MotionOverrideEnabled,
    short MotionTargetLx,
    short MotionTargetLy,
    short MotionTargetRx,
    short MotionTargetRy,
    double ProcessingMicroseconds)
{
    internal int AngleBindingMask { get; init; }
}

internal sealed record MotionSourceRecord(
    long Sequence,
    long SourceQpcTicks,
    double ElapsedMilliseconds,
    double SourceIntervalMicroseconds,
    long TimingGeneration,
    MotionAxes Axes);

internal sealed record MotionRecord(
    long Sequence,
    long SourceSequence,
    long SourceSequenceGap,
    long OverwrittenSourceSamples,
    long TimingGeneration,
    long SourceQpcTicks,
    long ConsumerQpcTicks,
    double ElapsedMilliseconds,
    double SourceAgeMicroseconds,
    double ConsumerIntervalMicroseconds,
    MotionAxes Axes,
    SteeringSample Sample)
{
    internal MouseMotionResult? Mouse { get; init; }
    internal double? AngleH { get; init; }
    internal double? AngleV { get; init; }
    internal bool? MotionOutputPermitted { get; init; }
    internal int ActivationInputValue { get; init; } = -1;
    internal int SecondaryActivationInputValue { get; init; } = -1;
}


internal sealed record WirelessSlotRecord(
    long Sequence,
    long SlotIndex,
    long ScheduledQpc,
    long RequestStartQpc,
    long RequestCompleteQpc,
    WirelessRequestType RequestType,
    int SkippedSlotsBeforeRequest,
    long ConfigurationGeneration,
    int MotionTargetHz,
    int SpecialTargetHz);

internal sealed record RuntimeErrorRecord(
    DateTimeOffset Timestamp,
    long QpcTicks,
    int ErrorCode,
    string Message);

internal sealed record DiagnosticCaptureResult(
    string ZipPath,
    int OutputRecords,
    int MotionSourceRecords,
    int MotionRecords,
    int RumbleRecords,
    int ErrorRecords,
    int WirelessSlotRecords,
    double BufferedSeconds);

internal enum UsbdPipeType
{
    Control = 0,
    Isochronous = 1,
    Bulk = 2,
    Interrupt = 3
}

internal readonly record struct RumbleFeedbackState(
    byte LargeMotor,
    byte SmallMotor,
    byte LedNumber,
    long QpcTicks);

internal sealed record RumbleTransferRecord(
    long Sequence,
    long QpcTicks,
    double ElapsedMilliseconds,
    string Source,
    byte RequestedLargeMotor,
    byte RequestedSmallMotor,
    byte WrittenLargeMotor,
    byte WrittenSmallMotor,
    bool Success,
    int ErrorCode,
    string PacketHex,
    string Message);

internal sealed class WinUsbTransferException : IOException
{
    internal WinUsbTransferException(string operation, int errorCode)
        : base($"{operation} failed: {errorCode} {NativeMethods.ErrorMessage(errorCode)}")
    {
        ErrorCode = errorCode;
    }

    internal int ErrorCode { get; }
}


internal sealed class WinUsbInitializationException : IOException
{
    internal WinUsbInitializationException(int errorCode)
        : base($"WinUsb_Initialize {errorCode}: {NativeMethods.ErrorMessage(errorCode)}")
    {
        ErrorCode = errorCode;
    }

    internal int ErrorCode { get; }
}

internal sealed class D10WinUsbUnavailableException : IOException
{
    internal D10WinUsbUnavailableException(string message) : base(message) { }
}
