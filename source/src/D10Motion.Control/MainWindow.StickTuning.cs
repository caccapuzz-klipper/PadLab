// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using D10Motion.Protocol.Contracts;
using D10MotionControl.Localization;
using D10MotionControl.ViewModels;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using StackPanel = System.Windows.Controls.StackPanel;
using TextBlock = System.Windows.Controls.TextBlock;
using Canvas = System.Windows.Controls.Canvas;
using Grid = System.Windows.Controls.Grid;
using Orientation = System.Windows.Controls.Orientation;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Border = System.Windows.Controls.Border;
using Rectangle = System.Windows.Shapes.Rectangle;
using DockPanel = System.Windows.Controls.DockPanel;
using Dock = System.Windows.Controls.Dock;
using ToolTipService = System.Windows.Controls.ToolTipService;

using PadLab.Presentation;

namespace D10MotionControl;

public partial class MainWindow
{
    private AnalogBindingRowViewModel? _stickEditorRow;
    private Canvas? _stickRawPlot, _stickOutputPlot, _stickCurvePlot;
    private TextBlock? _stickRawText, _stickOutputText, _stickPreviewState, _stickPresetText;
    private readonly List<Action<StickTuning>> _stickRefreshControls = new();
    private bool _stickRefreshing;
    private static string ST(string key, string fallback) => LocalizationService.GetText("Loc.StickTuning." + key, fallback);

