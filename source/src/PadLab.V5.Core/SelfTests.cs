// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Text;

namespace PadLab.V5.Core;

public static class CoreSelfTests
{
    public static int Run()
    {
        try
        {
            TestInstanceIdContract();
            TestRawStateReadError();
            TestPhysicalChallenge();
            TestPendingModel();
            TestRecoveryPlanner();
            TestRebootObservation();
            TestAtomicStore();
            return 0;
        }
        catch
        {
            return 90;
        }
    }

    private static void TestInstanceIdContract()
    {
        Require(V5InstanceId.IsTopLevelCandidate(@"USB\VID_045E&PID_028E\ABC123"), "top-level candidate positive");
        Require(!V5InstanceId.IsTopLevelCandidate(@"USB\VID_045E&PID_028E&IG_99\ABC123"), "IG child rejected");
        Require(!V5InstanceId.IsTopLevelCandidate(@"HID\VID_045E&PID_028E\ABC123"), "non-USB candidate rejected");
        Require(!V5InstanceId.IsTopLevelCandidate(@"USB\VID_045E&PID_028E\A\B"), "nested suffix rejected");

        // 11C0:5506 composite D10 revision.
        Require(V5InstanceId.IsTopLevelCandidate(@"USB\VID_11C0&PID_5506\328696C8"), "composite top-level candidate positive");
        Require(!V5InstanceId.IsTopLevelCandidate(@"USB\VID_11C0&PID_5506&MI_00\6&CA134A5&0&0000"), "composite MI child rejected");
        Require(!V5InstanceId.IsTopLevelCandidate(@"USB\VID_11C0&PID_5506&IG_00\X"), "composite IG child rejected");
        Require(!V5InstanceId.IsTopLevelCandidate(@"USB\VID_11C0&PID_5507\X"), "other PID rejected");

        string[] composite = { @"USB\VID_11C0&PID_5506&REV_0110", @"USB\VID_11C0&PID_5506" };
        string[] classic = { @"USB\VID_045E&PID_028E" };
        Require(D10UsbIdentity.HasSupportedHardwareId(composite), "composite hardware ID supported");
        Require(D10UsbIdentity.IsOfficialInfLeaf("usb.inf", composite), "composite official INF is usb.inf");
        Require(!D10UsbIdentity.IsOfficialInfLeaf("xusb22.inf", composite), "composite parent is not official on xusb22");
        Require(!D10UsbIdentity.IsOfficialInfLeaf("usb.inf", classic), "classic official INF is not usb.inf");
        Require(D10UsbIdentity.IsOfficialInfLeaf("xusb22.inf", classic), "classic official INF is xusb22");

        var compositeOfficial = new DeviceCandidate(
            @"USB\VID_11C0&PID_5506\SELFTEST", Guid.Empty, "usbccgp", @"usb.inf", composite, 0, true, false, string.Empty);
        Require(DeviceObserver.ClassifyObservedTarget(compositeOfficial).Mode == RawDeviceMode.OfficialHealthy,
            "composite on usb.inf/usbccgp -> OfficialHealthy");

        // 2345:E062 2.4 GHz receiver: only its MI_00 XInput interface is a candidate.
        Require(V5InstanceId.IsTopLevelCandidate(@"USB\VID_2345&PID_E062&MI_00\7&4C0F226&0&0000"), "receiver MI_00 candidate positive");
        Require(!V5InstanceId.IsTopLevelCandidate(@"USB\VID_2345&PID_E062\5F0120AB"), "receiver composite parent rejected");
        Require(!V5InstanceId.IsTopLevelCandidate(@"USB\VID_2345&PID_E062&MI_01\7&4C0F226&0&0001"), "receiver MI_01 rejected");
        Require(D10UsbIdentity.IsInputOnlyReceiver(@"USB\VID_2345&PID_E062&MI_00\7&4C0F226&0&0000"), "receiver is input-only");
        string[] receiver = { @"USB\VID_2345&PID_E062&REV_0110&MI_00", @"USB\VID_2345&PID_E062&MI_00" };
        Require(D10UsbIdentity.HasSupportedHardwareId(receiver), "receiver hardware ID supported");
        Require(D10UsbIdentity.IsOfficialInfLeaf("xusb22.inf", receiver), "receiver official INF is xusb22");
        var receiverOfficial = new DeviceCandidate(
            @"USB\VID_2345&PID_E062&MI_00\SELFTEST", Guid.Empty, "xusb22", @"xusb22.inf", receiver, 0, true, false, string.Empty);
        Require(DeviceObserver.ClassifyObservedTarget(receiverOfficial).Mode == RawDeviceMode.OfficialHealthy,
            "receiver MI_00 on xusb22 -> OfficialHealthy");
    }

