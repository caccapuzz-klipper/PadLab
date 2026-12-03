// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using PadLab.V5.Core;

namespace D10MotionControl.Infrastructure;

public enum EmergencyConnectionKind
{
    None,
    Wired,
    Receiver24G,
    Ambiguous,
    Unknown
}

public enum EmergencyHealthState
{
    Neutral,
    Healthy,
    Faulted
}

public enum EmergencyDiagnosticPresentationKind
{
    NoDevice,
    DeviceSetupRequired,
    Ambiguous,
    UnknownHealth,
    DeviceProblem,
    P0UHealthy,
    P0UFaulted,
    OfficialHealthy,
    UnsupportedDriver,
    DetectionFailed
}

public sealed record EmergencyRuntimeObservation(
    bool ServiceConnected,
    bool DriverOpen,
    string? OpenedDeviceInstanceId,
    bool IsWirelessConnection);

public sealed record EmergencyDiagnosticResult(
    EmergencyConnectionKind ConnectionKind,
    EmergencyHealthState HealthState,
    string ConnectionText,
    string DriverText,
    string DeviceStatusText,
    string DetailText,
    string InstanceId,
    int DeviceCount,
    bool HasD10TestFilter,
    int ProblemCode,
    string Error)
{
    public EmergencyDiagnosticPresentationKind PresentationKind { get; init; } = EmergencyDiagnosticPresentationKind.DetectionFailed;
    public int ChildrenCount { get; init; }
    public string Service { get; init; } = string.Empty;

    private bool CanRecoverExactTarget =>
        HealthState == EmergencyHealthState.Faulted &&
        ProblemCode >= 0 &&
        !string.IsNullOrWhiteSpace(InstanceId);

    public bool CanRecover24G =>
        CanRecoverExactTarget && ConnectionKind == EmergencyConnectionKind.Receiver24G;

    public bool CanRecoverWired =>
        CanRecoverExactTarget && ConnectionKind == EmergencyConnectionKind.Wired;
}

public sealed class EmergencyToolboxLauncher
{
    public Task<EmergencyDiagnosticResult> DetectAsync(
        EmergencyRuntimeObservation runtime,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Detect(runtime), cancellationToken);

