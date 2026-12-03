// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;
using D10MotionControl.Localization;
using D10MotionControl.ViewModels;
using Button = System.Windows.Controls.Button;
using Border = System.Windows.Controls.Border;
using DockPanel = System.Windows.Controls.DockPanel;
using CheckBox = System.Windows.Controls.CheckBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using StackPanel = System.Windows.Controls.StackPanel;
using WrapPanel = System.Windows.Controls.WrapPanel;
using TextBlock = System.Windows.Controls.TextBlock;
using Canvas = System.Windows.Controls.Canvas;
using Grid = System.Windows.Controls.Grid;
using ColumnDefinition = System.Windows.Controls.ColumnDefinition;
using ProgressBar = System.Windows.Controls.ProgressBar;
using Orientation = System.Windows.Controls.Orientation;
using ToolTipService = System.Windows.Controls.ToolTipService;
using Point = System.Windows.Point;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Key = System.Windows.Input.Key;

namespace D10MotionControl;

public partial class MainWindow
{
    private readonly List<Action<RumbleTuning>> _vibrationRefresh = new();
    private readonly List<(ProgressBar Bar, TextBlock Value)> _vibrationMeters = new();
    private bool _vibrationInitialized, _vibrationRefreshing, _vibrationTesting;
    private double _vibrationTestPercent = 50;
    private static string VibrationKey(string key) => "Loc.Rumble." + key;
    private static string VT(string key, string fallback) => LocalizationService.GetText(VibrationKey(key), fallback);
    private RumbleTuning CurrentRumble => _viewModel.InputMapping.Rumble;
    private bool EditingLeftMotor => VibrationLeftTab.IsChecked == true;
    private RumbleMotorTuning EditingMotor(RumbleTuning t) => EditingLeftMotor ? t.Left : t.Right;