    private void StickTuningOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.InputMapping.SelectedAnalogBinding is { } row && (row.IsGamepadStick || row.IsTriggerTunable || row.IsStickDirections))
            OpenStickTuning(row);
    }
    private void StickTuningClose_Click(object sender, RoutedEventArgs e) => CloseStickTuning();
    private void StickTuningReset_Click(object sender, RoutedEventArgs e)
    {
        if (_stickEditorRow?.IsStickDirections == true) ChangeStickDirections(_ => new StickDirectionMapping());
        else if (_stickEditorRow?.IsTrigger == true) ChangeTrigger(_ => new TriggerTuning());
        else ChangeStick(_ => new StickTuning());
    }
    private void CloseStickTuning()
    {
        CommitFocusedStickInput();
        StickTuningOverlay.Visibility = Visibility.Collapsed;
        _stickEditorRow = null;
        UpdateLivePreviewSubscription();
        _stickRefreshControls.Clear();
        ClearTriggerEditor();
        ClearStickDirectionEditor();
        StickTuningContent.Children.Clear();
        StickTuningPreviewContent.Children.Clear();
        _stickRawPlot = _stickOutputPlot = _stickCurvePlot = null;
        _stickRawText = _stickOutputText = _stickPreviewState = _stickPresetText = null;
    }
    private void OpenStickTuning(AnalogBindingRowViewModel row)
    {
        if (!CanEditInputMapping || (!row.IsGamepadStick && !row.IsTriggerTunable && !row.IsStickDirections)) return;
        CloseAnalogAxisParameterEditors();
        MappingQuickActionsPopup.IsOpen = false;
        _stickEditorRow = row;
        UpdateLivePreviewSubscription();
        StickTuningResetButton.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty, row.IsStickDirections ? "Loc.StickDirections.Reset" : row.IsTrigger ? "Loc.StickTuning.TriggerReset" : "Loc.StickTuning.Reset");
        StickTuningSaveText.SetResourceReference(TextBlock.TextProperty, row.IsStickDirections ? "Loc.StickDirections.Save" : row.IsTrigger ? "Loc.StickTuning.TriggerSave" : "Loc.StickTuning.Save");
        if (row.IsStickDirections) { OpenStickDirectionEditor(row); return; }
        if (row.IsTrigger) { OpenTriggerEditor(row); return; }
        var panel = StickTuningContent;
        StickTuningTitle.Text = row.DisplayName + " · " + ST("Title", "摇杆调校");
        var preview = StickTuningPreviewContent;
        AddStickCheck(preview, ST("Enable", "启用软件调校"), s => s.Enabled, (s,v) => s with { Enabled = v }, "EnableHelp");
        var previews = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        preview.Children.Add(previews);
        (_stickRawPlot, _stickRawText) = MakeStickPlot(previews, ST("Raw", "实体输入"));
        (_stickOutputPlot, _stickOutputText) = MakeStickPlot(previews, ST("Preview", "调校后（计算预览）"));
        var legend = new System.Windows.Controls.WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0,2,0,0) };
        AddLegend(legend, "Inner", "内死区", DeadFill);
        AddLegend(legend, "ActiveRegion", "有效区", ActiveFill);
        AddLegend(legend, "SaturationRegion", "饱和区", SaturationFill);
        AddLegend(legend, "Maximum", "最大输出", Primary);
        AddLegend(legend, "Anti", "反死区", PlotOutline, true);
        preview.Children.Add(legend);
        _stickRefreshControls.Add(s => legend.Visibility = s.Enabled ? Visibility.Visible : Visibility.Collapsed);
        _stickPreviewState = new TextBlock { Style = (Style)FindResource("CaptionStyle"), TextAlignment = TextAlignment.Center };
        preview.Children.Add(_stickPreviewState);
        AddStickHeading(panel, ST("Input", "硬件输入边界（双杆共用）"), "InputHelp");
        var source = new ComboBox { ItemsSource = new[] { ST("Circle", "圆形"), ST("Rounded", "D10 圆角方形") }, SelectedIndex = _viewModel.InputMapping.RoundedStickInput ? 1 : 0, Margin = new Thickness(0,3,0,4) };
        source.SelectionChanged += (_,_) => { if (CanEditInputMapping) { _viewModel.InputMapping.SetRoundedStickInput(source.SelectedIndex == 1); RefreshStickPreview(); } };
        panel.Children.Add(source);
        panel.Children.Add(new TextBlock { Text = ST("Recommendation", "推荐保持手柄出厂圆形、有死区。"), Style = (Style)FindResource("CaptionStyle") });
        AddStickHeading(panel, ST("Travel", "有效行程"));
        AddStickSlider(panel, ST("Inner", "内死区"), s => s.Inner, (s,v) => s with { Inner = v }, s => 0, s => s.Full - .1, "InnerHelp");
        AddStickSlider(panel, ST("Full", "满输出位置"), s => s.Full, (s,v) => s with { Full = v }, s => s.Inner + .1, s => 100, "FullHelp");
        AddStickSlider(panel, ST("Anti", "反死区"), s => s.Anti, (s,v) => s with { Anti = v }, s => 0, s => s.Maximum, "AntiHelp");
        AddStickSlider(panel, ST("Maximum", "最大输出"), s => s.Maximum, (s,v) => s with { Maximum = v }, s => s.Anti, s => 100, "MaximumHelp");
        AddStickHeading(panel, ST("Curve", "响应曲线"), "CurveHelp");
        var presets = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(presets);
        AddStickButton(presets, ST("Linear", "线性"), () => ChangeStick(s => s with { Curve25=25,Curve50=50,Curve75=75 }));
        AddStickButton(presets, ST("Fine", "细腻"), () => ChangeStick(s => s with { Curve25=10,Curve50=30,Curve75=60 }));
        AddStickButton(presets, ST("Fast", "快速"), () => ChangeStick(s => s with { Curve25=40,Curve50=70,Curve75=90 }));
        _stickPresetText = new TextBlock { Style = (Style)FindResource("CaptionStyle"), Margin = new Thickness(0,4,0,0) };
        panel.Children.Add(_stickPresetText);
        _stickCurvePlot = new Canvas { Width = 440, Height = 170, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0,6,0,4) };
        panel.Children.Add(_stickCurvePlot);
        panel.Children.Add(new TextBlock { Text = ST("CurveCaption", "横轴为实体输入，纵轴为轴向缩放前的输出；虚线为线性参考。"), Style = (Style)FindResource("CaptionStyle") });
        AddStickSlider(panel, "25% →", s => s.Curve25, (s,v) => s with { Curve25 = v }, s => 0, s => s.Curve50, "CurveHelp");
        AddStickSlider(panel, "50% →", s => s.Curve50, (s,v) => s with { Curve50 = v }, s => s.Curve25, s => s.Curve75, "CurveHelp");
        AddStickSlider(panel, "75% →", s => s.Curve75, (s,v) => s with { Curve75 = v }, s => s.Curve50, s => 100, "CurveHelp");
        AddStickHeading(panel, ST("Axes", "轴向与输出边界"));
        AddStickSlider(panel, ST("ScaleX", "X轴比例"), s => s.ScaleX, (s,v) => s with { ScaleX = v }, s => 0, s => 100, "ScaleXHelp");
        AddStickSlider(panel, ST("ScaleY", "Y轴比例"), s => s.ScaleY, (s,v) => s with { ScaleY = v }, s => 0, s => 100, "ScaleYHelp");
        AddStickCheck(panel, ST("ReverseX", "X轴反向"), s => s.ReverseX, (s,v) => s with { ReverseX = v }, "ReverseHelp");
        AddStickCheck(panel, ST("ReverseY", "Y轴反向"), s => s.ReverseY, (s,v) => s with { ReverseY = v }, "ReverseHelp");
        var output = new ComboBox { ItemsSource = new[] { ST("Preserve", "保持输入边界"), ST("Circle", "圆形"), ST("Square", "完整方形") }, Margin = new Thickness(0,4,0,4) };
        panel.Children.Add(StickHelpLabel(ST("Output", "软件输出边界"), "OutputHelp"));
        panel.Children.Add(output);
        _stickRefreshControls.Add(s => output.SelectedIndex = (int)s.Boundary);
        output.SelectionChanged += (_,_) => { if (!_stickRefreshing && output.SelectedIndex >= 0) ChangeStick(s => s with { Boundary = (StickOutputBoundary)output.SelectedIndex }); };
        StickTuningOverlay.Visibility = Visibility.Visible;
        RefreshStickControls();
    }
    private void ChangeStick(Func<StickTuning, StickTuning> change)
    {
        if (_stickRefreshing || !CanEditInputMapping || _stickEditorRow is not { } row ||
            !ReferenceEquals(row, _viewModel.InputMapping.SelectedAnalogBinding)) return;
        var updated = change(row.GamepadStickTuning);
        if (updated == row.GamepadStickTuning) return;
        row.GamepadStickTuning = updated;
        RefreshStickControls();
    }
    private void RefreshStickControls()
    {
        if (_stickEditorRow is not { } row) return;
        _stickRefreshing = true;
        foreach (var refresh in _stickRefreshControls) refresh(row.GamepadStickTuning);
        _stickRefreshing = false;
        if (_stickCurvePlot is { } curve) DrawStickCurve(curve, row.GamepadStickTuning);
        if (_stickPresetText is { } preset)
        {
            var s = row.GamepadStickTuning;
            string name = (s.Curve25,s.Curve50,s.Curve75) switch
            {
                (25,50,75) => ST("Linear", "线性"),
                (10,30,60) => ST("Fine", "细腻"),
                (40,70,90) => ST("Fast", "快速"),
                _ => ST("Custom", "自定义")
            };
            preset.Text = ST("Preset", "当前曲线：").TrimEnd() + " " + name;
        }
        RefreshStickPreview();
    }
    private DockPanel StickHelpLabel(string text, string help)
    {
        var label = new DockPanel { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, LastChildFill = true };
        if (help.Length != 0)
        {
            var mark = new TextBlock { Text="?", Foreground=ThemePalette.Brush("MutedBrush"), FontSize=11, Margin=new Thickness(2,0,5,0), VerticalAlignment=VerticalAlignment.Center };
            DockPanel.SetDock(mark, Dock.Right); label.Children.Add(mark);
            SetStickHelp(label, help);
        }
        label.Children.Add(new TextBlock { Text=text, TextWrapping=TextWrapping.Wrap, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(0,0,4,0) });
        return label;
    }
    private static void SetStickHelp(FrameworkElement element, string key)
    {
        element.ToolTip = ST(key, "");
        ToolTipService.SetInitialShowDelay(element,300);
        ToolTipService.SetShowDuration(element,int.MaxValue);
        ToolTipService.SetBetweenShowDelay(element,100);
    }
    private void AddStickHeading(StackPanel panel, string text, string help = "")
    {
        panel.Children.Add(new Border { Height=1, Background=(System.Windows.Media.Brush)FindResource("BorderBrush"), Margin=new Thickness(0,10,0,8) });
        var heading = StickHelpLabel(text,help);
        if (heading.Children[heading.Children.Count-1] is TextBlock title) title.Style=(Style)FindResource("SectionTitleStyle");
        panel.Children.Add(heading);
    }
    private void AddStickButton(StackPanel panel, string text, Action action)
    {
        var button = new Button { Content=text,Style=(Style)FindResource("ButtonBaseStyle"),MinWidth=0, MinHeight=32, Padding=new Thickness(14,3,14,3), Margin=new Thickness(0,4,6,0) };
        button.Click += (_,_) => action();
        panel.Children.Add(button);
    }
    private void AddStickCheck(StackPanel panel, string text, Func<StickTuning,bool> read, Func<StickTuning,bool,StickTuning> write, string help)
    {
        var control = new CheckBox { Content=StickHelpLabel(text,help), Margin=new Thickness(0,3,0,3) };
        panel.Children.Add(control);
        _stickRefreshControls.Add(s => control.IsChecked=read(s));
        control.Checked += (_,_) => ChangeStick(s => write(s,true));
        control.Unchecked += (_,_) => ChangeStick(s => write(s,false));
    }
    private void AddStickSlider(StackPanel panel, string text, Func<StickTuning,double> read,
        Func<StickTuning,double,StickTuning> write, Func<StickTuning,double> min, Func<StickTuning,double> max, string help)
    {
        var grid = new Grid { Margin=new Thickness(0,3,0,3) };
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width=new GridLength(165) });
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width=new GridLength(86) });
        grid.Children.Add(StickHelpLabel(text,help));
        var slider=new Slider { Minimum=0,Maximum=100,TickFrequency=.1,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,SmallChange=.1,LargeChange=5,VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(4,0,4,0) };
        Grid.SetColumn(slider,1);grid.Children.Add(slider);
        var field=new TextBox { Style=(Style)FindResource("MotionNumericInputStyle"), Width=double.NaN, HorizontalAlignment=HorizontalAlignment.Stretch, TextAlignment=TextAlignment.Right, Margin=new Thickness(3,0,0,0), Padding=new Thickness(4,0,4,0) };
        var valueBox=new DockPanel { LastChildFill=true };
        var unit=new TextBlock { Text="%", VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(3,0,0,0), Style=(Style)FindResource("CaptionStyle") };
        DockPanel.SetDock(unit,Dock.Right);valueBox.Children.Add(unit);valueBox.Children.Add(field);
        Grid.SetColumn(valueBox,2);grid.Children.Add(valueBox);panel.Children.Add(grid);
        string Format(double v) => v.ToString("0.0",CultureInfo.CurrentCulture);
        _stickRefreshControls.Add(s => { slider.Minimum=min(s);slider.Maximum=max(s);slider.Value=read(s);field.Text=Format(read(s)); });
        slider.ValueChanged += (_,_) => { if (!_stickRefreshing) ChangeStick(s=>write(s,Math.Clamp(Math.Round(slider.Value,1),min(s),max(s)))); };
        void Commit()
        {
            if (_stickEditorRow is not { } row || _stickRefreshing) return;
            if (double.TryParse(field.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out double v) && double.IsFinite(v))
                ChangeStick(s=>write(s,Math.Clamp(Math.Round(v,1),min(s),max(s))));
            field.Text=Format(read(row.GamepadStickTuning));
        }
        field.Tag = (Action)Commit;
        field.LostFocus += (_,_) => Commit();
        field.KeyDown += (_,e) => { if(e.Key==System.Windows.Input.Key.Enter){Commit(); e.Handled=true;} };
    }
    private void CommitFocusedStickInput()
    {
        if (_stickEditorRow is not null && ReferenceEquals(_stickEditorRow, _viewModel.InputMapping.SelectedAnalogBinding) &&
            System.Windows.Input.Keyboard.FocusedElement is TextBox { Tag: Action commit }) commit();
    }
    private static class PlotBrushes
    {
        internal static readonly System.Windows.Media.Brush Primary = ThemePalette.Brush("PrimaryBrush");
        internal static readonly System.Windows.Media.Brush DeadFill = ThemePalette.Brush("PlotDeadBrush");
        internal static readonly System.Windows.Media.Brush ActiveFill = ThemePalette.Brush("PlotActiveBrush");
        internal static readonly System.Windows.Media.Brush SaturationFill = ThemePalette.Brush("PlotSaturationBrush");
        internal static readonly System.Windows.Media.Brush PlotFill = ThemePalette.Brush("PlotBackgroundBrush");
        internal static readonly System.Windows.Media.Brush PlotGrid = ThemePalette.Brush("PlotGridBrush");
        internal static readonly System.Windows.Media.Brush PlotOutline = ThemePalette.Brush("PlotOutlineBrush");
        internal static readonly System.Windows.Media.Brush PlotDotOutline = ThemePalette.Brush("PanelBackground");
        internal static readonly System.Windows.Media.Brush PlotThreshold = ThemePalette.Brush("PlotThresholdBrush");
    }
    private static System.Windows.Media.Brush Primary => PlotBrushes.Primary;
    private static System.Windows.Media.Brush DeadFill => PlotBrushes.DeadFill;
    private static System.Windows.Media.Brush ActiveFill => PlotBrushes.ActiveFill;
    private static System.Windows.Media.Brush SaturationFill => PlotBrushes.SaturationFill;
    private static System.Windows.Media.Brush PlotFill => PlotBrushes.PlotFill;
    private static System.Windows.Media.Brush PlotGrid => PlotBrushes.PlotGrid;
    private static System.Windows.Media.Brush PlotOutline => PlotBrushes.PlotOutline;
    private static System.Windows.Media.Brush PlotDotOutline => PlotBrushes.PlotDotOutline;
    private static System.Windows.Media.Brush PlotThreshold => PlotBrushes.PlotThreshold;
    private void AddLegend(System.Windows.Controls.WrapPanel container,string key,string fallback,System.Windows.Media.Brush brush,bool dashed=false)
    {
        var item = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(0,0,12,0) };
        var swatch=new Rectangle { Width=10, Height=10, Fill=dashed ? Brushes.Transparent : brush, Stroke=brush, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(0,0,4,0) };
        if(dashed) swatch.StrokeDashArray=new DoubleCollection {2,1};
        item.Children.Add(swatch);
        item.Children.Add(new TextBlock { Text=ST(key,fallback), Style=(Style)FindResource("CaptionStyle") });
        container.Children.Add(item);
    }
    private (Canvas,TextBlock) MakeStickPlot(StackPanel container,string title)
    {
        var panel=new StackPanel { Width=246 };
        panel.Children.Add(new TextBlock { Text=title,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold });
        var canvas=new Canvas { Width=128,Height=128,HorizontalAlignment=HorizontalAlignment.Center, Margin=new Thickness(0,2,0,2) };
        var label=new TextBlock { TextAlignment=TextAlignment.Center, Style=(Style)FindResource("CaptionStyle") };
        panel.Children.Add(canvas);panel.Children.Add(label);
        container.Children.Add(new Border { Background=PlotFill, BorderBrush=PlotGrid, BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(6), Padding=new Thickness(6,3,6,3), Margin=new Thickness(3,0,3,0), Child=panel });
        return (canvas,label);
    }
    private void RefreshStickPreview()
    {
        if (_stickEditorRow is not { } row) return;
        if (!ReferenceEquals(row,_viewModel.InputMapping.SelectedAnalogBinding) || !CanEditInputMapping || !_viewModel.IsInputMappingPage)
        { CloseStickTuning(); return; }
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        if (row.IsStickDirections) { RefreshStickDirectionPreview(row); return; }
        if (row.IsTrigger) { RefreshTriggerPreview(row); return; }
        if (_stickRawPlot is not { } raw || _stickOutputPlot is not { } output || _stickRawText is not { } rawText || _stickOutputText is not { } outputText) return;
        var snapshot=_viewModel.StickPreviewSnapshot;
        bool left=row.Source==AnalogInputSource.LeftStick, rounded=_viewModel.InputMapping.RoundedStickInput;
        short x=(short)(left?snapshot.PhysicalLx:snapshot.PhysicalRx),y=(short)(left?snapshot.PhysicalLy:snapshot.PhysicalRy);
        var s=row.GamepadStickTuning;
        var mapped=StickTuningMath.Apply(x,y,s,rounded);
        bool square=s.Enabled && s.Boundary==StickOutputBoundary.Square;
        bool outputRounded=rounded && (!s.Enabled || s.Boundary==StickOutputBoundary.Preserve);
        DrawStickPlot(raw,x,y,rounded,false,snapshot.Ep81Ready,s,true);
        DrawStickPlot(output,mapped.X,mapped.Y,outputRounded,square,snapshot.Ep81Ready,s,false);
        string Format(short a,short b)=>snapshot.Ep81Ready?$"X {a}  Y {b}":ST("Unavailable","无实时输入");
        rawText.Text=Format(x,y);outputText.Text=Format(mapped.X,mapped.Y);
        double r=100*StickTuningMath.BoundaryGauge(StickTuningMath.Normalize(x),StickTuningMath.Normalize(y),rounded);
        if (_stickPreviewState is { } state)
            state.Text = !s.Enabled ? ST("Bypass", "原始直通 · 软件调校未启用") : !snapshot.Ep81Ready ? ST("Unavailable","无实时输入") :
                $"{r:0.0}% · " + (r<=s.Inner ? ST("Inner","内死区") : r>=s.Full ? ST("SaturationRegion","饱和区") : ST("ActiveRegion","有效区"));
    }
    private static Polygon StickContour(bool rounded,bool square,double level,double sx,double sy,System.Windows.Media.Brush fill,System.Windows.Media.Brush stroke,bool dashed=false)
    {
        var polygon=new Polygon { Stroke=stroke,Fill=fill,StrokeThickness=1 };
        if(dashed) polygon.StrokeDashArray=new DoubleCollection { 3,3 };
        for(int i=0;i<144;i++)
        {
            double angle=i*Math.PI/72,c=Math.Cos(angle),s=Math.Sin(angle);
            double r=level/StickTuningMath.BoundaryGauge(c,s,rounded,square);
            polygon.Points.Add(new Point(64+60*c*r*sx,64-60*s*r*sy));
        }
        return polygon;
    }
    private sealed record StickPlotVisual(StickTuning Tuning, bool Rounded, bool Square, bool Input, Line Vector, Ellipse Dot);

    private static void DrawStickPlot(Canvas canvas,short x,short y,bool rounded,bool square,bool ready,StickTuning tuning,bool input)
    {
        if (canvas.Tag is not StickPlotVisual visual || visual.Tuning != tuning ||
            visual.Rounded != rounded || visual.Square != square || visual.Input != input)
        {
            canvas.Children.Clear();
            canvas.Children.Add(StickContour(rounded,square,1,1,1,input && tuning.Enabled ? SaturationFill : PlotFill,PlotOutline));
            if(tuning.Enabled && input)
            {
                canvas.Children.Add(StickContour(rounded,square,tuning.Full/100,1,1,ActiveFill,PlotOutline,true));
                if(tuning.Inner>0) canvas.Children.Add(StickContour(rounded,square,tuning.Inner/100,1,1,DeadFill,PlotOutline));
            }
            else if(tuning.Enabled)
            {
                canvas.Children.Add(StickContour(rounded,square,tuning.Maximum/100,tuning.ScaleX/100,tuning.ScaleY/100,ActiveFill,Primary));
                if(tuning.Anti>0) canvas.Children.Add(StickContour(rounded,square,tuning.Anti/100,tuning.ScaleX/100,tuning.ScaleY/100,Brushes.Transparent,PlotOutline,true));
            }
            canvas.Children.Add(new Line { X1=4,Y1=64,X2=124,Y2=64,Stroke=PlotGrid });
            canvas.Children.Add(new Line { X1=64,Y1=4,X2=64,Y2=124,Stroke=PlotGrid });
            var vector = new Line { X1=64,Y1=64,Stroke=Primary,StrokeThickness=2 };
            var dot = new Ellipse { Width=8,Height=8,Fill=Primary,Stroke=PlotDotOutline,StrokeThickness=1,
                RenderTransform = new TranslateTransform() };
            canvas.Children.Add(vector);
            canvas.Children.Add(dot);
            visual = new StickPlotVisual(tuning, rounded, square, input, vector, dot);
            canvas.Tag = visual;
        }
        visual.Vector.Visibility = visual.Dot.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready) return;
        double px=64+60*StickTuningMath.Normalize(x),py=64-60*StickTuningMath.Normalize(y);
        visual.Vector.X2 = px; visual.Vector.Y2 = py;
        var translation = (TranslateTransform)visual.Dot.RenderTransform;
        translation.X = px - 4; translation.Y = py - 4;
    }
    private static void DrawStickCurve(Canvas canvas,StickTuning s)
    {
        canvas.Children.Clear();
        const double left=36, top=8, width=384, height=128;
        double X(double v)=>left+width*v/100;
        double Y(double v)=>top+height*(1-v/100);
        void Label(string text,double x,double y,double w,TextAlignment alignment)
        {
            var label=new TextBlock { Text=text,FontSize=10,Foreground=ThemePalette.Brush("MutedBrush"),Width=w,TextAlignment=alignment };
            Canvas.SetLeft(label,x);Canvas.SetTop(label,y);canvas.Children.Add(label);
        }
        void Shade(double start,double end,System.Windows.Media.Brush brush)
        {
            var rect=new Rectangle { Width=X(end)-X(start),Height=height,Fill=brush,Opacity=.5 };
            Canvas.SetLeft(rect,X(start));Canvas.SetTop(rect,top);canvas.Children.Add(rect);
        }
        Shade(0,s.Inner,DeadFill); Shade(s.Full,100,SaturationFill);
        for(int i=0;i<=100;i+=25)
        {
            canvas.Children.Add(new Line { X1=left,X2=X(100),Y1=Y(i),Y2=Y(i),Stroke=PlotGrid });
            canvas.Children.Add(new Line { X1=X(i),X2=X(i),Y1=top,Y2=Y(0),Stroke=PlotGrid });
            Label(i+"%",0,Y(i)-6,32,TextAlignment.Right);
            Label(i+"%",X(i)-16,Y(0)+3,32,TextAlignment.Center);
        }
        canvas.Children.Add(new Line { X1=X(0),Y1=Y(0),X2=X(100),Y2=Y(100),Stroke=PlotOutline,StrokeDashArray=new DoubleCollection {4,3} });
        var line=new Polyline { Stroke=s.Enabled?Primary:PlotOutline,StrokeThickness=2,Points=new PointCollection {new Point(X(0),Y(0)),new Point(X(s.Inner),Y(0))} };
        for(int i=0;i<=4;i++)
        {
            double t=i*.25, input=s.Inner+(s.Full-s.Inner)*t, output=s.Anti+(s.Maximum-s.Anti)*StickTuningMath.Curve(t,s);
            line.Points.Add(new Point(X(input),Y(output)));
        }
        line.Points.Add(new Point(X(100),Y(s.Maximum)));canvas.Children.Add(line);
        // Interior knots are placed in effective travel, not raw travel.
        for(int i=1;i<=3;i++)
        {
            var point=line.Points[i+2]; var dot=new Ellipse { Width=7,Height=7,Fill=s.Enabled?Primary:PlotOutline,Stroke=PlotDotOutline,StrokeThickness=1 };
            Canvas.SetLeft(dot,point.X-3.5);Canvas.SetTop(dot,point.Y-3.5);canvas.Children.Add(dot);
        }
        Label(s.Enabled ? ST("CurveActive","当前幅度响应") : ST("CurveInactive","配置曲线（未启用）"),left,153,width,TextAlignment.Center);
    }
}