    private static void TestRawStateReadError()
    {
        var candidate = new DeviceCandidate(
            @"USB\VID_045E&PID_028E\SELFTEST",
            Guid.Empty, string.Empty, string.Empty, Array.Empty<string>(), -1, false, false,
            "SPDRP_HARDWAREID read failed: Win32=13.");
        RawDeviceState state = DeviceObserver.ClassifyObservedTarget(candidate);
        Require(state.Mode == RawDeviceMode.ReadError, "critical PnP observation error -> ReadError");
        var missingDriver = candidate with
        {
            HardwareIds = new[] { @"USB\VID_045E&PID_028E" },
            ProblemCode = 28,
            ProblemCodeKnown = true,
            ObservationError = string.Empty
        };
        Require(DeviceObserver.ClassifyObservedTarget(missingDriver).Mode == RawDeviceMode.DriverMissing,
            "Code 28 with known identity and absent driver properties -> DriverMissing");
        Require(DeviceObserver.ClassifyObservedTarget(missingDriver with { ObservationError = "DEVPKEY_Device_Driver read failed: Win32=5." }).Mode == RawDeviceMode.ReadError,
            "Code 28 must not mask a real driver property read error");
        Require(DeviceObserver.ClassifyObservedTarget(missingDriver with { HardwareIds = Array.Empty<string>(), ObservationError = "SPDRP_HARDWAREID read failed." }).Mode == RawDeviceMode.ReadError,
            "Code 28 must not mask a hardware identity read error");
        Require(DeviceObserver.ClassifyObservedTarget(missingDriver with { ProblemCodeKnown = false }).Mode == RawDeviceMode.ReadError,
            "unknown problem code cannot be admitted as DriverMissing");
        Require(DeviceObserver.ClassifyObservedTarget(missingDriver with { HardwareIds = new[] { @"USB\VID_045E&PID_028E&REV_0001" } }).Mode != RawDeviceMode.DriverMissing,
            "Code 28 recovery classification still requires the exact hardware ID");
    }

    private static void TestPhysicalChallenge()
    {
        string a = @"USB\VID_045E&PID_028E\A";
        string b = @"USB\VID_045E&PID_028E\B";
        string c = @"USB\VID_045E&PID_028E\C";
        string d = @"USB\VID_045E&PID_028E\D";
        ChallengeUnplugResult unplug = PhysicalChallenge.ObserveUnplug(new[] { a, b, c }, new[] { a, c });
        Require(unplug.Success && unplug.RemovedInstanceId.Equals(b, StringComparison.OrdinalIgnoreCase), "single unplug");
        ChallengeReplugResult replug = PhysicalChallenge.ObserveReplug(unplug.UnplugSet, unplug.RemovedInstanceId, new[] { a, b, c });
        Require(replug.Success && replug.TargetInstanceId.Equals(b, StringComparison.OrdinalIgnoreCase), "exact removed candidate replug");
        Require(!PhysicalChallenge.ObserveReplug(unplug.UnplugSet, unplug.RemovedInstanceId, new[] { a, c, d }).Success, "different candidate cannot replace removed target");
        Require(!PhysicalChallenge.ObserveUnplug(new[] { a, b }, Array.Empty<string>()).Success, "ambiguous unplug must fail");
        Require(!PhysicalChallenge.ObserveReplug(new[] { a }, b, new[] { a, b, c }).Success, "ambiguous replug must fail");
    }

