// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PadLab.V5.Core;

using PadLab.Presentation;

namespace PadLab.V5.Standalone;

public partial class MainWindow : Window
{
    private enum UiAction
    {
        None,
        Refresh,
        StartFirst,
        ConfirmReplug,
        EnterPadLab,
        ContinueEnter,
        RestoreOfficial,
        RestartWindows,
        ConfirmManualReboot
    }

    private enum ChallengePhase
    {
        None,
        WaitUnplug,
        WaitReplug
    }

    private enum WorkflowStep
    {
        ConfirmDevice = 1,
        SwitchMode = 2,
        RestartWindows = 3,
        Confirming = 4,
        Complete = 5
    }

    private readonly DispatcherTimer _challengeTimer;
    private readonly HashSet<string> _baselineSet = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unplugSet = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<DeviceCandidate> _lastCandidates = Array.Empty<DeviceCandidate>();
    private string _challengeRemovedInstanceId = string.Empty;
    private string _targetInstanceId = string.Empty;
    private ChallengePhase _challengePhase;
    private UiAction _primaryAction = UiAction.Refresh;
    private bool _busy;
    private readonly bool _suppressStartupRefresh;
    private readonly bool _integrated;
    private readonly string _integratedRestoreTargetInstanceId;

    /// <summary>
    /// Multi-controller: the controller chosen in the device picker. When set, other verified
    /// controllers are ignored, so setting up a second controller never acts on the first one.
    /// </summary>
    internal static string SetupTargetInstanceId { get; set; } = string.Empty;

    public MainWindow() : this(suppressStartupRefresh: false, integrated: false, restoreTargetInstanceId: string.Empty)
    {
    }

    internal MainWindow(bool suppressStartupRefresh)
        : this(suppressStartupRefresh, integrated: false, restoreTargetInstanceId: string.Empty)
    {
    }

    internal MainWindow(bool suppressStartupRefresh, bool integrated, string restoreTargetInstanceId)
    {
        _suppressStartupRefresh = suppressStartupRefresh;
        _integrated = integrated;
        _integratedRestoreTargetInstanceId = restoreTargetInstanceId ?? string.Empty;
        InitializeComponent();
        Title = StandaloneLocalization.T(Title);
        LocalizeStaticVisualTree(this);
        _challengeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _challengeTimer.Tick += ChallengeTimer_Tick;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_suppressStartupRefresh)
        {
            SetWorkflowStep(WorkflowStep.ConfirmDevice);
            SetStatus("GUI 启动自检", "窗口已成功创建。", "Smoke", BadgeKind.Neutral);
            SetAction("界面启动正常", "Smoke 模式不会读取或修改设备。", UiAction.None, "");
            return;
        }