    private static EmergencyDiagnosticResult Detect(EmergencyRuntimeObservation runtime)
    {
        try
        {
            IReadOnlyList<DeviceCandidate> candidates = DeviceObserver.EnumerateCandidates();
            if (candidates.Count == 0)
            {
                return new EmergencyDiagnosticResult(
                    EmergencyConnectionKind.None,
                    EmergencyHealthState.Neutral,
                    "未检测到 D10",
                    "—",
                    "请连接有线或 2.4G 接收器后重新检测",
                    "当前没有可检查的顶层 D10 设备。",
                    string.Empty,
                    0,
                    false,
                    0,
                    string.Empty)
                { PresentationKind = EmergencyDiagnosticPresentationKind.NoDevice };
            }

            LoadResult<VerifiedDeviceStoreDocument> verified = VerifiedDeviceStore.Load();
            HashSet<string> verifiedIds = verified.IsCorrupt
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : (verified.Value?.VerifiedInstanceIds ?? new List<string>())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            DeviceCandidate[] presentVerified = candidates
                .Where(x => verifiedIds.Contains(x.InstanceId))
                .ToArray();

            if (presentVerified.Length == 0)
            {
                return new EmergencyDiagnosticResult(
                    EmergencyConnectionKind.None,
                    EmergencyHealthState.Neutral,
                    "待确认设备",
                    "—",
                    "需要先完成设备确认",
                    "检测到候选设备，但当前没有已验证的 exact target。请先通过设备模式设置完成首次确认。",
                    string.Empty,
                    candidates.Count,
                    false,
                    0,
                    string.Empty)
                { PresentationKind = EmergencyDiagnosticPresentationKind.DeviceSetupRequired };
            }

            if (presentVerified.Length != 1)
            {
                return new EmergencyDiagnosticResult(
                    EmergencyConnectionKind.Ambiguous,
                    EmergencyHealthState.Faulted,
                    "同时连接了多个 D10 路径",
                    "无法安全判定",
                    "恢复按钮已锁定",
                    $"同时检测到 {presentVerified.Length} 个已验证 D10。请只保留要处理的设备后重新检测。",
                    string.Empty,
                    presentVerified.Length,
                    false,
                    0,
                    string.Empty)
                { PresentationKind = EmergencyDiagnosticPresentationKind.Ambiguous };
            }

            DeviceCandidate candidate = presentVerified[0];
            V5PassiveDriverBinding binding = V5DeviceSetupRoute.ClassifyPassiveBinding(candidate, out string passiveError);
            string? openedDeviceInstanceId = runtime.OpenedDeviceInstanceId;
            bool runtimeOwnsTarget =
                runtime.ServiceConnected &&
                runtime.DriverOpen &&
                !string.IsNullOrWhiteSpace(openedDeviceInstanceId) &&
                openedDeviceInstanceId.Equals(candidate.InstanceId, StringComparison.OrdinalIgnoreCase);
            EmergencyConnectionKind runtimeConnection = runtimeOwnsTarget
                ? runtime.IsWirelessConnection
                    ? EmergencyConnectionKind.Receiver24G
                    : EmergencyConnectionKind.Wired
                : EmergencyConnectionKind.Unknown;
            string driver = BuildDriverText(candidate);

            if (binding == V5PassiveDriverBinding.ReadError)
            {
                return new EmergencyDiagnosticResult(
                    EmergencyConnectionKind.Unknown,
                    EmergencyHealthState.Faulted,
                    ConnectionText(EmergencyConnectionKind.Unknown),
                    driver,
                    "无法读取设备健康状态",
                    passiveError,
                    candidate.InstanceId,
                    1,
                    false,
                    candidate.ProblemCode,
                    passiveError)
                {
                    PresentationKind = EmergencyDiagnosticPresentationKind.UnknownHealth,
                    Service = candidate.Service
                };
            }

            if (binding == V5PassiveDriverBinding.OfficialHealthy)
            {
                return new EmergencyDiagnosticResult(
                    EmergencyConnectionKind.Unknown,
                    EmergencyHealthState.Healthy,
                    ConnectionText(EmergencyConnectionKind.Unknown),
                    driver,
                    "Windows 官方驱动运行正常",
                    "设备当前处于健康的 Windows 官方模式，无需恢复；正常模式切换请使用设备模式设置。",
                    candidate.InstanceId,
                    1,
                    false,
                    candidate.ProblemCode,
                    string.Empty)
                {
                    PresentationKind = EmergencyDiagnosticPresentationKind.OfficialHealthy,
                    Service = candidate.Service
                };
            }

            if (binding == V5PassiveDriverBinding.SystemInboxWinUsb)
            {
                if (runtimeOwnsTarget)
                {
                    return new EmergencyDiagnosticResult(
                        runtimeConnection,
                        EmergencyHealthState.Healthy,
                        ConnectionText(runtimeConnection),
                        driver,
                        "P0U 用户态接管正常",
                        "当前设备处于健康的 PadLab 模式，无需恢复；正常模式切换请使用设备模式设置。",
                        candidate.InstanceId,
                        1,
                        false,
                        candidate.ProblemCode,
                        string.Empty)
                    {
                        PresentationKind = EmergencyDiagnosticPresentationKind.P0UHealthy,
                        Service = candidate.Service
                    };
                }

                EmergencyConnectionKind faultConnection = ReadConnectionKindForFaultDiagnosis(candidate, runtime);
                return new EmergencyDiagnosticResult(
                    faultConnection,
                    EmergencyHealthState.Faulted,
                    ConnectionText(faultConnection),
                    driver,
                    "PadLab 模式已就绪，但当前 Runtime 未接管",
                    "设备驱动与 P0U 绑定正常，但当前 Runtime 未接管。确认故障后，仅使用当前对应连接方式的强制恢复；正常模式切换请使用设备模式设置。",
                    candidate.InstanceId,
                    1,
                    false,
                    candidate.ProblemCode,
                    string.Empty)
                {
                    PresentationKind = EmergencyDiagnosticPresentationKind.P0UFaulted,
                    Service = candidate.Service
                };
            }

            EmergencyConnectionKind connection = ReadConnectionKindForFaultDiagnosis(candidate, runtime);
            string evidence = BuildPassiveEvidence(candidate);
            return new EmergencyDiagnosticResult(
                connection,
                EmergencyHealthState.Faulted,
                ConnectionText(connection),
                driver,
                candidate.ProblemCodeKnown && candidate.ProblemCode != 0
                    ? $"设备错误代码：{candidate.ProblemCode}"
                    : "设备模式未完整收口",
                evidence,
                candidate.InstanceId,
                1,
                false,
                candidate.ProblemCode,
                passiveError)
            {
                PresentationKind = candidate.ProblemCodeKnown && candidate.ProblemCode != 0
                    ? EmergencyDiagnosticPresentationKind.DeviceProblem
                    : EmergencyDiagnosticPresentationKind.UnsupportedDriver,
                Service = candidate.Service
            };
        }
        catch (Exception ex)
        {
            return new EmergencyDiagnosticResult(
                EmergencyConnectionKind.Unknown,
                EmergencyHealthState.Faulted,
                "检测失败",
                "未知",
                "无法完成只读检测",
                ex.Message,
                string.Empty,
                0,
                false,
                -1,
                ex.Message)
            { PresentationKind = EmergencyDiagnosticPresentationKind.DetectionFailed };
        }
    }

    private static EmergencyConnectionKind ReadConnectionKindForFaultDiagnosis(
        DeviceCandidate candidate,
        EmergencyRuntimeObservation runtime)
    {
        if (runtime.DriverOpen || !candidate.HasP0UInterface)
        {
            return EmergencyConnectionKind.Unknown;
        }

        CompatibilityResult probe = CompatibilityProbe.ProbeExact(candidate.InstanceId);
        return probe.Status switch
        {
            CompatibilityStatus.CompatibleWired => EmergencyConnectionKind.Wired,
            CompatibilityStatus.CompatibleReceiver => EmergencyConnectionKind.Receiver24G,
            _ => EmergencyConnectionKind.Unknown
        };
    }

    private static string BuildDriverText(DeviceCandidate candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate.Service))
        {
            return string.IsNullOrWhiteSpace(candidate.DriverInfPath) ? string.Empty : candidate.DriverInfPath;
        }

        return string.IsNullOrWhiteSpace(candidate.DriverInfPath)
            ? candidate.Service
            : $"{candidate.Service} · {candidate.DriverInfPath}";
    }

    private static string BuildPassiveEvidence(DeviceCandidate candidate) =>
        $"Service={candidate.Service}; INF={candidate.DriverInfPath}; HardwareIds={string.Join("|", candidate.HardwareIds)}; ProblemCode={candidate.ProblemCode}; P0U={candidate.HasP0UInterface}";

    private static string ConnectionText(EmergencyConnectionKind connection) => connection switch
    {
        EmergencyConnectionKind.Wired => "有线",
        EmergencyConnectionKind.Receiver24G => "2.4G",
        EmergencyConnectionKind.Ambiguous => "多个 D10",
        EmergencyConnectionKind.None => "未检测到 D10",
        _ => "已验证 D10（连接类型未判定）"
    };
}
