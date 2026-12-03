// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Text.RegularExpressions;

namespace PadLab.V5.Core;

public static class V5InstanceId
{
    private static readonly Regex CandidatePattern = new(
        @"^USB\\VID_(045E&PID_028E|11C0&PID_5506)\\[^\\]+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsTopLevelCandidate(string? instanceId) =>
        !string.IsNullOrWhiteSpace(instanceId) && CandidatePattern.IsMatch(instanceId);
}

/// <summary>
/// USB identities under which a D10 can enumerate.
/// 045E:028E: original D10 revision; the whole device is bound to xusb22 in official mode.
/// 11C0:5506: later D10 revision; a usbccgp composite device (IF0 XInput, IF1 HID, IF2 vendor HID/EP83)
/// whose EP83 report carries buttons/sticks but no IMU data.
/// </summary>
public static class D10UsbIdentity
{
    public const string ClassicHardwareId = "USB\\VID_045E&PID_028E";
    public const string CompositeHardwareId = "USB\\VID_11C0&PID_5506";

    private static readonly Regex XboxOfficialInfPattern = new(
        @"^(xbox_360.*controller.*|xusb22)\.inf$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool HasSupportedHardwareId(IEnumerable<string> hardwareIds) =>
        hardwareIds.Any(x =>
            x.Equals(ClassicHardwareId, StringComparison.OrdinalIgnoreCase) ||
            x.Equals(CompositeHardwareId, StringComparison.OrdinalIgnoreCase));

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