        bool hadPending = PendingOperationStore.HasPendingOperation;
        await RefreshAsync();
        if (!hadPending && !PendingOperationStore.HasPendingOperation &&
            !string.IsNullOrWhiteSpace(_integratedRestoreTargetInstanceId))
        {
            await RunIntegratedRestoreAsync(_integratedRestoreTargetInstanceId);
        }
        _challengeTimer.Start();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_busy)
        {
            e.Cancel = true;
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _challengeTimer.Stop();
        if (_integrated && !PendingOperationStore.HasPendingOperation)
        {
            if (Application.Current is App app)
            {
                app.ReleaseGuiAuthority();
            }

            string mainGui = Path.Combine(AppContext.BaseDirectory, "D10MotionControl.exe");
            if (File.Exists(mainGui))
            {
                _ = Process.Start(new ProcessStartInfo(mainGui)
                {
                    WorkingDirectory = AppContext.BaseDirectory,
                    UseShellExecute = false
                });
            }
        }
        Application.Current.Shutdown();
    }

    private async Task RunIntegratedRestoreAsync(string instanceId)
    {
        if (!VerifiedDeviceStore.IsVerified(instanceId))
        {
            SetFailClosed("无法读取目标设备", "集成恢复目标尚未验证。");
            return;
        }
        _targetInstanceId = instanceId;
        _busy = true;
        DisableButtons();
        RawDeviceState state;
        try
        {
            state = await Task.Run(() => DeviceObserver.ReadExactState(instanceId));
            UpdateTargetDetails(state);
        }
        finally
        {
            _busy = false;
            EnableButtons();
        }
        if (state.Mode == RawDeviceMode.OfficialHealthy)
        {
            Close();
            return;
        }

        if (state.Mode == RawDeviceMode.Absent)
        {
            SetStatus("目标设备当前未检测到", "请重新插入目标设备后再继续。", "未检测到", BadgeKind.Warning);
            return;
        }

        if (state.Mode == RawDeviceMode.ReadError)
        {
            SetFailClosed("无法读取目标设备", state.Error);
            return;
        }

        await RunWorkerAsync(WorkerOperation.RestoreOfficial, PendingIntent.RestoreOfficial);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void SecondaryButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        switch (_primaryAction)
        {
            case UiAction.Refresh:
                await RefreshAsync();
                break;
            case UiAction.StartFirst:
                StartFirstChallenge();
                break;
            case UiAction.ConfirmReplug:
                await ConfirmReplugAsync();
                break;
            case UiAction.EnterPadLab:
            case UiAction.ContinueEnter:
                await RunWorkerAsync(WorkerOperation.EnterPadLab, PendingIntent.EnterPadLab);
                break;
            case UiAction.RestoreOfficial:
                await RunWorkerAsync(WorkerOperation.RestoreOfficial, PendingIntent.RestoreOfficial);
                break;
            case UiAction.RestartWindows:
                RestartWindowsNow();
                break;
            case UiAction.ConfirmManualReboot:
                await ConfirmManualRebootAsync();
                break;
        }
    }

    private async void DangerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || string.IsNullOrWhiteSpace(_targetInstanceId))
        {
            return;
        }

        LoadResult<PendingOperation> pendingLoad = PendingOperationStore.Load();
        if (pendingLoad.IsCorrupt)
        {
            SetFailClosed("上一次操作记录损坏", "PadLab 无法读取上一次操作记录，因此不会启动恢复操作。" + pendingLoad.Error);
            return;
        }

        if (pendingLoad.Value is not null &&
            !pendingLoad.Value.TargetInstanceId.Equals(_targetInstanceId, StringComparison.OrdinalIgnoreCase))
        {
            SetFailClosed("恢复目标冲突", "当前 pending 属于另一台 exact target；PadLab 不会覆盖它。");
            return;
        }

        await RunWorkerAsync(WorkerOperation.RestoreOfficial, PendingIntent.RestoreOfficial);
    }

    private async void ChallengeTimer_Tick(object? sender, EventArgs e)
    {
        if (_busy)
        {
            return;
        }

        bool refreshAfterObservation = false;
        _busy = true;
        try
        {
            HashSet<string> previous = _lastCandidates
                .Select(x => x.InstanceId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<DeviceCandidate> candidates = await Task.Run(DeviceObserver.EnumerateCandidates);
            _lastCandidates = candidates;
            UpdateCandidateDetails(candidates);
            HashSet<string> current = candidates.Select(x => x.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (_challengePhase == ChallengePhase.None)
            {
                string confirmed = !string.IsNullOrWhiteSpace(_targetInstanceId) && current.Contains(_targetInstanceId)
                    ? _targetInstanceId
                    : string.Empty;
                RenderCandidateList(candidates, confirmedInstanceId: confirmed);
                refreshAfterObservation = !current.SetEquals(previous);
            }
            else if (_challengePhase == ChallengePhase.WaitUnplug)
            {
                RenderCandidateList(candidates);
                if (current.SetEquals(_baselineSet))
                {
                    return;
                }

                ChallengeUnplugResult result = PhysicalChallenge.ObserveUnplug(_baselineSet, current);
                if (!result.Success)
                {
                    FailChallenge("无法唯一确认拔出的设备", result.Error);
                    return;
                }

                _unplugSet.Clear();
                foreach (string id in result.UnplugSet)
                {
                    _unplugSet.Add(id);
                }
                _challengeRemovedInstanceId = result.RemovedInstanceId;
                RenderCandidateList(candidates, disconnectedInstanceId: _challengeRemovedInstanceId);
                _challengePhase = ChallengePhase.WaitReplug;
                SetWorkflowStep(WorkflowStep.ConfirmDevice);
                SetStatus("已找到刚刚拔掉的设备", "请重新插入刚才拔掉的同一设备。", "等待插回", BadgeKind.Warning);
                SetAction("等待设备重新出现", "插回后会在列表中重新显示。", UiAction.None, "");
                return;
            }

            else if (_challengePhase == ChallengePhase.WaitReplug)
            {
                if (current.SetEquals(_unplugSet))
                {
                    RenderCandidateList(candidates, disconnectedInstanceId: _challengeRemovedInstanceId);
                    SetWorkflowStep(WorkflowStep.ConfirmDevice);
                    SetStatus("已找到刚刚拔掉的设备", "请重新插入刚才拔掉的同一设备。", "等待插回", BadgeKind.Warning);
                    SetAction("等待设备重新出现", "检测到后再由你确认继续。", UiAction.None, "");
                    return;
                }

                ChallengeReplugResult result = PhysicalChallenge.ObserveReplug(_unplugSet, _challengeRemovedInstanceId, current);
                if (!result.Success)
                {
                    FailChallenge("无法唯一确认插回的设备", result.Error);
                    return;
                }

                RenderCandidateList(candidates, reappearedInstanceId: _challengeRemovedInstanceId);
                SetWorkflowStep(WorkflowStep.ConfirmDevice);
                SetStatus("刚才拔掉的设备已重新检测到", "确认设备已经重新插好，然后继续。", "等待确认", BadgeKind.Warning);
                SetAction("确认设备已重新插入", "点击时 PadLab 会重新读取这一个目标。", UiAction.ConfirmReplug, "确认并继续");
            }
        }
        catch (Exception ex)
        {
            if (_challengePhase == ChallengePhase.None)
            {
                SetFailClosed("设备检查失败", ex.Message);
            }
            else
            {
                FailChallenge("设备确认失败", ex.Message);
            }
        }
        finally
        {
            _busy = false;
            BusyProgress.Visibility = Visibility.Collapsed;
            EnableButtons();
        }

        if (refreshAfterObservation)
        {
            await RefreshAsync();
        }
    }

    private void StartFirstChallenge()
    {
        if (_lastCandidates.Count == 0)
        {
            SetWorkflowStep(WorkflowStep.ConfirmDevice);
            SetStatus("没有可确认的设备", "请插入有线 D10 或 2.4G 接收器。", "未检测到", BadgeKind.Neutral);
            SetAction("等待候选设备", "插入后列表会自动更新。", UiAction.None, "");
            return;
        }

        _baselineSet.Clear();
        foreach (DeviceCandidate candidate in _lastCandidates)
        {
            _baselineSet.Add(candidate.InstanceId);
        }

        _unplugSet.Clear();
        _challengeRemovedInstanceId = string.Empty;
        _targetInstanceId = string.Empty;
        RenderCandidateList(_lastCandidates);
        _challengePhase = ChallengePhase.WaitUnplug;
        _challengeTimer.Start();
        SetWorkflowStep(WorkflowStep.ConfirmDevice);
        SetStatus("确认设备", "请拔掉你准备设置的有线 D10 或 2.4G 接收器。", "等待拔出", BadgeKind.Warning);
        SetAction("等待设备拔出", "列表会直接显示候选变化。", UiAction.None, "");
    }

    private async Task ConfirmReplugAsync()
    {
        if (_challengePhase != ChallengePhase.WaitReplug || string.IsNullOrWhiteSpace(_challengeRemovedInstanceId))
        {
            return;
        }

        _busy = true;
        BusyProgress.Visibility = Visibility.Visible;
        DisableButtons();
        try
        {
            IReadOnlyList<DeviceCandidate> candidates = await Task.Run(DeviceObserver.EnumerateCandidates);
            _lastCandidates = candidates;
            UpdateCandidateDetails(candidates);
            HashSet<string> current = candidates.Select(x => x.InstanceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ChallengeReplugResult result = PhysicalChallenge.ObserveReplug(_unplugSet, _challengeRemovedInstanceId, current);
            if (!result.Success)
            {
                RenderCandidateList(candidates, disconnectedInstanceId: _challengeRemovedInstanceId);
                SetWorkflowStep(WorkflowStep.ConfirmDevice);
                SetStatus("设备尚未重新插好", "请重新插入刚才拔掉的同一设备。", "等待插回", BadgeKind.Warning);
                SetAction("等待设备重新出现", "检测到后再由你确认继续。", UiAction.None, "");
                return;
            }

            _challengePhase = ChallengePhase.None;
            _targetInstanceId = result.TargetInstanceId;
            RenderCandidateList(candidates, confirmedInstanceId: _targetInstanceId);
            await PresentConfirmedTargetAsync();
        }
        catch (Exception ex)
        {
            FailChallenge("设备确认失败", ex.Message);
        }
        finally
        {
            _busy = false;
            BusyProgress.Visibility = Visibility.Collapsed;
            EnableButtons();
        }
    }

    private async Task PresentConfirmedTargetAsync()
    {
        RawDeviceState state = await Task.Run(() => DeviceObserver.ReadExactState(_targetInstanceId));
        UpdateTargetDetails(state);
        if (state.Mode == RawDeviceMode.OfficialHealthy)
        {
            SetWorkflowStep(WorkflowStep.SwitchMode);
            SetStatus("设备已确认", "这是你刚才插拔的设备。下一步把它切换到 PadLab 模式。", "已确认", BadgeKind.Success);
            ModeText.Text = StandaloneLocalization.T("当前模式：Windows 官方模式");
            SetAction(
                "切换到 PadLab 模式",
                "点击后 Windows 会请求管理员权限。",
                UiAction.EnterPadLab,
                "切换到 PadLab 模式");
            return;
        }

        if (state.Mode is RawDeviceMode.SystemInboxWinUsbReady or RawDeviceMode.ExistingWinUsbProbeEligible)
        {
            await ProbeAndApplyAsync(_targetInstanceId, pendingOwned: false);
            return;
        }

        if (state.Mode == RawDeviceMode.DriverMissing)
        {
            PresentDriverMissing();
            return;
        }

        SetWorkflowStep(WorkflowStep.SwitchMode);
        SetStatus("当前状态无法继续", "设备已确认，但当前模式需要先重新检查。", "已停止", BadgeKind.Danger);
        DiagnosticText.Text = state.Evidence + " " + state.Error;
        SetAction("重新检查", "查看设备当前状态。", UiAction.Refresh, "重新检查");
    }

    private async Task RefreshAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        BusyProgress.Visibility = Visibility.Visible;
        DisableButtons();
        try
        {
            LoadResult<PendingOperation> pendingLoad = PendingOperationStore.Load();
            if (pendingLoad.IsCorrupt)
            {
                SetFailClosed("上一次操作记录损坏", "PadLab 无法确认是否拥有未完成的设备修改，因此不会猜测或自动修改。" + pendingLoad.Error);
                return;
            }

            if (pendingLoad.Value is not null)
            {
                await PresentPendingAsync(pendingLoad.Value);
                return;
            }

            LoadResult<VerifiedDeviceStoreDocument> verified = VerifiedDeviceStore.Load();

            IReadOnlyList<DeviceCandidate> candidates = await Task.Run(DeviceObserver.EnumerateCandidates);
            _lastCandidates = candidates;
            _challengeRemovedInstanceId = string.Empty;
            UpdateCandidateDetails(candidates);
            RenderCandidateList(candidates);

            HashSet<string> verifiedIds = verified.IsCorrupt
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : (verified.Value?.VerifiedInstanceIds ?? new List<string>())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            DeviceCandidate[] presentVerified = candidates
                .Where(x => verifiedIds.Contains(x.InstanceId))
                .Where(x => string.IsNullOrEmpty(SetupTargetInstanceId) ||
                            x.InstanceId.Equals(SetupTargetInstanceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (presentVerified.Length > 1)
            {
                _targetInstanceId = string.Empty;
                SetWorkflowStep(WorkflowStep.ConfirmDevice);
                SetStatus("检测到多个已验证设备", "请暂时只保留一台需要操作的设备。列表会自动更新。", "需要选择", BadgeKind.Warning);
                SetAction("等待设备变化", "调整连接后会自动更新。", UiAction.None, "");
                return;
            }

            if (presentVerified.Length == 1)
            {
                _targetInstanceId = presentVerified[0].InstanceId;
                RenderCandidateList(candidates, confirmedInstanceId: _targetInstanceId);
                RawDeviceState state = await Task.Run(() => DeviceObserver.ReadExactState(_targetInstanceId));
                UpdateTargetDetails(state);
                if (state.Mode == RawDeviceMode.OfficialHealthy)
                {
                    SetWorkflowStep(WorkflowStep.SwitchMode);
                    SetStatus("EasySMX D10", "这台设备已经验证过，不需要重新拔插。", "已验证", BadgeKind.Success);
                    ModeText.Text = StandaloneLocalization.T("当前模式：Windows 官方模式");
                    SetAction("切换到 PadLab 模式", "点击后 Windows 会请求管理员权限。", UiAction.EnterPadLab, "切换到 PadLab 模式");
                    DangerButton.Visibility = Visibility.Collapsed;
                    return;
                }

                if (state.Mode == RawDeviceMode.SystemInboxWinUsbReady)
                {
                    SetWorkflowStep(WorkflowStep.Complete);
                    SetStatus("EasySMX D10", "PadLab 模式已就绪。", "已就绪", BadgeKind.Success);
                    ModeText.Text = StandaloneLocalization.T("当前模式：PadLab 模式 · 已就绪");
                    SetAction("PadLab 模式已就绪", "设备驱动和 P0U 状态正常。", UiAction.None, "");
                    DangerButton.Visibility = Visibility.Visible;
                    return;
                }

                if (state.Mode == RawDeviceMode.DriverMissing)
                {
                    PresentDriverMissing();
                    return;
                }

                SetWorkflowStep(WorkflowStep.SwitchMode);
                SetStatus("设备状态需要处理", "当前模式没有正常收口。", "需要处理", BadgeKind.Danger);
                ModeText.Text = StandaloneLocalization.T("当前模式：未知/部分状态");
                DiagnosticText.Text = state.Evidence + " " + state.Error;
                SetAction("重新检查", "先读取设备当前状态。", UiAction.Refresh, "重新检查");
                DangerButton.Visibility = Visibility.Visible;
                return;
            }

            _targetInstanceId = string.Empty;
            if (candidates.Count == 0)
            {
                SetWorkflowStep(WorkflowStep.ConfirmDevice);
                SetStatus("未发现候选设备", "请插入有线 D10 或 2.4G 接收器。", "未检测到", BadgeKind.Neutral);
                SetAction("等待候选设备", "插入后列表会自动更新。", UiAction.None, "");
                return;
            }

            SetWorkflowStep(WorkflowStep.ConfirmDevice);
            SetStatus("开始首次设置", StandaloneLocalization.TF("检测到 {0} 个候选设备。先确认你要设置的是哪一台。", "Detected {0} candidate devices. First confirm which one you want to configure.", candidates.Count), "首次设置", BadgeKind.Warning);
            SetAction("确认设备", "开始后只拔掉你准备设置的那一台。", UiAction.StartFirst, "开始首次设置");
        }
        catch (Exception ex)
        {
            SetFailClosed("设备检查失败", ex.Message);
        }
        finally
        {
            _busy = false;
            BusyProgress.Visibility = Visibility.Collapsed;
            EnableButtons();
        }
    }

    private void PresentDriverMissing()
    {
        SetWorkflowStep(WorkflowStep.SwitchMode);
        SetStatus("设备尚未安装驱动 (Code 28)", "请先恢复 Windows 官方模式，再进行 PadLab 设置。", "需要恢复", BadgeKind.Warning);
        ModeText.Text = StandaloneLocalization.T("当前模式：未安装驱动");
        SetAction("恢复 Windows 官方模式", "点击后 Windows 会请求管理员权限。", UiAction.RestoreOfficial, "恢复 Windows 官方模式");
    }

    private async Task PresentPendingAsync(PendingOperation pending)
    {
        _targetInstanceId = pending.TargetInstanceId;

        if (pending.RebootRequiredObservedAtUtc is DateTimeOffset rebootObserved)
        {
            uint? currentBootId = RebootObservation.ReadBootId();
            if (pending.RebootRequiredBootId is null && currentBootId is uint bootId)
            {
                // A legacy record cannot establish whether a restart already occurred.
                pending = PendingOperationStore.RecordRebootBootId(pending.TargetInstanceId, bootId);
            }
            if (!RebootObservation.HasRebootedSince(pending.RebootRequiredBootId, currentBootId))
            {
                SetWorkflowStep(WorkflowStep.RestartWindows);
                SetStatus("需要重新启动 Windows", "Windows 需要一次真实重启才能继续。", "需要重启", BadgeKind.Warning);
                ModeText.Text = StandaloneLocalization.T("重启后重新打开本工具；不需要重新拔插设备。");
                DiagnosticText.Text = $"Pending={pending.Intent}; RebootRequiredObservedAtUtc={rebootObserved:O}; RequiredBootId={pending.RebootRequiredBootId}; CurrentBootId={currentBootId}";
                SetRebootAction(manualConfirmation: currentBootId is null);
                return;
            }

            try
            {
                pending = PendingOperationStore.ClearRebootHint(pending.TargetInstanceId);
            }
            catch (Exception ex)
            {
                SetFailClosed("无法解除重启恢复标记", "已经观察到新的 Windows boot，但本地 pending 无法更新。" + ex.Message);
                return;
            }
        }

        RawDeviceState state = await Task.Run(() => DeviceObserver.ReadExactState(pending.TargetInstanceId));
        UpdateTargetDetails(state);
        RecoveryPlan plan = RecoveryPlanner.Plan(pending, state);
        DiagnosticText.Text = $"Pending={pending.Intent}\n{state.Evidence}\n{state.Error}";

        switch (plan.Action)
        {
            case RecoveryAction.Complete:
                try
                {
                    PendingOperationStore.ClearForTarget(pending.TargetInstanceId);
                }
                catch (Exception ex)
                {
                    SetFailClosed("无法完成当前流程", ex.Message);
                    return;
                }

                if (pending.Intent == PendingIntent.RestoreOfficial)
                {
                    SetWorkflowStep(WorkflowStep.Complete);
                    SetStatus("恢复完成", "设备已回到 Windows 官方模式。", "已完成", BadgeKind.Success);
                    ModeText.Text = StandaloneLocalization.T("当前模式：Windows 官方模式");
                    SetAction("Windows 官方模式已就绪",
                        VerifiedDeviceStore.IsVerified(pending.TargetInstanceId) ? "以后仍可直接切回 PadLab 模式。" : "恢复后可以重新开始。",
                        UiAction.Refresh, "完成");
                    return;
                }

                await RefreshAsyncAfterBusyReset();
                return;

            case RecoveryAction.ProbeExact:
                await ProbeAndApplyAsync(pending.TargetInstanceId, pendingOwned: true);
                return;

            case RecoveryAction.ContinueOrRestore:
                SetWorkflowStep(WorkflowStep.SwitchMode);
                SetStatus("PadLab 模式设置尚未完成", "你可以继续完成 PadLab 模式，或恢复 Windows 官方模式。", "需要选择", BadgeKind.Danger);
                SetAction("继续完成", "继续完成 PadLab 模式。", UiAction.ContinueEnter, "继续完成");
                DangerButton.Visibility = Visibility.Visible;
                return;

            case RecoveryAction.ContinueRestore:
                if (state.Mode == RawDeviceMode.DriverMissing)
                {
                    PresentDriverMissing();
                    return;
                }
                SetWorkflowStep(WorkflowStep.SwitchMode);
                SetStatus("继续恢复 Windows 官方模式", "上一次恢复尚未完成。", "需要继续", BadgeKind.Warning);
                SetAction("继续恢复", "继续恢复 Windows 官方模式。", UiAction.RestoreOfficial, "继续恢复");
                DangerButton.Visibility = Visibility.Visible;
                return;

            case RecoveryAction.WaitForTarget:
                SetWorkflowStep(WorkflowStep.ConfirmDevice);
                SetStatus("等待目标设备重新出现", "请重新插入刚才操作的有线 D10 或 2.4G 接收器。", "等待设备", BadgeKind.Warning);
                SetAction("等待目标设备", "重新插入后会自动继续读取当前状态。", UiAction.None, "");
                return;

            default:
                SetFailClosed("无法安全继续上一次操作", plan.Message);
                return;
        }
    }

    private async Task ProbeAndApplyAsync(string instanceId, bool pendingOwned)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return;
        }

        _busy = true;
        BusyProgress.Visibility = Visibility.Visible;
        DisableButtons();
        SetWorkflowStep(WorkflowStep.Confirming);
        SetStatus("正在确认设备", "正在确认这台设备是否可以正常用于 PadLab。", "确认中", BadgeKind.Warning);
        try
        {
            CompatibilityResult result = await Task.Run(() => CompatibilityProbe.ProbeExact(instanceId));
            DiagnosticText.Text = $"Compatibility={result.Status}\nEvidence={result.Evidence}\nError={result.Error}";
            if (result.IsPositive)
            {
                try
                {
                    VerifiedDeviceStore.AddVerified(instanceId);
                    LoadResult<PendingOperation> pending = PendingOperationStore.Load();
                    if (pending.IsCorrupt)
                    {
                        throw new InvalidOperationException("live proof 已通过，但 pending record 已损坏，无法安全收口。" + pending.Error);
                    }

                    if (pending.Value is not null &&
                        pending.Value.TargetInstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
                    {
                        PendingOperationStore.ClearForTarget(pending.Value.TargetInstanceId);
                    }
                }
                catch (Exception persistenceError)
                {
                    SetStatus("设备已验证，但无法保存结果", "请重新检查后再继续。", "需要处理", BadgeKind.Danger);
                    ModeText.Text = StandaloneLocalization.T("设备验证成功；本地记录尚未保存");
                    DiagnosticText.Text = persistenceError.ToString();
                    SetAction("重新检查", "重新读取当前状态。", UiAction.Refresh, "重新检查");
                    if (pendingOwned)
                    {
                        DangerButton.Visibility = Visibility.Visible;
                    }
                    return;
                }

                SetWorkflowStep(WorkflowStep.Complete);
                SetStatus("设置完成", StandaloneLocalization.TF("EasySMX D10 · {0} 已验证。", "EasySMX D10 · {0} verified.", result.Status == CompatibilityStatus.CompatibleWired ? StandaloneLocalization.T("有线") : StandaloneLocalization.T("2.4G 接收器")), "已完成", BadgeKind.Success);
                ModeText.Text = StandaloneLocalization.T("当前模式：PadLab 模式 · 已就绪");
                SetAction("PadLab 模式已就绪", "以后这台设备不需要重复拔插确认。", UiAction.None, "");
                DangerButton.Visibility = Visibility.Visible;
                return;
            }

            if (pendingOwned)
            {
                SetWorkflowStep(WorkflowStep.SwitchMode);
                SetStatus("设备验证未通过", "这次设置没有完成，请恢复 Windows 官方模式。", "需要恢复", BadgeKind.Danger);
                ModeText.Text = StandaloneLocalization.T("当前模式：未确认");
                DiagnosticText.Text = result.Error;
                SetAction("恢复 Windows 官方模式", "恢复后可以重新开始。", UiAction.None, "");
                DangerButton.Visibility = Visibility.Visible;
                return;
            }

            SetWorkflowStep(WorkflowStep.Confirming);
            SetStatus("设备确认未通过", "无法确认这是受支持的 D10。", "未确认", BadgeKind.Danger);
            ModeText.Text = StandaloneLocalization.T("当前模式：保持不变");
            DiagnosticText.Text = result.Error;
            SetAction("重新检查", "设备不会被保存为已验证设备。", UiAction.Refresh, "重新检查");
        }
        catch (Exception ex)
        {
            SetFailClosed("设备验证失败", ex.Message);
        }
        finally
        {
            _busy = false;
            BusyProgress.Visibility = Visibility.Collapsed;
            EnableButtons();
        }
    }

    private async Task RunWorkerAsync(WorkerOperation operation, PendingIntent intent)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        BusyProgress.Visibility = Visibility.Visible;
        DisableButtons();
        try
        {
            await RunWorkerCoreAsync(operation, intent);
        }
        finally
        {
            _busy = false;
            BusyProgress.Visibility = Visibility.Collapsed;
            EnableButtons();
        }
    }

    private async Task RunWorkerCoreAsync(WorkerOperation operation, PendingIntent intent)
    {
        if (string.IsNullOrWhiteSpace(_targetInstanceId))
        {
            SetFailClosed("没有可操作的设备", "当前没有可继续操作的目标设备。");
            return;
        }

        RawDeviceState currentTarget = await Task.Run(() => DeviceObserver.ReadExactState(_targetInstanceId));
        if (currentTarget.Mode == RawDeviceMode.Absent)
        {
            SetWorkflowStep(WorkflowStep.ConfirmDevice);
            SetStatus("目标设备当前未检测到", "请重新插入目标设备后再继续。", "未检测到", BadgeKind.Warning);
            SetAction("等待目标设备", "重新插入后列表会自动更新。", UiAction.None, "");
            return;
        }

        if (currentTarget.Mode == RawDeviceMode.ReadError)
        {
            SetFailClosed("无法读取目标设备", currentTarget.Error);
            return;
        }

        if (currentTarget.Mode == RawDeviceMode.DriverMissing && operation == WorkerOperation.EnterPadLab)
        {
            PresentDriverMissing();
            return;
        }

        PendingOperation? previousPending;
        PendingOperation activePending;
        try
        {
            LoadResult<PendingOperation> existing = PendingOperationStore.Load();
            if (existing.IsCorrupt)
            {
                throw new InvalidOperationException("Existing pending record is corrupt: " + existing.Error);
            }

            previousPending = existing.Value;
            if (previousPending is not null &&
                !previousPending.TargetInstanceId.Equals(_targetInstanceId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Existing pending belongs to another exact target.");
            }

            activePending = PendingOperationStore.Set(_targetInstanceId, intent);
        }
        catch (Exception ex)
        {
            SetFailClosed("无法开始设备操作", ex.Message);
            return;
        }

        SetWorkflowStep(WorkflowStep.SwitchMode);
        SetStatus(
            operation == WorkerOperation.EnterPadLab ? "正在切换到 PadLab 模式" : "正在恢复 Windows 官方模式",
            "Windows 可能请求管理员权限。",
            "处理中",
            BadgeKind.Warning);

        bool workerStarted = false;
        try
        {
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine current executable path.");
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory
            };
            info.ArgumentList.Add("--worker");
            info.ArgumentList.Add(operation.ToString());
            info.ArgumentList.Add("--target");
            info.ArgumentList.Add(_targetInstanceId);

            using Process process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start elevated worker.");
            workerStarted = true;
            await process.WaitForExitAsync();

            WorkerExitCode code = Enum.IsDefined(typeof(WorkerExitCode), process.ExitCode)
                ? (WorkerExitCode)process.ExitCode
                : WorkerExitCode.MutationFailed;

            if (IsSafePreMutationOutcome(code))
            {
                string rollbackError = TryRollbackPreparedPending(previousPending);
                if (!string.IsNullOrWhiteSpace(rollbackError))
                {
                    SetStatus("设备操作没有开始", "请重新检查当前设备状态。", "需要检查", BadgeKind.Warning);
                    DiagnosticText.Text = rollbackError;
                    SetAction("重新检查", "重新读取设备状态。", UiAction.Refresh, "重新检查");
                    return;
                }

                SetStatus("设备没有被修改", "这次操作没有开始。", "未修改", BadgeKind.Neutral);
                DiagnosticText.Text = $"WorkerExitCode={code}";
                await RefreshAsyncAfterBusyReset();
                return;
            }

            if (code is WorkerExitCode.SuccessNeedReboot or WorkerExitCode.MutationFailedNeedReboot)
            {
                try
                {
                    activePending = PendingOperationStore.MarkRebootRequired(activePending.TargetInstanceId, RebootObservation.ReadBootId());
                }
                catch (Exception ex)
                {
                    SetWorkflowStep(WorkflowStep.RestartWindows);
                    SetStatus("需要重新启动 Windows", "设备操作需要重启后继续。", "需要重启", BadgeKind.Danger);
                    DiagnosticText.Text = ex.ToString();
                    SetRebootAction();
                    return;
                }

                SetWorkflowStep(WorkflowStep.RestartWindows);
                SetStatus(
                    "需要重新启动 Windows",
                    code == WorkerExitCode.SuccessNeedReboot ? "Windows 需要重启才能完成这一步。" : "设备操作尚未完全结束，Windows 要求先重启。",
                    "需要重启",
                    code == WorkerExitCode.SuccessNeedReboot ? BadgeKind.Warning : BadgeKind.Danger);
                ModeText.Text = StandaloneLocalization.T("重启后重新打开本工具；不需要重新拔插设备。");
                SetRebootAction(manualConfirmation: activePending.RebootRequiredBootId is null);
                return;
            }

            if (code == WorkerExitCode.Success)
            {
                await RefreshAsyncAfterBusyReset();
                return;
            }

            SetWorkflowStep(WorkflowStep.SwitchMode);
            SetStatus("设备操作尚未完成", "请重新检查设备当前状态。", "需要恢复", BadgeKind.Danger);
            DiagnosticText.Text = $"WorkerExitCode={code}";
            SetAction("重新检查", "重新读取设备当前状态。", UiAction.Refresh, "重新检查");
            DangerButton.Visibility = Visibility.Visible;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223 && !workerStarted)
        {
            string rollbackError = TryRollbackPreparedPending(previousPending);
            if (string.IsNullOrWhiteSpace(rollbackError))
            {
                SetStatus("已取消管理员操作", "设备没有被修改。", "已取消", BadgeKind.Neutral);
                SetAction("重新检查", "需要时可以再次发起操作。", UiAction.Refresh, "重新检查");
            }
            else
            {
                SetStatus("管理员操作已取消", "请重新检查设备当前状态。", "需要检查", BadgeKind.Warning);
                DiagnosticText.Text = rollbackError;
                SetAction("重新检查", "重新读取设备状态。", UiAction.Refresh, "重新检查");
            }
        }
        catch (Exception ex)
        {
            if (!workerStarted)
            {
                string rollbackError = TryRollbackPreparedPending(previousPending);
                if (string.IsNullOrWhiteSpace(rollbackError))
                {
                    SetStatus("管理员操作未启动", "设备没有被修改。", "未修改", BadgeKind.Warning);
                    DiagnosticText.Text = ex.ToString();
                    SetAction("重新检查", "需要时可以再次尝试。", UiAction.Refresh, "重新检查");
                    return;
                }

                DiagnosticText.Text = ex + Environment.NewLine + "Pending rollback failed: " + rollbackError;
            }
            else
            {
                DiagnosticText.Text = ex.ToString();
            }

            SetWorkflowStep(WorkflowStep.SwitchMode);
            SetStatus("设备操作尚未完成", "请重新检查设备当前状态。", "需要恢复", BadgeKind.Danger);
            DiagnosticText.Text = ex.ToString();
            SetAction("重新检查", "重新读取设备当前状态。", UiAction.Refresh, "重新检查");
            DangerButton.Visibility = Visibility.Visible;
        }
    }

    private static bool IsSafePreMutationOutcome(WorkerExitCode code) =>
        code is WorkerExitCode.TargetUnavailable or
                WorkerExitCode.StateNotAdmitted or
                WorkerExitCode.InvalidArguments or
                WorkerExitCode.NotElevated;

    private static string TryRollbackPreparedPending(PendingOperation? previousPending)
    {
        try
        {
            PendingOperationStore.RestorePrevious(previousPending);
            return string.Empty;
        }
        catch (Exception ex)
        {
            return ex.ToString();
        }
    }

    private async Task RefreshAsyncAfterBusyReset()
    {
        _busy = false;
        BusyProgress.Visibility = Visibility.Collapsed;
        await RefreshAsync();
    }

    private void FailChallenge(string title, string detail)
    {
        _challengePhase = ChallengePhase.None;
        _challengeRemovedInstanceId = string.Empty;
        RenderCandidateList(_lastCandidates);
        SetWorkflowStep(WorkflowStep.ConfirmDevice);
        SetStatus(title, "无法唯一确认目标设备，请重新开始。", "已停止", BadgeKind.Danger);
        DiagnosticText.Text = detail;
        SetAction("重新开始", "一次只拔插一台目标设备。", UiAction.StartFirst, "重新开始首次设置");
    }

    private void SetFailClosed(string title, string detail)
    {
        SetStatus(title, "当前状态无法继续，请重新检查。", "已停止", BadgeKind.Danger);
        DiagnosticText.Text = detail;
        SetAction("重新检查", "重新读取设备当前状态。", UiAction.Refresh, "重新检查");
    }

    private enum BadgeKind { Neutral, Success, Warning, Danger }

    private static void LocalizeStaticVisualTree(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is TextBlock textBlock && !string.IsNullOrWhiteSpace(textBlock.Text))
            {
                textBlock.Text = StandaloneLocalization.T(textBlock.Text);
            }
            else if (child is HeaderedContentControl headered && headered.Header is string header)
            {
                headered.Header = StandaloneLocalization.T(header);
            }
            else if (child is ContentControl contentControl && contentControl.Content is string content)
            {
                contentControl.Content = StandaloneLocalization.T(content);
            }

            if (child is DependencyObject dependencyObject)
            {
                LocalizeStaticVisualTree(dependencyObject);
            }
        }
    }

    private void SetStatus(string title, string description, string badge, BadgeKind kind)
    {
        StatusTitleText.Text = StandaloneLocalization.T(title);
        StatusDescriptionText.Text = StandaloneLocalization.T(description);
        StatusBadgeText.Text = StandaloneLocalization.T(badge);
        ModeText.Text = string.Empty;
        Brush background;
        Brush foreground;
        switch (kind)
        {
            case BadgeKind.Success:
                background = ThemePalette.Brush("SuccessBackgroundBrush");
                foreground = (Brush)FindResource("SuccessBrush");
                break;
            case BadgeKind.Warning:
                background = ThemePalette.Brush("WarningBannerBackgroundBrush");
                foreground = (Brush)FindResource("WarningBrush");
                break;
            case BadgeKind.Danger:
                background = ThemePalette.Brush("DangerBannerBackgroundBrush");
                foreground = (Brush)FindResource("DangerBrush");
                break;
            default:
                background = ThemePalette.Brush("AccentSurfaceBrush");
                foreground = ThemePalette.Brush("AccentTextBrush");
                break;
        }

        StatusBadge.Background = background;
        StatusBadgeText.Foreground = foreground;
    }

    private void SetAction(string title, string description, UiAction action, string buttonText)
    {
        ActionTitleText.Text = StandaloneLocalization.T(title);
        ActionDescriptionText.Text = StandaloneLocalization.T(description);
        _primaryAction = action;
        PrimaryButton.Content = StandaloneLocalization.T(buttonText);
        PrimaryButton.IsEnabled = !_busy && action != UiAction.None;
        PrimaryButton.Visibility = action == UiAction.None ? Visibility.Collapsed : Visibility.Visible;
        SecondaryButton.Visibility = Visibility.Collapsed;
        DangerButton.Visibility = Visibility.Collapsed;
    }

    private void SetRebootAction(bool manualConfirmation = false)
    {
        if (manualConfirmation)
        {
            SetAction("无法自动确认 Windows 重启", "请先手动重新启动 Windows，再打开本工具确认；随后将重新读取设备状态。",
                UiAction.ConfirmManualReboot, "我已重新启动 Windows，继续");
        }
        else
        {
            SetAction("重新启动 Windows", "重启后重新打开本工具，流程会继续。", UiAction.RestartWindows, "立即重新启动 Windows");
        }
        SecondaryButton.Content = StandaloneLocalization.T("稍后");
        SecondaryButton.Visibility = Visibility.Visible;
    }

    private async Task ConfirmManualRebootAsync()
    {
        // If BootId is readable again, return to the normal automatic path.
        if (RebootObservation.ReadBootId() is null)
        {
            try
            {
                PendingOperationStore.ClearRebootHint(_targetInstanceId);
            }
            catch (Exception ex)
            {
                SetFailClosed("无法解除重启恢复标记", ex.Message);
                return;
            }
        }
        await RefreshAsync();
    }

    private void DisableButtons()
    {
        PrimaryButton.IsEnabled = false;
        SecondaryButton.IsEnabled = false;
        DangerButton.IsEnabled = false;
    }

    private void EnableButtons()
    {
        PrimaryButton.IsEnabled = _primaryAction != UiAction.None && PrimaryButton.Visibility == Visibility.Visible;
        SecondaryButton.IsEnabled = SecondaryButton.Visibility == Visibility.Visible;
        DangerButton.IsEnabled = DangerButton.Visibility == Visibility.Visible;
    }

    private void RestartWindowsNow()
    {
        try
        {
            var info = new ProcessStartInfo("shutdown.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            info.ArgumentList.Add("/r");
            info.ArgumentList.Add("/t");
            info.ArgumentList.Add("0");
            Process.Start(info);
            Close();
        }
        catch (Exception ex)
        {
            SetWorkflowStep(WorkflowStep.RestartWindows);
            SetStatus("无法启动 Windows 重启", "请手动重新启动 Windows。", "需要重启", BadgeKind.Danger);
            DiagnosticText.Text = ex.ToString();
            SetRebootAction();
        }
    }

    private void SetWorkflowStep(WorkflowStep current)
    {
        UpdateWorkflowStep(Step1Circle, Step1Number, Step1Label, 1, current);
        UpdateWorkflowStep(Step2Circle, Step2Number, Step2Label, 2, current);
        UpdateWorkflowStep(Step3Circle, Step3Number, Step3Label, 3, current);
        UpdateWorkflowStep(Step4Circle, Step4Number, Step4Label, 4, current);
        UpdateWorkflowStep(Step5Circle, Step5Number, Step5Label, 5, current);
    }

    private void UpdateWorkflowStep(Border circle, TextBlock number, TextBlock label, int index, WorkflowStep current)
    {
        int currentIndex = (int)current;
        if (index < currentIndex)
        {
            circle.Background = ThemePalette.Brush("SuccessBackgroundBrush");
            number.Text = "✓";
            number.Foreground = (Brush)FindResource("SuccessBrush");
            label.Foreground = (Brush)FindResource("TextBrush");
            label.FontWeight = FontWeights.SemiBold;
            return;
        }

        if (index == currentIndex)
        {
            circle.Background = ThemePalette.Brush("AccentSurfaceBrush");
            number.Text = index.ToString();
            number.Foreground = ThemePalette.Brush("AccentTextBrush");
            label.Foreground = (Brush)FindResource("TextBrush");
            label.FontWeight = FontWeights.SemiBold;
            return;
        }

        circle.Background = ThemePalette.Brush("InsetBrush");
        number.Text = index.ToString();
        number.Foreground = (Brush)FindResource("MutedBrush");
        label.Foreground = (Brush)FindResource("MutedBrush");
        label.FontWeight = FontWeights.Normal;
    }

    private void RenderCandidateList(
        IReadOnlyList<DeviceCandidate> candidates,
        string disconnectedInstanceId = "",
        string reappearedInstanceId = "",
        string confirmedInstanceId = "")
    {
        CandidateListPanel.Children.Clear();
        CandidateListSection.Visibility = Visibility.Visible;

        HashSet<string> present = candidates
            .Select(x => x.InstanceId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (DeviceCandidate candidate in candidates)
        {
            bool confirmed = !string.IsNullOrWhiteSpace(confirmedInstanceId) &&
                             candidate.InstanceId.Equals(confirmedInstanceId, StringComparison.OrdinalIgnoreCase);
            bool reappeared = !string.IsNullOrWhiteSpace(reappearedInstanceId) &&
                              candidate.InstanceId.Equals(reappearedInstanceId, StringComparison.OrdinalIgnoreCase);
            AddCandidateRow(
                candidate.InstanceId,
                confirmed ? "已确认" : reappeared ? "已重新检测" : "已检测",
                confirmed || reappeared,
                disconnected: false);
        }

        if (!string.IsNullOrWhiteSpace(disconnectedInstanceId) && !present.Contains(disconnectedInstanceId))
        {
            AddCandidateRow(disconnectedInstanceId, "刚刚未检测到", confirmed: false, disconnected: true);
        }

        CandidateListSummaryText.Text = candidates.Count == 0
            ? StandaloneLocalization.T("当前未检测到候选")
            : StandaloneLocalization.TF("当前检测到 {0} 个候选", "{0} candidates currently detected", candidates.Count);

        if (CandidateListPanel.Children.Count == 0)
        {
            CandidateListPanel.Children.Add(new TextBlock
            {
                Text = StandaloneLocalization.T("当前没有检测到候选设备。"),
                Foreground = (Brush)FindResource("MutedBrush"),
                FontSize = 13
            });
        }
    }

    private void AddCandidateRow(string instanceId, string status, bool confirmed, bool disconnected)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
            BorderBrush = confirmed
                ? (Brush)FindResource("PrimaryBrush")
                : (Brush)FindResource("BorderBrush"),
            Background = confirmed
                ? ThemePalette.Brush("AccentSurfaceBrush")
                : disconnected
                    ? ThemePalette.Brush("InsetBrush")
                    : ThemePalette.Brush("PanelBackground")
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var identity = new StackPanel();
        identity.Children.Add(new TextBlock
        {
            Text = StandaloneLocalization.T("候选设备"),
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush")
        });
        identity.Children.Add(new TextBlock
        {
            Text = GetShortInstanceId(instanceId),
            Margin = new Thickness(0, 3, 0, 0),
            FontSize = 12,
            Foreground = (Brush)FindResource("MutedBrush")
        });
        grid.Children.Add(identity);

        var statusText = new TextBlock
        {
            Text = StandaloneLocalization.T(status),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            FontWeight = confirmed ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = confirmed
                ? ThemePalette.Brush("AccentTextBrush")
                : disconnected
                    ? (Brush)FindResource("MutedBrush")
                    : (Brush)FindResource("TextBrush")
        };
        Grid.SetColumn(statusText, 1);
        grid.Children.Add(statusText);

        border.Child = grid;
        CandidateListPanel.Children.Add(border);
    }

    private static string GetShortInstanceId(string instanceId)
    {
        int separator = instanceId.LastIndexOf('\\');
        return separator >= 0 && separator + 1 < instanceId.Length
            ? instanceId[(separator + 1)..]
            : instanceId;
    }

    private void UpdateCandidateDetails(IReadOnlyList<DeviceCandidate> candidates)
    {
        CandidateDetailsText.Text = candidates.Count == 0
            ? "—"
            : string.Join(
                Environment.NewLine,
                candidates.Select(x => $"{x.InstanceId}\n  Service={x.Service}; INF={x.DriverInfPath}; HW={string.Join("|", x.HardwareIds)}; Problem={(x.ProblemCodeKnown ? x.ProblemCode : -1)}; P0U={x.HasP0UInterface}"));
    }

    private void UpdateTargetDetails(RawDeviceState state)
    {
        TargetDetailsText.Text = state.Device is null
            ? $"InstanceId={_targetInstanceId}\nState={state.Mode}\nError={state.Error}"
            : $"InstanceId={state.Device.InstanceId}\nClass={state.Device.ClassGuid:B}\nService={state.Device.Service}\nINF={state.Device.DriverInfPath}\nHardwareIds={string.Join("|", state.Device.HardwareIds)}\nProblem={(state.Device.ProblemCodeKnown ? state.Device.ProblemCode : -1)}\nP0U={state.Device.HasP0UInterface}\nState={state.Mode}";
        DiagnosticText.Text = string.IsNullOrWhiteSpace(state.Error) ? state.Evidence : state.Evidence + Environment.NewLine + state.Error;
    }
}
