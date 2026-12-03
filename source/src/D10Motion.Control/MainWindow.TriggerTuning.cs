// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Globalization;
using System.Windows;
using System.Windows.Media;
using D10Motion.Protocol.Contracts;
using D10MotionControl.ViewModels;
using PadLab.Presentation;
using Canvas = System.Windows.Controls.Canvas;
using StackPanel = System.Windows.Controls.StackPanel;
using TextBlock = System.Windows.Controls.TextBlock;
using Grid = System.Windows.Controls.Grid;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;
using DockPanel = System.Windows.Controls.DockPanel;
using Dock = System.Windows.Controls.Dock;
using Rectangle = System.Windows.Shapes.Rectangle;
using Line = System.Windows.Shapes.Line;
using Polyline = System.Windows.Shapes.Polyline;
using Point = System.Windows.Point;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace D10MotionControl;

public partial class MainWindow
{
    private readonly List<Action<TriggerTuning>> _triggerControls = new();
    private Canvas? _triggerRawBar, _triggerOutputBar, _triggerCurve;
    private TextBlock? _triggerRawText, _triggerOutputText, _triggerPreset, _triggerLegend, _triggerStateText, _triggerOutputLabel;
    private StackPanel? _triggerAnalogPanel, _triggerDynamicPanel;

    private void ClearTriggerEditor()
    {
        _triggerControls.Clear();
        _triggerRawBar = _triggerOutputBar = _triggerCurve = null;
        _triggerRawText = _triggerOutputText = _triggerPreset = _triggerLegend = _triggerStateText = _triggerOutputLabel = null;
        _triggerAnalogPanel = _triggerDynamicPanel = null;
    }

