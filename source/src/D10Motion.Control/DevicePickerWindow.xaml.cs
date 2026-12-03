// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using D10MotionControl.Infrastructure;

namespace D10MotionControl;

/// <summary>
/// Multi-controller home screen: one card per connected controller. Clicking a card opens a
/// PadLab window bound to that controller (its own Service, virtual pad, profile and gyro).
/// </summary>
public partial class DevicePickerWindow : Window
{
    private readonly bool _english;
    private readonly bool _dark;
    private readonly DispatcherTimer _refreshTimer;
    private string _signature = string.Empty;
    private bool _refreshing;

    /// <summary>Opens the list exactly where the device window was, so going back feels like a tab.</summary>
    public void PlaceAt(Rect bounds)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = Math.Max(MinWidth, bounds.Width);
        Height = Math.Max(MinHeight, bounds.Height);
    }

    public DevicePickerWindow(bool english, bool dark)
    {
        _english = english;
        _dark = dark;
        InitializeComponent();
        SubtitleText.Text = T("Multi-controller", "多手柄");
        HeaderText.Text = T("DEVICES", "设备");
        EmptyTitle.Text = T("No controller found", "未检测到手柄");
        EmptyBody.Text = T(
            "Connect a D10 by USB, with its 2.4 GHz receiver, or in Switch mode. The list updates by itself.",
            "通过 USB、2.4G 接收器或 Switch 模式连接 D10，列表会自动刷新。");
        FooterText.Text = T(
            "Each controller gets its own virtual pad, profile, calibration and gyro.",
            "每个手柄拥有独立的虚拟手柄、配置、校准和体感。");
        DeviceSetupButton.Content = T("Device Setup", "设备设置");

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        Loaded += async (_, _) =>
        {
            await RefreshAsync();
            _refreshTimer.Start();
        };
        Closed += (_, _) => _refreshTimer.Stop();
        SourceInitialized += (_, _) => ApplyTitleBarTheme();
    }

    private string T(string english, string chinese) => _english ? english : chinese;

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            bool english = _english;
            IReadOnlyList<PickerDevice> devices = await Task.Run(() => DeviceCatalog.Enumerate(english));
            string signature = string.Join("|", devices.Select(x =>
                x.InstanceId + ":" + x.State + ":" + x.Battery?.Level + ":" + x.Battery?.Charging));
            if (signature == _signature)
            {
                return;
            }

            _signature = signature;
            CardsPanel.Children.Clear();
            foreach (PickerDevice device in devices)
            {
                CardsPanel.Children.Add(BuildCard(device));
            }

            EmptyPanel.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _refreshing = false;
        }
    }

    private FrameworkElement BuildCard(PickerDevice device)
    {
        var card = new Border
        {
            Width = 236,
            Height = 300,
            Margin = new Thickness(8),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(16),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = device.InstanceId
        };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBackground");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        (string stateText, string stateBrush) = device.State switch
        {
            PickerDeviceState.Open => (T("OPEN", "已打开"), "PrimaryBrush"),
            PickerDeviceState.Ready => (T("READY", "就绪"), "SuccessBrush"),
            _ => (T("SETUP NEEDED", "需要设置"), "WarningBrush")
        };

        var header = new DockPanel { LastChildFill = false };
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, stateBrush);
        var stateLabel = new TextBlock { Text = stateText, FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        stateLabel.SetResourceReference(TextBlock.ForegroundProperty, stateBrush);
        DockPanel.SetDock(dot, Dock.Left);
        DockPanel.SetDock(stateLabel, Dock.Left);
        header.Children.Add(dot);
        header.Children.Add(stateLabel);
        header.Children.Add(BuildBadge(device.HasGyro ? T("Gyro", "体感") : T("No gyro", "无体感"), device.HasGyro));
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var image = new System.Windows.Controls.Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/Assets/ControllerFrontAlpha2.png")),
            Stretch = Stretch.Uniform,
            Margin = new Thickness(4, 14, 4, 10),
            Opacity = device.State == PickerDeviceState.NeedsSetup ? 0.55 : 1.0
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        Grid.SetRow(image, 1);
        root.Children.Add(image);

        var footer = new StackPanel();
        var name = new TextBlock { Text = device.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var connection = new TextBlock { Text = device.Connection, FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        connection.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        string actionText = device.State switch
        {
            PickerDeviceState.Open => T("Show window →", "显示窗口 →"),
            PickerDeviceState.Ready => T("Manage →", "管理 →"),
            _ => T("Run Device Setup →", "运行设备设置 →")
        };
        footer.Children.Add(name);
        footer.Children.Add(connection);
        if (device.Battery is { } battery)
        {
            var batteryText = new TextBlock
            {
                Text = FormatBattery(battery, _english),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 6, 0, 0)
            };
            batteryText.SetResourceReference(
                TextBlock.ForegroundProperty,
                battery.Level <= D10Motion.Protocol.Ipc.BatteryLevel.Critical ? "DangerBrush" : "SuccessBrush");
            footer.Children.Add(batteryText);
        }

        var action = new TextBlock { Text = actionText, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) };
        action.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        footer.Children.Add(action);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        card.Child = root;
        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "PrimaryBrush");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        card.MouseLeftButtonUp += (_, _) => OnCardClick(device);
        return card;
    }

    internal static string FormatBattery(D10Motion.Protocol.Ipc.BatteryStatus battery, bool english = true) =>
        (english ? "Battery " : "电量 ") + battery.Percent + "%" + (battery.Charging ? (english ? " · charging" : " · 充电中") : string.Empty);

    private FrameworkElement BuildBadge(string text, bool positive)
    {
        var badge = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2, 8, 2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        badge.SetResourceReference(Border.BackgroundProperty, positive ? "SuccessBackgroundBrush" : "InsetBrush");
        badge.SetResourceReference(Border.BorderBrushProperty, positive ? "SuccessBorderBrush" : "BorderBrush");
        var label = new TextBlock { Text = text, FontSize = 11 };
        label.SetResourceReference(TextBlock.ForegroundProperty, positive ? "SuccessBrush" : "MutedBrush");
        badge.Child = label;
        DockPanel.SetDock(badge, Dock.Right);
        return badge;
    }

    private void OnCardClick(PickerDevice device)
    {
        if (device.State == PickerDeviceState.NeedsSetup)
        {
            LaunchDeviceSetup(device.InstanceId);
            return;
        }

        if (!DeviceCatalog.LaunchDeviceWindow(device.InstanceId, out string error))
        {
            System.Windows.MessageBox.Show(this, error, "PadLab", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Switch to the device window instead of stacking another window on top.
        Close();
    }

    private void OnDeviceSetupClick(object sender, RoutedEventArgs e) => LaunchDeviceSetup(null);

    private void LaunchDeviceSetup(string? targetInstanceId)
    {
        DeviceSetupLaunchResult launch = new V5DeviceSetupRoute().LaunchIntegrated(
            languageCode: _english ? "en" : "zh-CN",
            darkMode: _dark,
            setupTargetInstanceId: targetInstanceId);
        if (!launch.Success)
        {
            System.Windows.MessageBox.Show(this, launch.Error, "PadLab", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Device Setup reopens PadLab (and so this picker) when it finishes.
        Close();
    }

    private void ApplyTitleBarTheme()
    {
        try
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            int value = _dark ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, 20, ref value, sizeof(int));
        }
        catch
        {
            // Older Windows builds keep the default title bar.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