    private static void TestPendingModel()
    {
        var enter = new PendingOperation(3, @"USB\VID_045E&PID_028E\SELFTEST", PendingIntent.EnterPadLab, null);
        Require(PendingOperationStore.IsValid(enter), "minimal pending valid");
        Require(!PendingOperationStore.IsValid(enter with { TargetInstanceId = @"HID\BAD" }), "invalid pending target rejected");
        Require(PendingOperationStore.IsValid(enter with { RebootRequiredObservedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1) }), "reboot hint remains valid");
    }

    private static void TestRecoveryPlanner()
    {
        PendingOperation enter = Pending(PendingIntent.EnterPadLab);
        PendingOperation restore = Pending(PendingIntent.RestoreOfficial);
        Require(RecoveryPlanner.Plan(enter, State(RawDeviceMode.OfficialHealthy)).Action == RecoveryAction.Complete, "enter official -> close safe final state");
        Require(RecoveryPlanner.Plan(enter, State(RawDeviceMode.SystemInboxWinUsbReady)).Action == RecoveryAction.ProbeExact, "enter ready -> probe");
        Require(RecoveryPlanner.Plan(enter, State(RawDeviceMode.PartialOrOther)).Action == RecoveryAction.ContinueOrRestore, "enter partial -> choice");
        Require(RecoveryPlanner.Plan(restore, State(RawDeviceMode.OfficialHealthy)).Action == RecoveryAction.Complete, "restore official -> complete");
        Require(RecoveryPlanner.Plan(restore, State(RawDeviceMode.ExistingWinUsbProbeEligible)).Action == RecoveryAction.ContinueRestore, "restore WinUSB -> continue restore");
        Require(RecoveryPlanner.Plan(enter, State(RawDeviceMode.ReadError)).Action == RecoveryAction.FailClosed, "read error -> stop");
        Require(RecoveryPlanner.Plan(enter, State(RawDeviceMode.DriverMissing)).Action == RecoveryAction.ContinueRestore, "pending Enter Code 28 -> restore only");
        Require(RecoveryPlanner.Plan(restore, State(RawDeviceMode.DriverMissing)).Action == RecoveryAction.ContinueRestore, "pending Restore Code 28 -> restore");
    }

    private static void TestRebootObservation()
    {
        Require(!RebootObservation.HasRebootedSince(993u, 993u), "same boot");
        Require(RebootObservation.HasRebootedSince(993u, 994u), "new boot");
        Require(!RebootObservation.HasRebootedSince(null, 994u), "legacy pending has no automatic reboot proof");
        Require(!RebootObservation.HasRebootedSince(993u, null), "unavailable current boot ID is not a restart");
    }

    private static void TestAtomicStore()
    {
        string root = Path.Combine(Path.GetTempPath(), "PadLabV5SelfTest", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "pending.json");
            PendingOperation pending = Pending(PendingIntent.EnterPadLab);
            AtomicJsonFile.Write(path, pending);
            LoadResult<PendingOperation> loaded = AtomicJsonFile.TryRead<PendingOperation>(path);
            Require(loaded.Exists && !loaded.IsCorrupt && loaded.Value == pending, "atomic pending roundtrip");
            var rebootPending = pending with { RebootRequiredObservedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1), RebootRequiredBootId = 993u };
            AtomicJsonFile.Write(path, rebootPending);
            Require(AtomicJsonFile.TryRead<PendingOperation>(path).Value == rebootPending, "pending reboot BootId roundtrip");
            // Read the exact previous schema shape: the new field did not exist.
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
            {
                rebootPending.SchemaVersion, rebootPending.TargetInstanceId,
                Intent = rebootPending.Intent.ToString(), rebootPending.RebootRequiredObservedAtUtc
            }));
            var legacy = AtomicJsonFile.TryRead<PendingOperation>(path);
            Require(legacy.Value == (rebootPending with { RebootRequiredBootId = null }), "legacy pending without BootId remains readable");
            File.WriteAllText(path, "{ definitely-not-json", new UTF8Encoding(false));
            Require(AtomicJsonFile.TryRead<PendingOperation>(path).IsCorrupt, "atomic corruption detection");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static PendingOperation Pending(PendingIntent intent) =>
        new(3, @"USB\VID_045E&PID_028E\SELFTEST", intent, null);

    private static RawDeviceState State(RawDeviceMode mode) => new(mode, null, string.Empty, string.Empty);

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Core self-test failed: " + name);
    }
}