    private void InitializeVibrationPage()
    {
        AddVibrationToggle(VibrationMasterControls, "Game", t => t.GameEnabled, (t,v) => t with { GameEnabled = v });
        AddVibrationNumber(VibrationMasterControls, "Master", t => t.MasterPercent, (t,v) => t with { MasterPercent = v }, _ => (0,100));
        AddVibrationToggle(VibrationMotorControls, "MotorEnabled", t => EditingMotor(t).Enabled,
            (t,v) => EditingLeftMotor ? t with { Left = t.Left with { Enabled = v } } : t with { Right = t.Right with { Enabled = v } });
        AddVibrationToggle(VibrationShortcutControls, "Shortcut", t => t.ShortcutEnabled, (t,v) => t with { ShortcutEnabled = v });
        AddVibrationNumber(VibrationShortcutControls, "ShortcutGain", t => t.ShortcutPercent, (t,v) => t with { ShortcutPercent = v }, _ => (0,200));
        var link = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
        link.SetResourceReference(CheckBox.ContentProperty, VibrationKey("Link"));
        VibrationHelp(link, "LinkHelp");
        VibrationLinkControls.Children.Add(link);
        _vibrationRefresh.Add(t => link.IsChecked = t.LinkMotors);
        link.Checked += (_,_) => EditVibration(CurrentRumble with { LinkMotors = true }, true);
        link.Unchecked += (_,_) => EditVibration(CurrentRumble with { LinkMotors = false }, true);
        foreach (var preset in new[] { ("Linear",25.0,50.0,75.0), ("Soft",10.0,30.0,60.0), ("Boost",40.0,70.0,90.0) })
        {
            var button = new Button { Style = (Style)FindResource("ButtonBaseStyle"), MinWidth = 0, MinHeight = 30, Padding = new Thickness(10,4,10,4), FontSize = 12, Margin = new Thickness(0,0,6,4) };
            button.SetResourceReference(Button.ContentProperty, VibrationKey(preset.Item1));
            button.Click += (_,_) => EditVibration(ChangeMotor(CurrentRumble, EditingLeftMotor,
                m => m with { Node25 = preset.Item2, Node50 = preset.Item3, Node75 = preset.Item4 }), true);
            VibrationPresets.Children.Add(button);
        }
        AddVibrationMotorNumber(VibrationAdvancedFields, "Node25", _ => EditingLeftMotor, m => m.Node25, (m,v) => m with { Node25 = v }, m => (0,m.Node50));
        AddVibrationMotorNumber(VibrationAdvancedFields, "Node50", _ => EditingLeftMotor, m => m.Node50, (m,v) => m with { Node50 = v }, m => (m.Node25,m.Node75));
        AddVibrationMotorNumber(VibrationAdvancedFields, "Node75", _ => EditingLeftMotor, m => m.Node75, (m,v) => m with { Node75 = v }, m => (m.Node50,100));
        AddVibrationMotorNumber(VibrationAdvancedFields, "Minimum", _ => EditingLeftMotor, m => m.MinimumPercent, (m,v) => m with { MinimumPercent = v }, m => (0,m.MaximumPercent));
        AddVibrationMotorNumber(VibrationAdvancedFields, "Maximum", _ => EditingLeftMotor, m => m.MaximumPercent, (m,v) => m with { MaximumPercent = v }, m => (m.MinimumPercent,100));
        foreach (string side in new[] { "Left", "Right" })
        {
            var heading = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,6,0,2) };
            heading.SetResourceReference(TextBlock.TextProperty, VibrationKey(side));
            VibrationPreviewControls.Children.Add(heading);
            AddVibrationMeter("Request", false);
            AddVibrationMeter("Sent", true);
        }
        AddVibrationNumber(VibrationTestControls, "TestIntensity", _ => _vibrationTestPercent, (t,v) => { _vibrationTestPercent = v; return t; }, _ => (0,100));
        _viewModel.InputMapping.PropertyChanged += (_,e) => { if (e.PropertyName == nameof(InputMappingViewModel.Rumble)) RefreshVibrationEditors(); };
        _vibrationInitialized = true;
        RefreshVibrationEditors();
        RefreshVibrationPreview();
    }

    private static void VibrationHelp(FrameworkElement element, string key)
    {
        element.SetResourceReference(FrameworkElement.ToolTipProperty, VibrationKey(key));
        ToolTipService.SetInitialShowDelay(element,300);
        ToolTipService.SetShowDuration(element,int.MaxValue);
        ToolTipService.SetBetweenShowDelay(element,100);
    }

    private void AddVibrationToggle(StackPanel panel, string key, Func<RumbleTuning,bool> read, Func<RumbleTuning,bool,RumbleTuning> change)
    {
        var grid = new Grid { Margin = new Thickness(0,6,0,2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(TextBlock.TextProperty,VibrationKey(key));
        var toggle = new ToggleButton { Style = (Style)FindResource("MappingModeSwitchStyle") };
        Grid.SetColumn(toggle,1); grid.Children.Add(title); grid.Children.Add(toggle); panel.Children.Add(grid);
        _vibrationRefresh.Add(t => toggle.IsChecked = read(t));
        toggle.Checked += (_,_) => EditVibration(change(CurrentRumble,true),true);
        toggle.Unchecked += (_,_) => EditVibration(change(CurrentRumble,false),true);
    }

    private void AddVibrationNumber(StackPanel panel, string key, Func<RumbleTuning,double> read,
        Func<RumbleTuning,double,RumbleTuning> change, Func<RumbleTuning,(double Min,double Max)> bounds)
    {
        var row = new Grid { Margin = new Thickness(0,3,0,3) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        var label = new DockPanel { Background = System.Windows.Media.Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, LastChildFill = true };
        if (key is "Master" or "Minimum" or "Maximum" or "ShortcutGain" or "TestIntensity")
        {
            var mark = new TextBlock { Text = "?", FontSize = 11, Margin = new Thickness(2,0,5,0), VerticalAlignment = VerticalAlignment.Center };
            mark.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
            DockPanel.SetDock(mark,System.Windows.Controls.Dock.Right); label.Children.Add(mark);
            VibrationHelp(label,key+"Help");
        }
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,4,0) };
        title.SetResourceReference(TextBlock.TextProperty,VibrationKey(key));
        label.Children.Add(title); row.Children.Add(label);
        var slider = new Slider { Minimum = 0, Maximum = 200, TickFrequency = .1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, SmallChange = .1, LargeChange = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4,0,4,0) };
        var input = new TextBox { Style = (Style)FindResource("MotionNumericInputStyle"), Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4,0,4,0), TextAlignment = TextAlignment.Right, Margin = new Thickness(3,0,0,0) };
        var valueBox = new DockPanel { LastChildFill = true };
        var unit = new TextBlock { Text = "%", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3,0,0,0), Style = (Style)FindResource("CaptionStyle") };
        DockPanel.SetDock(unit,System.Windows.Controls.Dock.Right); valueBox.Children.Add(unit); valueBox.Children.Add(input);
        Grid.SetColumn(slider,1); Grid.SetColumn(valueBox,2); row.Children.Add(slider); row.Children.Add(valueBox); panel.Children.Add(row);
        _vibrationRefresh.Add(t =>
        {
            var (min,max) = bounds(t);
            slider.Minimum = min; slider.Maximum = max; slider.Value = read(t);
            if (!input.IsKeyboardFocusWithin) input.Text = read(t).ToString("0.0",CultureInfo.CurrentCulture);
        });
        void Set(double value)
        {
            if (_vibrationRefreshing || !CanEditInputMapping) return;
            var t = CurrentRumble;
            var (min,max) = bounds(t);
            value = Math.Clamp(Math.Round(value,1,MidpointRounding.AwayFromZero),min,max);
            EditVibration(change(t,value));
            RefreshVibrationEditors();
        }
        slider.ValueChanged += (_,e) => Set(e.NewValue);
        void Commit()
        {
            if (_vibrationRefreshing) return;
            if (double.TryParse(input.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out double value) && double.IsFinite(value)) Set(value);
            input.Text = read(CurrentRumble).ToString("0.0",CultureInfo.CurrentCulture);
        }
        input.Tag = (Action)Commit;
        input.LostKeyboardFocus += (_,_) => Commit();
        input.PreviewKeyDown += (_,e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
    }

    private void AddVibrationMotorNumber(StackPanel panel,string key,Func<RumbleTuning,bool> left,Func<RumbleMotorTuning,double> read,
        Func<RumbleMotorTuning,double,RumbleMotorTuning> change,Func<RumbleMotorTuning,(double Min,double Max)> bounds)
    {
        RumbleMotorTuning Motor(RumbleTuning t) => left(t) ? t.Left : t.Right;
        AddVibrationNumber(panel,key,t => read(Motor(t)),(t,v) =>
        {
            var (min,max) = bounds(Motor(t));
            if (t.LinkMotors)
            {
                var other = bounds(left(t) ? t.Right : t.Left);
                min = Math.Max(min,other.Min); max = Math.Min(max,other.Max);
                if (min > max)
                {
                    VibrationEditStatus.SetResourceReference(TextBlock.TextProperty,VibrationKey("LinkConflict"));
                    return t;
                }
            }
            VibrationEditStatus.Text = string.Empty;
            return ChangeMotor(t,left(t),m => change(m,Math.Clamp(v,min,max)));
        },t => bounds(Motor(t)));
    }

    private static RumbleTuning ChangeMotor(RumbleTuning t,bool left,Func<RumbleMotorTuning,RumbleMotorTuning> change) => t with
    {
        Left = left || t.LinkMotors ? change(t.Left) : t.Left,
        Right = !left || t.LinkMotors ? change(t.Right) : t.Right
    };

    private void EditVibration(RumbleTuning next,bool immediately = false)
    {
        if (_vibrationRefreshing || !CanEditInputMapping || !_vibrationInitialized) return;
        _viewModel.InputMapping.EditRumble(next,immediately);
    }

    private void RefreshVibrationEditors()
    {
        if (!_vibrationInitialized) return;
        _vibrationRefreshing = true;
        try
        {
            foreach (var refresh in _vibrationRefresh) refresh(CurrentRumble);
            var m = EditingMotor(CurrentRumble);
            string key = (m.Node25,m.Node50,m.Node75) switch { (25,50,75) => "Linear", (10,30,60) => "Soft", (40,70,90) => "Boost", _ => "Custom" };
            VibrationPresetText.Text = VT("CurrentPreset","当前：") + VT(key,key);
            DrawVibrationCurve();
        }
        finally { _vibrationRefreshing = false; }
    }

    private void VibrationReset_Click(object sender,RoutedEventArgs e) => EditVibration(new RumbleTuning(),true);
    private void VibrationSide_Click(object sender,RoutedEventArgs e) => RefreshVibrationEditors();
    private void VibrationCurve_SizeChanged(object sender,SizeChangedEventArgs e) { if (_vibrationInitialized) DrawVibrationCurve(); }

    private void DrawVibrationCurve()
    {
        var c = VibrationCurvePlot;
        if (c.ActualWidth <= 60 || c.ActualHeight <= 28 || !c.IsVisible) return;
        c.Children.Clear();
        const double left = 37, top = 10;
        double width = c.ActualWidth - left - 20, height = c.ActualHeight - top - 26;
        double X(double n) => left + width*n/100;
        double Y(double n) => top + height*(1-n/100);
        void LineAt(double x1,double y1,double x2,double y2,string brush,bool dash = false)
        {
            var line = new Line { X1=x1,Y1=y1,X2=x2,Y2=y2,StrokeThickness=1 };
            line.SetResourceReference(Shape.StrokeProperty,brush);
            if (dash) line.StrokeDashArray = new DoubleCollection { 4,4 };
            c.Children.Add(line);
        }
        void Label(string text,double x,double y,TextAlignment alignment)
        {
            var t = new TextBlock { Text=text,FontSize=10,Width=32,TextAlignment=alignment,TextWrapping=TextWrapping.NoWrap };
            t.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
            Canvas.SetLeft(t,x); Canvas.SetTop(t,y); c.Children.Add(t);
        }
        for (int i=0;i<=100;i+=25)
        {
            LineAt(X(0),Y(i),X(100),Y(i),"PlotGridBrush"); LineAt(X(i),Y(0),X(i),Y(100),"PlotGridBrush");
            Label(i+"%",0,Y(i)-6,TextAlignment.Right); Label(i+"%",X(i)-16,Y(0)+3,TextAlignment.Center);
        }
        LineAt(X(0),Y(0),X(100),Y(100),"PlotOutlineBrush",true);
        var t = CurrentRumble; var motor = EditingMotor(t);
        void Curve(IEnumerable<Point> points,string brush,double thickness)
        {
            var poly = new Polyline { Points=new PointCollection(points),StrokeThickness=thickness };
            poly.SetResourceReference(Shape.StrokeProperty,brush); c.Children.Add(poly);
        }
        Curve(new[] {0,25,50,75,100}.Select(i => new Point(X(i),Y(motor.Curve(i)))),"PlotOutlineBrush",1.5);
        Curve(Enumerable.Range(0,256).Select(i => i*100.0/255).Select(i => new Point(X(i),Y(t.OutputPercent(motor,i)))),"PrimaryBrush",2);
        foreach (int i in new[] {25,50,75})
        {
            var dot = new Ellipse { Width=8,Height=8,StrokeThickness=1.5 };
            dot.SetResourceReference(Shape.FillProperty,"PanelBackground");dot.SetResourceReference(Shape.StrokeProperty,"PlotOutlineBrush");
            Canvas.SetLeft(dot,X(i)-4);Canvas.SetTop(dot,Y(motor.Curve(i))-4);c.Children.Add(dot);
        }
    }

    private void AddVibrationMeter(string key,bool output)
    {
        var row = new Grid { Margin = new Thickness(0,2,0,0) };
        row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
        var label = new TextBlock { Style=(Style)FindResource("CaptionStyle") }; label.SetResourceReference(TextBlock.TextProperty,VibrationKey(key));
        var value = new TextBlock { Style=(Style)FindResource("CaptionStyle"),Text="—" }; Grid.SetColumn(value,1);
        ToolTipService.SetInitialShowDelay(value,300);
        ToolTipService.SetShowDuration(value,int.MaxValue);
        ToolTipService.SetBetweenShowDelay(value,100);
        row.Children.Add(label);row.Children.Add(value);VibrationPreviewControls.Children.Add(row);
        var bar = new ProgressBar { Style=(Style)FindResource("D10ProgressBarStyle"),Minimum=0,Maximum=255,Height=8,Margin=new Thickness(0,3,0,3) };
        if (!output) bar.SetResourceReference(ProgressBar.ForegroundProperty,"MutedBrush");
        VibrationPreviewControls.Children.Add(bar);_vibrationMeters.Add((bar,value));
    }

    private void RefreshVibrationPreview()
    {
        if (!_vibrationInitialized || !_viewModel.IsVibrationPage) return;
        var live = _viewModel.VibrationPreview;
        bool ready = IsVibrationBridgeReady;
        string bridgeText = VT(ready ? "Connected" : "Unavailable", ready ? "震动桥已连接" : "震动桥不可用");
        if (VibrationBridgeText.Text != bridgeText) VibrationBridgeText.Text = bridgeText;
        string sourceText = ready ? VT("Source","输出来源：") + VT(live!.RumbleOutputSource switch { "Test" => "SourceTest", "Shortcut" => "SourceShortcut", _ => "SourceGame" }, "—") : "—";
        if (VibrationSourceText.Text != sourceText) VibrationSourceText.Text = sourceText;
        var values = ready ? new[] { live!.RumbleRequestedLarge,live!.RumbleLargeMotor,live!.RumbleRequestedSmall,live!.RumbleSmallMotor } : new byte[4];
        for (int i=0;i<4;i++)
        {
            var meter = _vibrationMeters[i];
            if (meter.Bar.Value != values[i]) meter.Bar.Value = values[i];
            string text = ready ? (values[i]*100.0/255).ToString("0.0",CultureInfo.CurrentCulture)+"%" : "—";
            if (meter.Value.Text != text) meter.Value.Text = text;
            string? detail = ready ? values[i]+" / 255" : null;
            if (!Equals(meter.Value.ToolTip,detail)) meter.Value.ToolTip = detail;
        }
        VibrationLeftRegion.Opacity = values[1] / 255.0 * .65;
        VibrationRightRegion.Opacity = values[3] / 255.0 * .65;
        VibrationTests.IsEnabled = ready && !_vibrationTesting && !IsGlobalGuiTransitionActive && CanEditInputMapping;
    }

    private bool IsVibrationBridgeReady => _viewModel.IsServiceConnected &&
        _viewModel.VibrationPreview is { RumbleBridgeActive: true, State: MotionRuntimeState.Connected or MotionRuntimeState.Running };

    private async void VibrationTest_Click(object sender,RoutedEventArgs e)
    {
        if (_vibrationTesting || !_viewModel.IsVibrationPage || !CanEditInputMapping || !IsVibrationBridgeReady || IsGlobalGuiTransitionActive || sender is not Button { Tag: string side }) return;
        _vibrationTesting = true; VibrationTests.IsEnabled = false;
        Guid profileId = _engineeringActiveProfileId;
        bool profileGateAcquired = false;
        try
        {
            await _engineeringProfileSwitchGate.WaitAsync(_applicationLifetime.Token);
            profileGateAcquired = true;
            if (profileId != _engineeringActiveProfileId || IsGlobalGuiTransitionActive)
            {
                VibrationTestStatus.SetResourceReference(TextBlock.TextProperty,VibrationKey("TestFailed"));return;
            }
            CommitEngineeringProfileUiInputBarrier();
            RumbleTuning expected = CurrentRumble;
            byte strength = (byte)Math.Round(_vibrationTestPercent*255/100,MidpointRounding.AwayFromZero);
            if (!await _viewModel.InputMapping.FlushPendingSaveAsync(_applicationLifetime.Token))
            {
                VibrationTestStatus.SetResourceReference(TextBlock.TextProperty,VibrationKey("TestFailed"));return;
            }
            await DrainEngineeringServiceCacheSynchronizationAsync();
            if (!IsVibrationBridgeReady || IsGlobalGuiTransitionActive || profileId != _engineeringActiveProfileId || expected != CurrentRumble)
            {
                VibrationTestStatus.SetResourceReference(TextBlock.TextProperty,VibrationKey("TestFailed"));return;
            }
            await using var client = new D10PipeClient();
            bool ok = await client.TestRumbleAsync(side=="Right" ? (byte)0 : strength,side=="Left" ? (byte)0 : strength,expected,_applicationLifetime.Token);
            VibrationTestStatus.SetResourceReference(TextBlock.TextProperty,VibrationKey(ok ? "TestDone" : "TestFailed"));
        }
        catch (Exception)
        {
            VibrationTestStatus.SetResourceReference(TextBlock.TextProperty,VibrationKey("TestFailed"));
        }
        finally
        {
            if (profileGateAcquired) _engineeringProfileSwitchGate.Release();
            _vibrationTesting = false; RefreshVibrationPreview();
        }
    }
}