    private void OpenTriggerEditor(AnalogBindingRowViewModel row)
    {
        StickTuningTitle.Text = row.DisplayName + " · " + ST("TriggerTitle", "扳机调校");
        var preview = StickTuningPreviewContent;
        (_triggerRawBar, _triggerRawText, _) = MakeTriggerBar(preview, ST("Raw", "实体输入"));
        (_triggerOutputBar, _triggerOutputText, _triggerOutputLabel) = MakeTriggerBar(preview, ST("Preview", "调校后（计算预览）"));
        _triggerStateText = new TextBlock { Style=(Style)FindResource("CaptionStyle"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0) };
        preview.Children.Add(_triggerStateText);
        _triggerLegend = new TextBlock { Style=(Style)FindResource("CaptionStyle"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0) };
        preview.Children.Add(_triggerLegend);
        var panel = StickTuningContent;
        if (row.IsGamepadTrigger)
        {
            panel.Children.Add(StickHelpLabel(ST("TriggerMode", "输出模式"), "TriggerModeHelp"));
            var mode = new ComboBox { ItemsSource = new[] { ST("TriggerRaw", "原始直通"), ST("TriggerAnalog", "连续调校"), ST("TriggerDigital", "数字扳机") }, Margin = new Thickness(0,3,0,4) };
            panel.Children.Add(mode);
            _triggerControls.Add(s => mode.SelectedIndex = (int)s.Mode);
            mode.SelectionChanged += (_,_) => { if (!_stickRefreshing && mode.SelectedIndex >= 0) ChangeTrigger(s => s with { Mode = (TriggerOutputMode)mode.SelectedIndex }); };
            var analog = new StackPanel();
            _triggerAnalogPanel = analog;
            panel.Children.Add(analog);
            AddStickHeading(analog, ST("Travel", "有效行程"), "TriggerTravelHelp");
            AddTriggerSlider(analog, ST("Inner", "内死区"), s=>s.Inner,(s,v)=>s with {Inner=v},s=>0,s=>s.Full-1,"TriggerInnerHelp");
            AddTriggerSlider(analog, ST("Full", "满输出位置"), s=>s.Full,(s,v)=>s with {Full=v},s=>s.Inner+1,s=>100,"TriggerFullHelp");
            AddTriggerSlider(analog, ST("Anti", "反死区"), s=>s.Anti,(s,v)=>s with {Anti=v},s=>0,s=>s.Maximum,"TriggerAntiHelp");
            AddTriggerSlider(analog, ST("Maximum", "最大输出"), s=>s.Maximum,(s,v)=>s with {Maximum=v},s=>s.Anti,s=>100,"TriggerMaximumHelp");
            AddStickHeading(analog, ST("Curve", "响应曲线"), "CurveHelp");
            var presets = new StackPanel { Orientation = Orientation.Horizontal };
            analog.Children.Add(presets);
            AddStickButton(presets, ST("Linear", "线性"), () => ChangeTrigger(s=>s with {Curve25=25,Curve50=50,Curve75=75}));
            AddStickButton(presets, ST("Fine", "细腻"), () => ChangeTrigger(s=>s with {Curve25=10,Curve50=30,Curve75=60}));
            AddStickButton(presets, ST("Fast", "快速"), () => ChangeTrigger(s=>s with {Curve25=40,Curve50=70,Curve75=90}));
            _triggerPreset = new TextBlock { Style = (Style)FindResource("CaptionStyle"), Margin = new Thickness(0,4,0,0) };
            analog.Children.Add(_triggerPreset);
            _triggerCurve = new Canvas { Width=440, Height=170, HorizontalAlignment=HorizontalAlignment.Center, Margin=new Thickness(0,6,0,4) };
            analog.Children.Add(_triggerCurve);
            analog.Children.Add(new TextBlock { Text=ST("TriggerCurveCaption", "横轴：实体输入；纵轴：调校输出。按EP81的256个报告值绘制。"),Style=(Style)FindResource("CaptionStyle"),TextWrapping=TextWrapping.Wrap });
            AddTriggerSlider(analog,"25% →",s=>s.Curve25,(s,v)=>s with {Curve25=v},s=>0,s=>s.Curve50,"CurveHelp");
            AddTriggerSlider(analog,"50% →",s=>s.Curve50,(s,v)=>s with {Curve50=v},s=>s.Curve25,s=>s.Curve75,"CurveHelp");
            AddTriggerSlider(analog,"75% →",s=>s.Curve75,(s,v)=>s with {Curve75=v},s=>s.Curve50,s=>100,"CurveHelp");
        }
        var digital = new StackPanel();
        panel.Children.Add(digital);
        AddStickHeading(digital, ST("TriggerThresholds", "数字触发"), "TriggerThresholdHelp");
        digital.Children.Add(StickHelpLabel(ST("TriggerActivationMode", "触发方式"), "TriggerActivationHelp"));
        var activationMode = new ComboBox { ItemsSource = new[] { ST("TriggerFixed", "固定触发"), ST("TriggerDynamic", "动态快速触发") }, Margin = new Thickness(0,3,0,4) };
        digital.Children.Add(activationMode);
        _triggerControls.Add(s => activationMode.SelectedIndex = (int)s.ActivationMode);
        activationMode.SelectionChanged += (_,_) => { if (!_stickRefreshing && activationMode.SelectedIndex >= 0) ChangeTrigger(s => s with { ActivationMode = (TriggerActivationMode)activationMode.SelectedIndex }); };
        AddTriggerSlider(digital,ST("TriggerPress", "按下阈值"),s=>s.PressPercent,(s,v)=>s with {PressPercent=v},s=>s.ReleasePercent+1,s=>100,"TriggerPressHelp");
        AddTriggerSlider(digital,ST("TriggerRelease", "释放阈值"),s=>s.ReleasePercent,(s,v)=>s with {ReleasePercent=v},s=>0,s=>s.PressPercent-1,"TriggerReleaseHelp");
        var dynamicPanel = new StackPanel();
        _triggerDynamicPanel = dynamicPanel;
        digital.Children.Add(dynamicPanel);
        AddTriggerSlider(dynamicPanel,ST("TriggerDynamicPress", "动态按下距离"),s=>s.DynamicPressPercent,(s,v)=>s with {DynamicPressPercent=v},s=>3,s=>50,"TriggerDynamicPressHelp");
        AddTriggerSlider(dynamicPanel,ST("TriggerDynamicRelease", "动态释放距离"),s=>s.DynamicReleasePercent,(s,v)=>s with {DynamicReleasePercent=v},s=>3,s=>50,"TriggerDynamicReleaseHelp");
        digital.Children.Add(new TextBlock { Text=ST("TriggerThresholdHelp", "用于数字扳机、普通数字映射及宏录制；体感独立阈值不变。"),Style=(Style)FindResource("CaptionStyle"),TextWrapping=TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text=ST("TriggerHardwareHelp", "参数针对固件报告的输入；不会改变硬件行程或恢复硬件已过滤的数据。"),Style=(Style)FindResource("CaptionStyle"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0) });
        StickTuningOverlay.Visibility = Visibility.Visible;
        RefreshTriggerControls(row);
    }

