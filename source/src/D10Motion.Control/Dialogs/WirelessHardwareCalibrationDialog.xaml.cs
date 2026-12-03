// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Windows;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;
using D10MotionControl.Localization;

namespace D10MotionControl.Dialogs;

public partial class WirelessHardwareCalibrationDialog : DialogWindowBase
{
    private const string ExpectedServiceCompatibilityId = "P0.8-RumbleTuning1";
    private const string WirelessGuidedCaptureCapability = "WirelessAccelCalibrationGuidedCapture1";
    private const string WiredGuidedCaptureCapability = "WiredAccelCalibrationGuidedCapture1";

    private static readonly PoseGuide[] PoseGuides =
    {
        new("Loc.B4.Calibration.Pose.Flat.Title", "基准平放", "Loc.B4.Calibration.Pose.Flat.Instruction", "将手柄正面朝上，平放在稳定的桌面上。放稳后完全松手，请勿触碰手柄，等待自动完成采集。", "—"),
        new("Loc.B4.Calibration.Pose.Front45.Title", "前端抬高", "Loc.B4.Calibration.Pose.Front45.Instruction", "将手柄平放至水平桌面后，将前部充电口一侧向上抬起约 45°，手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "↑"),
        new("Loc.B4.Calibration.Pose.Rear45.Title", "后端抬高", "Loc.B4.Calibration.Pose.Rear45.Instruction", "将手柄平放至水平桌面后，将后部底座触点一侧向上抬起约 45°，手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "↓"),
        new("Loc.B4.Calibration.Pose.Left60.Title", "左侧抬高", "Loc.B4.Calibration.Pose.Left60.Instruction", "将手柄平放至水平桌面后，将左侧向上抬起约 60°，使手柄向右侧倾斜。手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "←"),
        new("Loc.B4.Calibration.Pose.Right60.Title", "右侧抬高", "Loc.B4.Calibration.Pose.Right60.Instruction", "将手柄平放至水平桌面后，将右侧向上抬起约 60°，使手柄向左侧倾斜。手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "→"),
        new("Loc.B4.Calibration.Pose.FaceDown.Title", "倒扣", "Loc.B4.Calibration.Pose.FaceDown.Instruction", "将手柄正面朝下、背面朝上，手持并保持姿势稳定。", "↻"),
        new("Loc.B4.Calibration.Pose.Front90.Title", "前端朝上", "Loc.B4.Calibration.Pose.Front90.Instruction", "将手柄前部充电口一侧向上抬起 90°，垂直竖立，手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "↑"),
        new("Loc.B4.Calibration.Pose.Rear90.Title", "后端朝上", "Loc.B4.Calibration.Pose.Rear90.Instruction", "将手柄后部底座触点一侧向上抬起 90°，垂直竖立，手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "↓"),
        new("Loc.B4.Calibration.Pose.Left90.Title", "左侧朝上", "Loc.B4.Calibration.Pose.Left90.Instruction", "将手柄左侧向上抬起 90°，垂直竖立，手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "←"),
        new("Loc.B4.Calibration.Pose.Right90.Title", "右侧朝上", "Loc.B4.Calibration.Pose.Right90.Instruction", "将手柄右侧向上抬起 90°，垂直竖立，手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "→"),
        new("Loc.B4.Calibration.Pose.FrontLeft45.Title", "左前斜上", "Loc.B4.Calibration.Pose.FrontLeft45.Instruction", "将手柄平放至水平桌面后，将 LB/LT 所在的左前角向上抬起约 45°，使手柄呈左前高、右后低的斜姿。手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "↖"),
        new("Loc.B4.Calibration.Pose.FrontRight45.Title", "右前斜上", "Loc.B4.Calibration.Pose.FrontRight45.Instruction", "将手柄平放至水平桌面后，将 RB/RT 所在的右前角向上抬起约 45°，使手柄呈右前高、左后低的斜姿。手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "↗"),
        new("Loc.B4.Calibration.Pose.RearLeft45.Title", "左后斜上", "Loc.B4.Calibration.Pose.RearLeft45.Instruction", "将手柄平放至水平桌面后，将左侧震动马达所在的左后角向上抬起约 45°，使手柄呈左后高、右前低的斜姿。手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "↙"),
        new("Loc.B4.Calibration.Pose.RearRight45.Title", "右后斜上", "Loc.B4.Calibration.Pose.RearRight45.Instruction", "将手柄平放至水平桌面后，将右侧震动马达所在的右后角向上抬起约 45°，使手柄呈右后高、左前低的斜姿。手持并保持姿势稳定，不要继续调整手柄，等待自动完成采集。", "↘"),
        new("Loc.B4.Calibration.Pose.FlatVerify.Title", "回到基准平放", "Loc.B4.Calibration.Pose.FlatVerify.Instruction", "将手柄正面朝上，重新平放在稳定的水平桌面上。放稳后完全松手，请勿触碰手柄，等待自动完成采集。此步骤用于复验首尾姿势的一致性。", "—")
    };
    private readonly string _deviceInstanceId;
    private readonly bool _recalibration;
    private readonly bool _isWireless;
    private D10PipeClient? _sessionClient;
    private CancellationTokenSource? _flowCts;
    private Guid _sessionId;
    private bool _committed;
    private bool _commitInProgress;
    private bool _closeAfterCancel;
    private bool _closingCleanupStarted;

    public WirelessHardwareCalibrationDialog(string deviceInstanceId, bool recalibration, bool isWireless)
    {
        if (string.IsNullOrWhiteSpace(deviceInstanceId))
            throw new ArgumentException("DeviceInstanceId is required.", nameof(deviceInstanceId));

        InitializeComponent();
        _deviceInstanceId = deviceInstanceId.Trim();
        _recalibration = recalibration;
        _isWireless = isWireless;
        string connectionLabel = isWireless ? "2.4G" : B4L("Loc.B4.Connection.Wired", "有线");
        Title = B4LF("Loc.B4.Calibration.Title", $"校准 {connectionLabel} 手柄三轴硬件");
        CaptionText.Text = Title;
        IntroTitleText.Text = recalibration
            ? B4LF("Loc.B4.Calibration.RecalibrateTitle", $"重新校准当前 {connectionLabel} 手柄")
            : B4LF("Loc.B4.Calibration.CreateTitle", $"建立当前 {connectionLabel} 手柄的三轴硬件校准");
        StartButton.Content = recalibration
            ? B4L("Loc.B4.Calibration.RecalibrateButton", "重新校准当前手柄")
            : B4L("Loc.B4.Calibration.StartButton", "开始校准");
        IntroStatusText.Text = recalibration
            ? B4L("Loc.B4.Calibration.RecalibrateIntro", "旧硬件校准会一直保留到新一轮 15 姿势全部通过并安全写入。中途取消或失败不会先删除旧数据。")
            : B4L("Loc.B4.Calibration.FirstIntro", "首次完成后需要完整退出并重新打开程序，再执行中心静止标定。");
    }

    public bool CalibrationCommitted => _committed;

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        StartButton.IsEnabled = false;
        try
        {
            if (_sessionClient is not null || _sessionId != Guid.Empty)
                throw new InvalidOperationException(B4L("Loc.B4.Calibration.SessionBusy", "已有硬件校准会话尚未清理。请关闭此窗口后重新进入。"));

            _flowCts = new CancellationTokenSource();
            _sessionClient = new D10PipeClient();
            await _sessionClient.ConnectAsync(2000, _flowCts.Token);
            await VerifyDedicatedServiceIdentityAsync(_sessionClient, _flowCts.Token);
            CaptureView started = await BeginCaptureAsync(_sessionClient, _flowCts.Token);

            _sessionId = started.SessionId;
            CancelCaptureButton.IsEnabled = true;
            IntroPanel.Visibility = Visibility.Collapsed;
            CompletePanel.Visibility = Visibility.Collapsed;
            CapturePanel.Visibility = Visibility.Visible;
            UpdateCapture(started);
            await PollCaptureAsync(_flowCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!_closeAfterCancel)
            {
                await ResetFailedFlowAsync();
                ShowFailure(B4L("Loc.B4.Calibration.Cancelled", "校准已取消。没有把未确认结果写入硬件校准仓库。"));
            }
        }
        catch (Exception ex)
        {
            await ResetFailedFlowAsync();
            ShowFailure(B4Detail(ex.Message));
        }
    }

    private async Task<CaptureView> BeginCaptureAsync(D10PipeClient client, CancellationToken cancellationToken)
    {
        if (_isWireless)
        {
            BeginWirelessAccelCalibrationCaptureResult result =
                await client.BeginWirelessAccelCalibrationCaptureAsync(_deviceInstanceId, cancellationToken);
            if (!result.Accepted)
                throw new InvalidOperationException(B4L("Loc.B4.Calibration.BackendRejectedBegin", "后台拒绝开始三轴硬件校准。"));
            return CaptureView.From(result.Capture);
        }

        BeginWiredAccelCalibrationCaptureResult wired =
            await client.BeginWiredAccelCalibrationCaptureAsync(_deviceInstanceId, cancellationToken);
        if (!wired.Accepted)
            throw new InvalidOperationException(B4L("Loc.B4.Calibration.BackendRejectedBeginWired", "后台拒绝开始有线三轴硬件校准。"));
        return CaptureView.From(wired.Capture);
    }

    private async Task<CaptureView> GetCaptureAsync(D10PipeClient client, CancellationToken cancellationToken)
    {
        return _isWireless
            ? CaptureView.From(await client.GetWirelessAccelCalibrationCaptureAsync(_sessionId, cancellationToken))
            : CaptureView.From(await client.GetWiredAccelCalibrationCaptureAsync(_sessionId, cancellationToken));
    }

    private async Task<CommitView> CommitCaptureAsync(
        D10PipeClient client,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        if (_isWireless)
        {
            CommitWirelessAccelCalibrationCaptureResult result =
                await client.CommitWirelessAccelCalibrationCaptureAsync(sessionId, cancellationToken);
            return new CommitView(
                result.Accepted, result.CalibrationFingerprint, result.CalibrationAuthorityId, result.Message);
        }

        CommitWiredAccelCalibrationCaptureResult wired =
            await client.CommitWiredAccelCalibrationCaptureAsync(sessionId, cancellationToken);
        return new CommitView(
            wired.Accepted, wired.CalibrationFingerprint, wired.CalibrationAuthorityId, wired.Message);
    }

    private async Task PollCaptureAsync(CancellationToken cancellationToken)
    {
        D10PipeClient client = _sessionClient
            ?? throw new InvalidOperationException(B4L("Loc.B4.Calibration.IpcMissing", "校准 IPC 会话尚未建立。"));

        CaptureView? displayed = null;
        while (!cancellationToken.IsCancellationRequested && _sessionId != Guid.Empty)
        {
            await Task.Delay(250, cancellationToken);
            CaptureView snapshot = await GetCaptureAsync(client, cancellationToken);
            if (snapshot != displayed)
            {
                UpdateCapture(snapshot);
                displayed = snapshot;
            }

            if (snapshot.Stage is CaptureStage.Cancelled or CaptureStage.Interrupted or CaptureStage.Failed)
                throw new InvalidOperationException(snapshot.Message);

            if (!snapshot.ReadyToCommit)
                continue;

            StageBadgeText.Text = B4L("Loc.B4.Calibration.FinalReview", "最终复核");
            CaptureStatusText.Text = B4L("Loc.B4.Calibration.FinalReviewStatus", "15 个姿势已完成；后台正在重新拟合、执行质量门并原子写入……");
            StabilityProgressBar.Value = 100;
            ProgressText.Text = "6 / 6";
            CancelCaptureButton.IsEnabled = false;

            Guid committingSessionId = _sessionId;
            _commitInProgress = true;
            try
            {
                CommitView committed;
                try
                {
                    committed = await CommitCaptureAsync(client, committingSessionId, cancellationToken);
                }
                catch (D10ServiceException)
                {
                    throw;
                }
                catch (D10RequestNotSentException notSent)
                {
                    await ResetFailedFlowAsync();
                    ShowFailure(B4L("Loc.B4.Calibration.NotSent", "本次提交请求在发送前已停止，没有写入新的硬件校准。请重新开始完整校准。") + "\n\n" + B4Detail(notSent.Message));
                    return;
                }
                catch (Exception commitError)
                {
                    CaptureStatusText.Text = B4L("Loc.B4.Calibration.Reconciling", "提交响应中断，正在重新连接后台确认本次校准 AuthorityId……");
                    bool reconciled = await TryReconcileCommittedAuthorityAsync(client, committingSessionId);
                    if (!reconciled)
                    {
                        await CompleteUnknownCommitFlowAsync(commitError.Message);
                        return;
                    }

                    CompleteCommittedFlow(
                        B4L("Loc.B4.Calibration.Reconciled", "三轴硬件校准已通过后台 AuthorityId 重新确认。请完整退出并重新打开程序后，再执行中心静止校准。"),
                        "Calibration Authority：" + committingSessionId.ToString("D"));
                    return;
                }

                if (!committed.Accepted)
                    throw new InvalidOperationException(B4L("Loc.B4.Calibration.BackendRejectedCommit", "后台未接受硬件校准提交。"));

                CompleteCommittedFlow(
                    B4L("Loc.B2.WirelessHardwareCalibrationDialog.020", "三轴硬件校准已安全写入。当前会话不会热切换；请完整退出并重新打开程序后，再执行中心静止校准。"),
                    "Calibration Fingerprint：" + committed.Fingerprint +
                    "\nCalibration Authority：" + committed.AuthorityId.ToString("D"));
                return;
            }
            finally
            {
                _commitInProgress = false;
            }
        }
    }

    private async Task<bool> TryReconcileCommittedAuthorityAsync(
        D10PipeClient client,
        Guid committingSessionId)
    {
        using var reconcileTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!reconcileTimeout.IsCancellationRequested)
        {
            try
            {
                await VerifyDedicatedServiceIdentityAsync(client, reconcileTimeout.Token);
                D10ServiceState state = await client.RefreshAsync(reconcileTimeout.Token);
                RuntimeSnapshot snapshot = state.Snapshot;
                bool sameDevice = string.Equals(
                    snapshot.OpenedDeviceInstanceId,
                    _deviceInstanceId,
                    StringComparison.OrdinalIgnoreCase);
                bool sameAuthority = _isWireless
                    ? snapshot.WirelessHardwareCalibrationAuthorityId == committingSessionId
                    : snapshot.WiredHardwareCalibrationAuthorityId == committingSessionId;
                bool committedState = _isWireless
                    ? snapshot.WirelessHardwareCalibrationState is
                        WirelessHardwareCalibrationRuntimeState.PendingRestart or
                        WirelessHardwareCalibrationRuntimeState.Loaded
                    : snapshot.WiredHardwareCalibrationState is
                        WiredHardwareCalibrationRuntimeState.PendingRestart or
                        WiredHardwareCalibrationRuntimeState.Loaded;
                if (sameDevice && sameAuthority && committedState)
                    return true;
            }
            catch (OperationCanceledException) when (reconcileTimeout.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // A commit response can be lost while Service is still finishing the durable
                // transaction. Retry within one small bounded reconciliation window.
            }

            try
            {
                await Task.Delay(250, reconcileTimeout.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        return false;
    }


    private async Task VerifyDedicatedServiceIdentityAsync(
        D10PipeClient client,
        CancellationToken cancellationToken)
    {
        PingResult ping = await client.PingAsync(cancellationToken);
        if (!string.Equals(ping.ServiceVersion, ExpectedServiceCompatibilityId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                B4LF("Loc.B4.Calibration.CompatibilityMismatch", $"检测到不兼容的后台：兼容身份={ping.ServiceVersion}；当前校准窗口要求 {ExpectedServiceCompatibilityId}。请关闭全部旧版 D10Motion 进程后重新运行。"));
        }

        string expectedBuildId = D10BuildIdentity.EntryAssemblyReleaseBuildId;
        if (!string.Equals(ping.ReleaseBuildId, expectedBuildId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                B4LF("Loc.B4.Calibration.BuildMismatch", $"检测到不同发行构建的后台：Service={ping.ReleaseBuildId}，GUI={expectedBuildId}。请正常退出旧后台后重新启动当前版本。"));
        }

        string requiredCapability = _isWireless
            ? WirelessGuidedCaptureCapability
            : WiredGuidedCaptureCapability;
        bool guidedSupported = ping.Capabilities?.Any(
            capability => string.Equals(capability, requiredCapability, StringComparison.Ordinal)) == true;
        if (!guidedSupported)
        {
            throw new InvalidOperationException(
                B4LF("Loc.B4.Calibration.CapabilityMissing", $"当前后台未发布{(_isWireless ? "2.4G" : B4L("Loc.B4.Connection.Wired", "有线"))} Guided 硬件校准能力；请确认 GUI 与 Service 来自同一发行构建。"));
        }
    }

    private void CompleteCommittedFlow(string message, string detail)
    {
        _committed = true;
        _sessionId = Guid.Empty;
        CapturePanel.Visibility = Visibility.Collapsed;
        CompletePanel.Visibility = Visibility.Visible;
        CompleteBodyText.Text = message;
        CompleteFingerprintText.Text = detail;
    }

    private async Task CompleteUnknownCommitFlowAsync(string transportError)
    {
        // Outcome is deliberately classified as UNKNOWN, not failure. Disposing the dedicated
        // owner pipe is safe in both possible worlds: an uncommitted Service session is cancelled
        // by the Host finally block, while a durably committed session has already released owner
        // identity and remains authoritative for reconciliation after restart.
        _sessionId = Guid.Empty;
        _flowCts?.Cancel();
        _flowCts?.Dispose();
        _flowCts = null;
        if (_sessionClient is not null)
        {
            try { await _sessionClient.DisposeAsync(); } catch { }
            _sessionClient = null;
        }

        CapturePanel.Visibility = Visibility.Collapsed;
        CompletePanel.Visibility = Visibility.Collapsed;
        IntroPanel.Visibility = Visibility.Visible;
        IntroTitleText.Text = B4L("Loc.B4.Calibration.CommitUnknownTitle", "提交结果待确认");
        string connectionLabel = _isWireless ? "2.4G" : B4L("Loc.B4.Connection.Wired", "有线");
        IntroStatusText.Text = B4LF(
            "Loc.B4.Calibration.CommitUnknownBody",
            $"后台提交响应已中断，重新连接后仍无法确认本次 Calibration Authority。这不等于提交失败，也不能安全地在当前窗口立即重试。请关闭窗口，完整退出并重新打开程序，然后查看当前{connectionLabel}硬件校准状态。") +
            (string.IsNullOrWhiteSpace(transportError)
                ? string.Empty
                : B4LF("Loc.B4.Calibration.RawError", $"\n\n原始错误：{B4Detail(transportError)}"));
        StartButton.Content = B4L("Loc.B4.Calibration.RestartToConfirm", "请重启程序后确认");
        StartButton.IsEnabled = false;
        CancelCaptureButton.IsEnabled = false;
    }

    private void UpdateCapture(CaptureView snapshot)
    {
        int poseIndex = Math.Clamp(snapshot.CurrentPoseIndex, 1, PoseGuides.Length);
        PoseGuide guide = PoseGuides[poseIndex - 1];
        PoseTitleText.Text = guide.Title;
        PoseInstructionText.Text = guide.Instruction;
        PoseGlyphText.Text = guide.Glyph;
        PoseCounterText.Text = B4LF("Loc.B4.Calibration.PoseCounter", $"姿势 {poseIndex} / {PoseGuides.Length} · 已完成 {snapshot.AcceptedPoseCount}");
        bool stabilityActive = snapshot.Stage == CaptureStage.WaitingForStability;
        bool stabilityMeasured = stabilityActive && snapshot.StabilityDeviationAvailable;
        bool currentViolation = stabilityMeasured &&
                                snapshot.StabilityDeviationG > snapshot.StabilityLimitG;
        if (currentViolation)
        {
            DeviationValueText.Text = $"{snapshot.StabilityDeviationG:F4} g / {snapshot.StabilityLimitG:F3} g";
            DeviationValueText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            StabilityProgressBar.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }
        else if (stabilityMeasured)
        {
            DeviationValueText.Text = $"{snapshot.StabilityDeviationG:F4} g / {snapshot.StabilityLimitG:F3} g";
            DeviationValueText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            StabilityProgressBar.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        }
        else
        {
            DeviationValueText.Text = $"— / {snapshot.StabilityLimitG:F3} g";
            DeviationValueText.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
            StabilityProgressBar.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
        }
        CaptureStatusText.Text = stabilityActive
            ? B4L("Loc.B2.WirelessHardwareCalibrationDialog.014", "等待稳定……")
            : snapshot.Stage == CaptureStage.WaitingForMovement
                ? B4L("Loc.R1.Calibration.MoveBody", "请先移动到下一个明显不同的姿势。")
                : B4Detail(snapshot.Message);
        StageBadgeText.Text = snapshot.Stage switch
        {
            CaptureStage.WaitingForMovement => B4L("Loc.B4.Calibration.Stage.Move", "请移动姿势"),
            CaptureStage.WaitingForStability => B4L("Loc.B4.Calibration.Stage.Stable", "等待稳定"),
            CaptureStage.ReadyToCommit => B4L("Loc.B4.Calibration.Stage.Ready", "采集完成"),
            CaptureStage.Completed => B4L("Loc.B4.Calibration.Stage.Completed", "已完成"),
            _ => B4L("Loc.B4.Calibration.Stage.Calibrating", "校准中")
        };
        double progress = Math.Clamp(snapshot.StabilityProgress, 0.0, 1.0);
        StabilityProgressBar.Value = progress * 100.0;
        int completedSteps = Math.Clamp((int)Math.Round(progress * 6.0), 0, 6);
        ProgressText.Text = $"{completedSteps} / 6";
    }

    private async void CancelCapture_Click(object sender, RoutedEventArgs e)
    {
        await CancelActiveCaptureAndCloseAsync();
    }

    private void Complete_Click(object sender, RoutedEventArgs e)
    {
        _closeAfterCancel = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_committed || _sessionId == Guid.Empty)
        {
            _closeAfterCancel = true;
            return;
        }

        // The final persistence request is intentionally non-cancellable from the window.
        // Closing here could turn an already-committed transaction into an ambiguous UI result.
        if (_commitInProgress)
        {
            e.Cancel = true;
            return;
        }

        if (_closingCleanupStarted)
        {
            e.Cancel = true;
            return;
        }

        e.Cancel = true;
        _closingCleanupStarted = true;
        _closeAfterCancel = true;
        await CancelActiveCaptureAsync();
        Close();
    }

    private async Task CancelActiveCaptureAndCloseAsync()
    {
        if (_commitInProgress)
            return;

        _closeAfterCancel = true;
        if (_sessionId != Guid.Empty)
        {
            await CancelActiveCaptureAsync();
        }
        Close();
    }

    private async Task CancelActiveCaptureAsync()
    {
        Guid sessionId = _sessionId;
        _sessionId = Guid.Empty;
        _flowCts?.Cancel();
        D10PipeClient? client = _sessionClient;
        if (client is null || sessionId == Guid.Empty)
            return;

        using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            if (_isWireless)
                await client.CancelWirelessAccelCalibrationCaptureAsync(sessionId, cleanupTimeout.Token);
            else
                await client.CancelWiredAccelCalibrationCaptureAsync(sessionId, cleanupTimeout.Token);
        }
        catch
        {
            // Owner-pipe disposal below is the final fail-safe. The Service finally block
            // tears down the exact session owned by this pipe and stale GUIDs cannot stop a new session.
        }
    }

    private async Task ResetFailedFlowAsync()
    {
        await CancelActiveCaptureAsync();
        _flowCts?.Dispose();
        _flowCts = null;
        if (_sessionClient is not null)
        {
            try { await _sessionClient.DisposeAsync(); } catch { }
            _sessionClient = null;
        }
    }

    private void ShowFailure(string message)
    {
        CapturePanel.Visibility = Visibility.Collapsed;
        CompletePanel.Visibility = Visibility.Collapsed;
        IntroPanel.Visibility = Visibility.Visible;
        IntroTitleText.Text = B4L("Loc.B4.Calibration.FailureTitle", "硬件校准未完成");
        IntroStatusText.Text = string.IsNullOrWhiteSpace(message)
            ? B4L("Loc.B4.Calibration.FailureBody", "本次校准没有写入新的硬件尺子。")
            : B4Detail(message);
        StartButton.Content = _recalibration
            ? B4L("Loc.B4.Calibration.RestartRecalibration", "重新开始校准")
            : B4L("Loc.B4.Calibration.Restart", "重新开始");
        StartButton.IsEnabled = true;
    }

    private async void Window_Closed(object? sender, EventArgs e)
    {
        _flowCts?.Cancel();
        _flowCts?.Dispose();
        _flowCts = null;
        if (_sessionClient is not null)
        {
            try { await _sessionClient.DisposeAsync(); } catch { }
            _sessionClient = null;
        }
    }

    private enum CaptureStage
    {
        WaitingForStability,
        WaitingForMovement,
        ReadyToCommit,
        Completed,
        Cancelled,
        Interrupted,
        Failed
    }

    private sealed record CaptureView(
        Guid SessionId,
        CaptureStage Stage,
        int CurrentPoseIndex,
        int AcceptedPoseCount,
        double StabilityProgress,
        bool StabilityDeviationAvailable,
        double StabilityDeviationG,
        double StabilityLimitG,
        long StabilityResetSequence,
        double LastViolationDeviationG,
        bool MovementRequired,
        string Message,
        bool ReadyToCommit)
    {
        internal static CaptureView From(WirelessAccelCalibrationCaptureSnapshot value) => new(
            value.SessionId, (CaptureStage)(int)value.Stage, value.CurrentPoseIndex, value.AcceptedPoseCount,
            value.StabilityProgress, value.StabilityDeviationAvailable, value.StabilityDeviationG, value.StabilityLimitG,
            value.StabilityResetSequence, value.LastViolationDeviationG, value.MovementRequired, value.Message, value.ReadyToCommit);

        internal static CaptureView From(WiredAccelCalibrationCaptureSnapshot value) => new(
            value.SessionId, (CaptureStage)(int)value.Stage, value.CurrentPoseIndex, value.AcceptedPoseCount,
            value.StabilityProgress, value.StabilityDeviationAvailable, value.StabilityDeviationG, value.StabilityLimitG,
            value.StabilityResetSequence, value.LastViolationDeviationG, value.MovementRequired, value.Message, value.ReadyToCommit);
    }

    private sealed record CommitView(bool Accepted, string Fingerprint, Guid AuthorityId, string Message);

    private sealed record PoseGuide(
        string TitleKey,
        string TitleFallback,
        string InstructionKey,
        string InstructionFallback,
        string Glyph)
    {
        public string Title => B4L(TitleKey, TitleFallback);
        public string Instruction => B4L(InstructionKey, InstructionFallback);
    }

    private static string B4L(string key, string fallback) => LocalizationService.GetText(key, fallback);
    private static string B4LF(string key, FormattableString fallback) => LocalizationService.FormatText(key, fallback);
    private static string B4Detail(string? raw) => LocalizationService.UserFacingDetail(
        raw,
        "Loc.B4.RawDetail.Generic",
        "详细信息请查看诊断或日志中的原始记录。");
}
