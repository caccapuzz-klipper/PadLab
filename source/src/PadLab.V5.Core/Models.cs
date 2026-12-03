// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Text.RegularExpressions;

namespace PadLab.V5.Core;

public static class V5InstanceId
{
    private static readonly Regex CandidatePattern = new(
        @"^USB\\VID_(045E&PID_028E|11C0&PID_5506|2345&PID_E062&MI_00)\\[^\\]+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsTopLevelCandidate(string? instanceId) =>
        !string.IsNullOrWhiteSpace(instanceId) && CandidatePattern.IsMatch(instanceId);
}

/// <summary>
/// USB identities under which a D10 can enumerate.
/// 045E:028E: original D10 revision; the whole device is bound to xusb22 in official mode.
/// 11C0:5506: later D10 revision; a usbccgp composite device (IF0 XInput, IF1 HID, IF2 vendor HID/EP83)
/// whose EP83 report carries buttons/sticks but no IMU data.
/// 2345:E062 MI_00: 2.4 GHz receiver of the 11C0:5506 revision; a usbccgp composite whose interface 0
/// is the Xbox 360 XInput function (xusb22). Only that interface is switched to WinUSB; it carries
/// the standard 20-byte EP81 report and EP02 rumble, but no IMU (C0/5A and C0/5C stall).
/// </summary>
public static class D10UsbIdentity
{
    public const string ClassicHardwareId = "USB\\VID_045E&PID_028E";
    public const string CompositeHardwareId = "USB\\VID_11C0&PID_5506";
    public const string ReceiverInterfaceHardwareId = "USB\\VID_2345&PID_E062&MI_00";

    public static bool IsInputOnlyReceiver(string? instanceId) =>
        instanceId?.StartsWith(ReceiverInterfaceHardwareId + "\\", StringComparison.OrdinalIgnoreCase) == true;

    private static readonly Regex XboxOfficialInfPattern = new(
        @"^(xbox_360.*controller.*|xusb22)\.inf$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool HasSupportedHardwareId(IEnumerable<string> hardwareIds) =>
        hardwareIds.Any(x =>
            x.Equals(ClassicHardwareId, StringComparison.OrdinalIgnoreCase) ||
            x.Equals(CompositeHardwareId, StringComparison.OrdinalIgnoreCase) ||
            x.Equals(ReceiverInterfaceHardwareId, StringComparison.OrdinalIgnoreCase));

    public static bool IsComposite(IEnumerable<string> hardwareIds) =>
        hardwareIds.Any(x => x.Equals(CompositeHardwareId, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the INF is the Windows official driver for this D10 revision.</summary>
    public static bool IsOfficialInfLeaf(string? infLeaf, IEnumerable<string> hardwareIds)
    {
        if (string.IsNullOrWhiteSpace(infLeaf))
        {
            return false;
        }

        return IsComposite(hardwareIds)
            ? infLeaf.Equals("usb.inf", StringComparison.OrdinalIgnoreCase)
            : XboxOfficialInfPattern.IsMatch(infLeaf);
    }
}

public static class V5Constants
{
    public static readonly Guid P0UInterfaceGuid = new("B4A83950-1347-42CE-847E-5543B3718BC8");
    public const string CandidatePrefix = "USB\\VID_045E&PID_028E\\";
    public const string GuiAuthorityMutexName = @"Global\PadLab.V5.Standalone.GuiAuthority.R2";
}

public enum RawDeviceMode
{
    Absent,
    OfficialHealthy,
    SystemInboxWinUsbReady,
    ExistingWinUsbProbeEligible,
    PartialOrOther,
    ReadError,
    DriverMissing
}

public enum CompatibilityStatus
{
    CompatibleWired,
    CompatibleReceiver,
    ProtocolMismatch,
    Unproven
}

public enum PendingIntent
{
    EnterPadLab,
    RestoreOfficial
}

public enum WorkerOperation
{
    EnterPadLab,
    RestoreOfficial
}

public enum WorkerExitCode
{
    Success = 0,
    SuccessNeedReboot = 10,
    TargetUnavailable = 20,
    StateNotAdmitted = 30,
    MutationFailed = 40,
    MutationFailedNeedReboot = 41,
    InvalidArguments = 50,
    NotElevated = 60
}

public sealed record DeviceCandidate(
    string InstanceId,
    Guid ClassGuid,
    string Service,
    string DriverInfPath,
    IReadOnlyList<string> HardwareIds,
    int ProblemCode,
    bool ProblemCodeKnown,
    bool HasP0UInterface,
    string ObservationError);

public sealed record RawDeviceState(
    RawDeviceMode Mode,
    DeviceCandidate? Device,
    string Evidence,
    string Error);

public sealed record CompatibilityResult(
    CompatibilityStatus Status,
    string InstanceId,
    string ConnectionKind,
    string Evidence,
    string Error)
{
    public bool IsPositive => Status is CompatibilityStatus.CompatibleWired or CompatibilityStatus.CompatibleReceiver;
}

public sealed record PendingOperation(
    int SchemaVersion,
    string TargetInstanceId,
    PendingIntent Intent,
    DateTimeOffset? RebootRequiredObservedAtUtc,
    uint? RebootRequiredBootId = null);

public sealed record VerifiedDeviceStoreDocument(
    int SchemaVersion,
    List<string> VerifiedInstanceIds);

public sealed record LoadResult<T>(bool Exists, bool IsCorrupt, T? Value, string Error);

public sealed record MutationExecutionResult(
    WorkerExitCode ExitCode,
    bool NeedReboot,
    string Message);