    private void ChangeTrigger(Func<TriggerTuning, TriggerTuning> change)
    {
        if (_stickRefreshing || !CanEditInputMapping || _stickEditorRow is not { IsTrigger: true } row ||
            !ReferenceEquals(row, _viewModel.InputMapping.SelectedAnalogBinding)) return;
        var updated = change(row.GamepadTriggerTuning);
        if (updated == row.GamepadTriggerTuning) return;
        row.GamepadTriggerTuning = updated;
        RefreshTriggerControls(row);
    }

    private void RefreshTriggerControls(AnalogBindingRowViewModel row)
    {
        var s = row.GamepadTriggerTuning;
        _stickRefreshing = true;
        foreach (var refresh in _triggerControls) refresh(s);
        _stickRefreshing = false;
        if (_triggerAnalogPanel is { } analog) analog.Visibility = s.Mode == TriggerOutputMode.Analog ? Visibility.Visible : Visibility.Collapsed;
        if (_triggerDynamicPanel is { } dynamicPanel) dynamicPanel.Visibility = s.ActivationMode == TriggerActivationMode.Dynamic ? Visibility.Visible : Visibility.Collapsed;
        if (_triggerPreset is { } preset)
            preset.Text = ST("Preset", "当前曲线：") + " " + ((s.Curve25,s.Curve50,s.Curve75) switch {
                (25,50,75) => ST("Linear","线性"), (10,30,60) => ST("Fine","细腻"), (40,70,90) => ST("Fast","快速"), _ => ST("Custom","自定义") });
        if (s.Mode == TriggerOutputMode.Analog && _triggerCurve is { } curve) DrawTriggerCurve(curve, s);
        RefreshTriggerPreview(row);
    }

