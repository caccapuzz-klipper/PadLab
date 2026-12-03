// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Windows;
using D10MotionControl.Infrastructure;
using D10MotionControl.Localization;

using PadLab.Presentation;

namespace D10MotionControl.Dialogs;

public partial class EmergencyToolboxDialog : DialogWindowBase
{
    private readonly EmergencyToolboxLauncher _launcher = new();
    private readonly Func<EmergencyRuntimeObservation> _getRuntimeObservation;
    private readonly Func<string, Task<bool>> _handoffRestore;
    private readonly CancellationToken _applicationLifetime;
    private EmergencyDiagnosticResult? _lastDiagnostic;
    private bool _busy;

    public EmergencyToolboxDialog(
        Func<EmergencyRuntimeObservation> getRuntimeObservation,
        Func<string, Task<bool>> handoffRestore,
        CancellationToken applicationLifetime)
    {
        InitializeComponent();
        _getRuntimeObservation = getRuntimeObservation;
        _handoffRestore = handoffRestore;
        _applicationLifetime = applicationLifetime;
        Closing += OnDialogClosing;
    }

    private async void Detect_Click(object sender, RoutedEventArgs e) => await DetectAsync();

    private async Task DetectAsync()
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true, B4L("Loc.B4.Emergency.Detecting", "正在检测 D10 驱动状态…"));
        try
        {
            _lastDiagnostic = await _launcher.DetectAsync(
                _getRuntimeObservation(),
                _applicationLifetime);
            ApplyDiagnostic(_lastDiagnostic);
        }
        catch (OperationCanceledException) when (_applicationLifetime.IsCancellationRequested)
        {
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Recover24G_Click(object sender, RoutedEventArgs e) =>
        await RecoverAsync(EmergencyConnectionKind.Receiver24G);

    private async void RecoverWired_Click(object sender, RoutedEventArgs e) =>
        await RecoverAsync(EmergencyConnectionKind.Wired);

    private async Task RecoverAsync(EmergencyConnectionKind expectedConnection)
    {
        if (_busy || _lastDiagnostic is null || string.IsNullOrWhiteSpace(_lastDiagnostic.InstanceId))
        {
            return;
        }

        bool allowed = expectedConnection == EmergencyConnectionKind.Receiver24G
            ? _lastDiagnostic.CanRecover24G
            : _lastDiagnostic.CanRecoverWired;
        if (!allowed)
        {
            return;
        }

        string label = ConnectionLabel(expectedConnection);
        bool confirmation = ConfirmationDialog.ShowWarning(
            this,
            B4L("Loc.B4.Emergency.Confirm.Title", "确认强制恢复"),
            B4LF("Loc.B4.Emergency.Confirm.Message", $"将通过 PadLab 设备设置，把当前 {label} 连接对应的设备恢复到 Windows 官方驱动模式。\n\n恢复过程不会修改固件。Windows 可能要求重新启动。\n\n是否继续？"),
            B4L("Loc.B4.Emergency.Confirm.Continue", "继续恢复"));
        if (!confirmation)
        {
            return;
        }

        string instanceId = _lastDiagnostic.InstanceId;
        Close();
        _ = await _handoffRestore(instanceId);
    }

    private static (string Connection, string Driver, string Status, string Detail) LocalizeDiagnostic(EmergencyDiagnosticResult result)
    {
        string connection = result.ConnectionKind switch
        {
            EmergencyConnectionKind.Wired => B4L("Loc.B4.Connection.Wired", "有线"),
            EmergencyConnectionKind.Receiver24G => B4L("Loc.B4.Connection.Wireless", "2.4G"),
            EmergencyConnectionKind.Ambiguous => B4L("Loc.B4.Emergency.Connection.Multiple", "同时连接了多个 D10 路径"),
            EmergencyConnectionKind.None => B4L("Loc.B4.Emergency.Connection.None", "未检测到 D10"),
            _ => B4L("Loc.B4.Emergency.Connection.Unknown", "未知 D10 实例")
        };
        string driver = string.IsNullOrWhiteSpace(result.DriverText)
            ? B4L("Loc.B4.Emergency.Driver.Unknown", "未知")
            : result.DriverText;

        return result.PresentationKind switch
        {
            EmergencyDiagnosticPresentationKind.NoDevice => (connection, driver,
                B4L("Loc.B4.Emergency.Diagnostic.NoDevice.Status", "请连接有线或 2.4G 接收器后重新检测"),
                B4L("Loc.B4.Emergency.Diagnostic.NoDevice.Detail", "为避免选错设备，检测和恢复时只能保留一种连接。")),
            EmergencyDiagnosticPresentationKind.DeviceSetupRequired => (connection, driver,
                B4L("Loc.V5.DeviceSetup.Required", "设备驱动状态需要通过“设备模式设置”完成收口。"),
                B4L("Loc.V5.DeviceSetup.Required", "设备驱动状态需要通过“设备模式设置”完成收口。")),
            EmergencyDiagnosticPresentationKind.Ambiguous => (connection,
                B4L("Loc.B4.Emergency.Driver.Unsafe", "无法安全判定"),
                B4L("Loc.B4.Emergency.Diagnostic.Ambiguous.Status", "恢复按钮已锁定"),
                B4L("Loc.R6.Emergency.Ambiguous.Detail", "检测到多个可能的目标；请只保留当前需要处理的一种连接。")),
            EmergencyDiagnosticPresentationKind.UnknownHealth => (connection, driver,
                B4L("Loc.B4.Emergency.Diagnostic.UnknownHealth.Status", "无法读取设备健康状态"),
                B4Detail(result.DetailText)),
            EmergencyDiagnosticPresentationKind.DeviceProblem => (connection, driver,
                B4LF("Loc.R6.Emergency.DeviceProblem.Status", $"Windows 报告设备错误代码 {result.ProblemCode}"),
                B4Detail(result.DetailText)),
            EmergencyDiagnosticPresentationKind.P0UHealthy => (connection, driver,
                B4L("Loc.B4.Emergency.Diagnostic.P0UHealthy.Status", "P0U 用户态接管正常"),
                B4LF("Loc.B4.Emergency.Diagnostic.P0UHealthy.Detail", $"当前{connection}连接由 P0U 正常接管，无需恢复。")),
            EmergencyDiagnosticPresentationKind.P0UFaulted => (connection, driver,
                B4L("Loc.B4.Emergency.Diagnostic.P0UFaulted.Status", "WinUSB 已绑定，但 P0U 未正常接管"),
                B4L("Loc.B4.Emergency.Diagnostic.P0UFaulted.Detail", "设备被留在 WinUSB，而 P0U 后台未正常工作。可强制恢复 Windows 官方 xusb22。")),
            EmergencyDiagnosticPresentationKind.OfficialHealthy => (connection, driver,
                B4L("Loc.B4.Emergency.Diagnostic.OfficialHealthy.Status", "Windows 官方驱动运行正常"),
                B4L("Loc.B4.Emergency.Diagnostic.OfficialHealthy.Detail", "设备当前未报告异常，无需强制恢复。")),
            EmergencyDiagnosticPresentationKind.UnsupportedDriver => (connection, driver,
                B4L("Loc.B4.Emergency.Diagnostic.Unsupported.Status", "不受支持的驱动状态"),
                B4Detail(result.DetailText)),
            _ => (connection, driver,
                B4L("Loc.B4.Emergency.Diagnostic.Failed.Status", "无法完成只读检测"),
                B4Detail(result.Error))
        };
    }

    private static string ConnectionLabel(EmergencyConnectionKind connection) => connection == EmergencyConnectionKind.Receiver24G
        ? B4L("Loc.B4.Connection.Wireless", "2.4G")
        : B4L("Loc.B4.Connection.Wired", "有线");

    private static string B4L(string key, string fallback) => LocalizationService.GetText(key, fallback);
    private static string B4LF(string key, FormattableString fallback) => LocalizationService.FormatText(key, fallback);
    private static string B4Detail(string? raw) => LocalizationService.UserFacingDetail(
        raw,
        "Loc.B4.RawDetail.Generic",
        "详细信息请查看诊断或日志中的原始记录。");

    private void ApplyDiagnostic(EmergencyDiagnosticResult result)
    {
        (string connection, string driver, string status, string detail) = LocalizeDiagnostic(result);
        ConnectionValueText.Text = connection;
        DriverValueText.Text = driver;
        DeviceStatusValueText.Text = status;
        DetailValueText.Text = detail;
        Recover24GButton.IsEnabled = result.CanRecover24G;
        RecoverWiredButton.IsEnabled = result.CanRecoverWired;

        switch (result.HealthState)
        {
            case EmergencyHealthState.Healthy:
                DetectionStatusBorder.Background = ThemePalette.Brush("SuccessBackgroundBrush");
                DetectionStatusBorder.BorderBrush = ThemePalette.Brush("SuccessBorderBrush");
                DetectionStatusDot.Fill = ThemePalette.Brush("SuccessBrush");
                DetectionStatusText.Foreground = ThemePalette.Brush("SuccessBrush");
                DetectionStatusText.Text = B4L("Loc.B4.Emergency.Status.Healthy", "当前驱动状态正常");
                break;
            case EmergencyHealthState.Faulted:
                ShowFaultStatus(result.ConnectionKind == EmergencyConnectionKind.Ambiguous
                    ? B4L("Loc.B4.Emergency.Status.Ambiguous", "连接状态不安全，请只保留一种连接")
                    : B4L("Loc.B4.Emergency.Status.Faulted", "检测到驱动异常"));
                break;
            default:
                DetectionStatusBorder.Background = ThemePalette.Brush("InsetBrush");
                DetectionStatusBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderBrush");
                DetectionStatusDot.Fill = ThemePalette.Brush("DisabledBrush");
                DetectionStatusText.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
                DetectionStatusText.Text = result.PresentationKind == EmergencyDiagnosticPresentationKind.DeviceSetupRequired
                    ? B4L("Loc.V5.DeviceSetup.Required", "设备驱动状态需要通过“设备模式设置”完成收口。")
                    : B4L("Loc.B4.Emergency.Status.NoDevice", "未检测到可检查的 D10");
                break;
        }
    }

    private void ShowFaultStatus(string text)
    {
        DetectionStatusBorder.Background = ThemePalette.Brush("DangerBannerBackgroundBrush");
        DetectionStatusBorder.BorderBrush = ThemePalette.Brush("DangerBannerBorderBrush");
        DetectionStatusDot.Fill = ThemePalette.Brush("DangerBrush");
        DetectionStatusText.Foreground = ThemePalette.Brush("DangerBrush");
        DetectionStatusText.Text = text;
    }

    private void SetBusy(bool busy, string? statusText = null)
    {
        _busy = busy;
        DetectButton.IsEnabled = !busy;
        if (busy)
        {
            Recover24GButton.IsEnabled = false;
            RecoverWiredButton.IsEnabled = false;
            DetectionStatusBorder.Background = ThemePalette.Brush("InsetBrush");
            DetectionStatusBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderBrush");
            DetectionStatusDot.Fill = ThemePalette.Brush("PrimaryBrush");
            DetectionStatusText.Foreground = (System.Windows.Media.Brush)FindResource("TextBrush");
            DetectionStatusText.Text = statusText ?? B4L("Loc.B4.Emergency.Processing", "正在处理…");
        }
        else if (_lastDiagnostic is not null)
        {
            Recover24GButton.IsEnabled = _lastDiagnostic.CanRecover24G;
            RecoverWiredButton.IsEnabled = _lastDiagnostic.CanRecoverWired;
        }
    }


    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy)
        {
            Close();
        }
    }

    private void OnDialogClosing(object? sender, CancelEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
        }
    }
}