    private void AddTriggerSlider(StackPanel panel, string text, Func<TriggerTuning,int> read,
        Func<TriggerTuning,int,TriggerTuning> write, Func<TriggerTuning,int> min, Func<TriggerTuning,int> max, string help)
    {
        var grid = new Grid { Margin=new Thickness(0,3,0,3) };
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width=new GridLength(165) });
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width=new GridLength(86) });
        grid.Children.Add(StickHelpLabel(text,help));
        var slider = new Slider { Minimum=0, Maximum=100, TickFrequency=1, IsSnapToTickEnabled=true, IsMoveToPointEnabled=true, SmallChange=1, LargeChange=5, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(4,0,4,0) };
        Grid.SetColumn(slider,1); grid.Children.Add(slider);
        var field = new TextBox { Style=(Style)FindResource("MotionNumericInputStyle"),Width=double.NaN,HorizontalAlignment=HorizontalAlignment.Stretch,TextAlignment=TextAlignment.Right,Margin=new Thickness(3,0,0,0),Padding=new Thickness(4,0,4,0) };
        var valueBox = new DockPanel { LastChildFill=true };
        var unit = new TextBlock { Text="%",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,0,0,0),Style=(Style)FindResource("CaptionStyle") };
        DockPanel.SetDock(unit,Dock.Right); valueBox.Children.Add(unit); valueBox.Children.Add(field);
        Grid.SetColumn(valueBox,2);grid.Children.Add(valueBox);panel.Children.Add(grid);
        _triggerControls.Add(s=>{slider.Minimum=min(s);slider.Maximum=max(s);slider.Value=read(s);field.Text=read(s).ToString(CultureInfo.CurrentCulture);});
        slider.ValueChanged += (_,_) => { if (!_stickRefreshing) ChangeTrigger(s=>write(s,Math.Clamp((int)Math.Round(slider.Value),min(s),max(s)))); };
        void Commit()
        {
            if (_stickEditorRow is not { IsTrigger:true } row || _stickRefreshing) return;
            if (int.TryParse(field.Text,NumberStyles.Integer,CultureInfo.CurrentCulture,out int v))
                ChangeTrigger(s=>write(s,Math.Clamp(v,min(s),max(s))));
            field.Text=read(row.GamepadTriggerTuning).ToString(CultureInfo.CurrentCulture);
        }
        field.Tag=(Action)Commit;field.LostFocus+=(_,_)=>Commit();
        field.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){Commit();e.Handled=true;}};
    }

    private (Canvas,TextBlock,TextBlock) MakeTriggerBar(StackPanel parent,string title)
    {
        var label=new TextBlock { Text=title,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,4,0,0) };
        var canvas=new Canvas { Width=440,Height=22,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,2,0,0) };
        var value=new TextBlock { Style=(Style)FindResource("CaptionStyle"),TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap };
        parent.Children.Add(label);parent.Children.Add(canvas);parent.Children.Add(value);
        return (canvas,value,label);
    }

    private sealed record TriggerBarVisual(double First, double Second, bool Regions, bool Digital, Line Extreme, Line Threshold, Line Current);

    private static void DrawTriggerBar(Canvas canvas, double first, double second, double? current, bool regions, bool digital=false, TriggerRuntimeSnapshot? actual=null)
    {
        if (canvas.Tag is not TriggerBarVisual visual || visual.First != first || visual.Second != second ||
            visual.Regions != regions || visual.Digital != digital)
        {
            canvas.Children.Clear();
            void Fill(double start,double end, System.Windows.Media.Brush brush)
            {
                var rect=new Rectangle { Width=440*(end-start)/100,Height=18,Fill=brush };
                Canvas.SetLeft(rect,440*start/100);Canvas.SetTop(rect,2);canvas.Children.Add(rect);
            }
            Fill(0,100,PlotFill);
            if(regions) { Fill(0,first,DeadFill);Fill(first,second,digital?SaturationFill:ActiveFill);Fill(second,100,digital?ActiveFill:SaturationFill); }
            var extreme = new Line { Y1=0,Y2=22,Stroke=PlotOutline,StrokeThickness=1.4,StrokeDashArray=new DoubleCollection {3,2}, RenderTransform=new TranslateTransform() };
            var threshold = new Line { Y1=0,Y2=22,Stroke=PlotThreshold,StrokeThickness=2,RenderTransform=new TranslateTransform() };
            var pointer = new Line { Y1=0,Y2=22,Stroke=Primary,StrokeThickness=3,RenderTransform=new TranslateTransform() };
            canvas.Children.Add(extreme); canvas.Children.Add(threshold); canvas.Children.Add(pointer);
            visual = new TriggerBarVisual(first, second, regions, digital, extreme, threshold, pointer);
            canvas.Tag = visual;
        }
        void Move(Line line, double? position)
        {
            line.Visibility = position.HasValue ? Visibility.Visible : Visibility.Collapsed;
            if (position.HasValue) ((TranslateTransform)line.RenderTransform).X = 440 * position.Value / 100;
        }
        Move(visual.Extreme, actual is TriggerRuntimeSnapshot state && state.Mode == TriggerActivationMode.Dynamic && state.Phase != TriggerActivationPhase.Waiting ? state.Extreme * 100.0 / 255 : null);
        Move(visual.Threshold, actual is TriggerRuntimeSnapshot next && next.NextThreshold <= 255 ? next.NextThreshold * 100.0 / 255 : null);
        Move(visual.Current, current);
    }

    private void RefreshTriggerPreview(AnalogBindingRowViewModel row)
    {
        if (_triggerRawBar is not { } rawBar || _triggerOutputBar is not { } outputBar || _triggerRawText is not { } rawText || _triggerOutputText is not { } outputText) return;
        var s=row.GamepadTriggerTuning;
        var snap=_viewModel.StickPreviewSnapshot;
        var actual = row.Source==AnalogInputSource.LeftTrigger ? snap.LeftTriggerRuntime : snap.RightTriggerRuntime;
        byte raw = actual.Raw;
        double r=raw*100.0/255;
        bool digital=!row.IsGamepadTrigger || s.Mode==TriggerOutputMode.Digital;
        bool analog=!digital && s.Mode==TriggerOutputMode.Analog;
        bool ready=snap.Ep81Ready;
        double? current=ready?r:null;
        bool pressed=actual.Phase==TriggerActivationPhase.Pressed;
        if (_triggerOutputLabel is { } outputLabel)
            outputLabel.Text = digital ? ST("TriggerActualState", "实际数字触发状态") : ST("Preview", "调校后（计算预览）");
        if(digital)
        {
            int release=TriggerTuningMath.ThresholdCode(s.ReleasePercent),press=TriggerTuningMath.ThresholdCode(s.PressPercent);
            // Shading is the edit preview; the live marker and state belong to the applied profile.
            DrawTriggerBar(rawBar,release*100.0/255,press*100.0/255,current,true,true,ready?actual:null);
            DrawTriggerBar(outputBar,0,0,ready?(pressed?100:0):null,false);
            outputText.Text=!ready?ST("Unavailable","无实时输入"):pressed?ST("TriggerActualPressed","已按下"):ST("TriggerActualReleased","已释放");
        }
        else
        {
            DrawTriggerBar(rawBar,s.Inner,s.Full,current,analog);
            byte value=TriggerTuningMath.Apply(raw,s,false);
            DrawTriggerBar(outputBar,analog?s.Anti:0,analog?s.Maximum:100,ready?value*100.0/255:null,analog);
            outputText.Text=ready?$"{value*100.0/255:0.0}% · {value}/255":ST("Unavailable","无实时输入");
        }
        if (_triggerStateText is { } stateText)
        {
            string mode = actual.Mode == TriggerActivationMode.Dynamic ? ST("TriggerDynamic","动态快速触发") : ST("TriggerFixed","固定触发");
            string phase = actual.Phase switch {
                TriggerActivationPhase.Pressed => ST("TriggerActualPressed","已按下"),
                TriggerActivationPhase.LocallyReleased => ST("TriggerLocalRelease","局部已释放"),
                _ => ST("TriggerWaiting","待首次触发") };
            string next = actual.NextThreshold > 255 ? ST("TriggerBeyondRange","需进一步释放才能再次触发") :
                (pressed?ST("TriggerNextRelease","下一释放位置"):ST("TriggerNextPress","下一触发位置")) + $" {actual.NextThreshold*100.0/255:0.0}%";
            string extreme = actual.Mode == TriggerActivationMode.Dynamic && actual.Phase != TriggerActivationPhase.Waiting ?
                " · " + (pressed?ST("TriggerPeak","峰值"):ST("TriggerTrough","谷值")) + $" {actual.Extreme*100.0/255:0.0}%" : "";
            stateText.Text = ready ? ST("TriggerAppliedState","实际（已应用设置）") + " · " + mode + " · " + phase + extreme + " · " + next : ST("Unavailable","无实时输入");
        }
        if (_triggerLegend is { } legend)
            legend.Text=digital?ST("TriggerDigitalCaption","底色为编辑阈值区域；棕色线为实际下一阈值，灰色虚线为实际峰谷。"):
                analog?ST("TriggerAnalogCaption","灰色：内死区；蓝色：有效行程；黄色：饱和区。") + " " + ST("TriggerOutputCaption","输出图：灰色为反死区以内，蓝色为有效幅度，黄色为最大输出以上。"):
                ST("TriggerRawCaption","原始直通 · 软件模拟调校未启用。");
        rawText.Text=ready?$"{r:0.0}% · {raw}/255":ST("Unavailable","无实时输入");
    }

    private static void DrawTriggerCurve(Canvas canvas, TriggerTuning s)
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
        Shade(0,s.Inner,DeadFill);Shade(s.Full,100,SaturationFill);
        for(int i=0;i<=100;i+=25)
        {
            canvas.Children.Add(new Line { X1=left,X2=X(100),Y1=Y(i),Y2=Y(i),Stroke=PlotGrid });
            canvas.Children.Add(new Line { X1=X(i),X2=X(i),Y1=top,Y2=Y(0),Stroke=PlotGrid });
            Label(i+"%",0,Y(i)-6,32,TextAlignment.Right);Label(i+"%",X(i)-16,Y(0)+3,32,TextAlignment.Center);
        }
        canvas.Children.Add(new Line { X1=X(0),Y1=Y(0),X2=X(100),Y2=Y(100),Stroke=PlotOutline,StrokeDashArray=new DoubleCollection {4,3} });
        var line=new Polyline { Stroke=Primary,StrokeThickness=2 };
        for(int i=0;i<=255;i++)
        {
            double x=X(i*100.0/255), y=Y(TriggerTuningMath.Apply((byte)i,s,false)*100.0/255);
            if(i>0) line.Points.Add(new Point(x,line.Points[line.Points.Count-1].Y));
            line.Points.Add(new Point(x,y));
        }
        canvas.Children.Add(line);
        Label(ST("CurveActive","当前幅度响应"),left,153,width,TextAlignment.Center);
    }
}
