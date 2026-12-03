// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using D10Motion.Protocol.Contracts;
using D10MotionControl.Localization;
using D10MotionControl.ViewModels;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using StackPanel = System.Windows.Controls.StackPanel;
using TextBlock = System.Windows.Controls.TextBlock;
using Canvas = System.Windows.Controls.Canvas;
using Grid = System.Windows.Controls.Grid;
using Border = System.Windows.Controls.Border;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ToolTipService = System.Windows.Controls.ToolTipService;

namespace D10MotionControl;

public partial class MainWindow
{
    private readonly List<ComboBox> _directionCombos = new();
    private readonly List<Border> _directionTiles = new();
    private readonly List<TextBlock> _directionTileText = new();
    private Ellipse? _directionDeadzone, _directionDot;
    private TextBlock? _directionRawText;
    private Slider? _directionThreshold;
    private TextBox? _directionThresholdText;
    private bool _directionRefreshing;
    private static string SD(string key) => LocalizationService.GetText("Loc.StickDirections." + key, key);

    private void ClearStickDirectionEditor()
    {
        _directionCombos.Clear(); _directionTiles.Clear(); _directionTileText.Clear();
        _directionDeadzone = _directionDot = null;
        _directionRawText = null; _directionThreshold = null; _directionThresholdText = null;
    }

    private void OpenStickDirectionEditor(AnalogBindingRowViewModel row)
    {
        StickTuningTitle.Text = row.DisplayName + " · " + SD("Title");
        var previews = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        StickTuningPreviewContent.Children.Add(previews);
        var (plot, rawText) = MakeStickPlot(previews, ST("Raw", "实体输入"));
        _directionRawText = rawText;
        plot.Children.Add(new Ellipse { Width = 128, Height = 128, Fill = PlotFill, Stroke = PlotOutline });
        for (int i = 0; i < 8; i++)
        {
            double angle = (i * 45 + 22.5) * Math.PI / 180;
            plot.Children.Add(new Line { X1 = 64, Y1 = 64, X2 = 64 + 64 * Math.Cos(angle), Y2 = 64 - 64 * Math.Sin(angle), Stroke = PlotGrid });
        }
        var deadzone = new Ellipse { Fill = DeadFill, Stroke = PlotOutline };
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Primary };
        _directionDeadzone = deadzone; _directionDot = dot;
        plot.Children.Add(deadzone); plot.Children.Add(dot);
        var previewPanel = new StackPanel { Width = 246, Margin = new Thickness(6,0,0,0) };
        previews.Children.Add(previewPanel);
        previewPanel.Children.Add(new TextBlock { Text = SD("Preview"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontWeight = FontWeights.SemiBold });
        var tiles = new Grid { Width = 216, Height = 128, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < 3; i++) tiles.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 2; i++) tiles.RowDefinitions.Add(new RowDefinition());
        previewPanel.Children.Add(tiles);
        var labels = new[] { SD("Up"), SD("Down"), SD("Left"), SD("Right") };
        for (int i = 0; i < 4; i++)
        {
            var name = new TextBlock { Text = labels[i], TextAlignment = TextAlignment.Center, Style = (Style)FindResource("CaptionStyle") };
            var value = new TextBlock { TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; content.Children.Add(name); content.Children.Add(value);
            var tile = new Border { Margin = new Thickness(3), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = content };
            Grid.SetColumn(tile, i == 2 ? 0 : i == 3 ? 2 : 1); Grid.SetRow(tile, i == 0 ? 0 : 1);
            tiles.Children.Add(tile); _directionTiles.Add(tile); _directionTileText.Add(value);
        }
        var panel = StickTuningContent;
        AddStickHeading(panel, SD("Bindings"));
        var presets = new StackPanel { Orientation = Orientation.Horizontal }; panel.Children.Add(presets);
        AddStickButton(presets, "WASD", () => ChangeStickDirections(s => s with { Up = new(VirtualKeyboardKey.W), Down = new(VirtualKeyboardKey.S), Left = new(VirtualKeyboardKey.A), Right = new(VirtualKeyboardKey.D) }));
        AddStickButton(presets, SD("Arrows"), () => ChangeStickDirections(s => s with { Up = new(VirtualKeyboardKey.ArrowUp), Down = new(VirtualKeyboardKey.ArrowDown), Left = new(VirtualKeyboardKey.ArrowLeft), Right = new(VirtualKeyboardKey.ArrowRight) }));
        var options = new[] { new BindingTargetOption("none", SD("Unassigned"), "") }.Concat(_viewModel.InputMapping.KeyboardPaletteOptions).ToArray();
        var bindings = new Grid(); bindings.ColumnDefinitions.Add(new ColumnDefinition()); bindings.ColumnDefinitions.Add(new ColumnDefinition());
        bindings.RowDefinitions.Add(new RowDefinition()); bindings.RowDefinitions.Add(new RowDefinition()); panel.Children.Add(bindings);
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            var cell = new StackPanel { Margin = new Thickness(0,4,8,4) }; Grid.SetColumn(cell, i % 2); Grid.SetRow(cell, i / 2); bindings.Children.Add(cell);
            cell.Children.Add(new TextBlock { Text = labels[i] });
            var combo = new ComboBox { ItemsSource = options, DisplayMemberPath = "Display", SelectedValuePath = "Id", Margin = new Thickness(0,3,0,0) };
            cell.Children.Add(combo); _directionCombos.Add(combo);
            combo.SelectionChanged += (_,_) => { if (!_directionRefreshing && combo.SelectedValue is string id) ChangeStickDirections(s => s.WithKey(index, InputMappingViewModel.ParseDirectionKey(id))); };
        }
        AddStickHeading(panel, SD("Trigger"));
        var thresholdRow = new Grid { Margin = new Thickness(0,4,0,4) };
        thresholdRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) }); thresholdRow.ColumnDefinitions.Add(new ColumnDefinition()); thresholdRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        var thresholdLabel = new TextBlock { Text = SD("Threshold"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }; thresholdLabel.ToolTip = SD("ThresholdHelp"); ToolTipService.SetInitialShowDelay(thresholdLabel,300); ToolTipService.SetBetweenShowDelay(thresholdLabel,100);
        thresholdRow.Children.Add(thresholdLabel);
        var slider = new Slider { Minimum = 5, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = 5, VerticalAlignment = VerticalAlignment.Center }; _directionThreshold = slider;
        Grid.SetColumn(slider,1); thresholdRow.Children.Add(slider);
        var box = new TextBox { Style = (Style)FindResource("MotionNumericInputStyle"), Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4,0,4,0), Margin = new Thickness(3,0,0,0), TextAlignment = TextAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center }; _directionThresholdText = box;
        var valueBox = new DockPanel { LastChildFill = true };
        var unit = new TextBlock { Text = "%", Style = (Style)FindResource("CaptionStyle"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3,0,0,0) };
        DockPanel.SetDock(unit, Dock.Right); valueBox.Children.Add(unit); valueBox.Children.Add(box);
        Grid.SetColumn(valueBox,2); thresholdRow.Children.Add(valueBox); panel.Children.Add(thresholdRow);
        slider.ValueChanged += (_,_) => { if (!_directionRefreshing) ChangeStickDirections(s => s with { ActivationThresholdPercent = (int)slider.Value }); };
        void Commit() { if (int.TryParse(box.Text.TrimEnd('%'), NumberStyles.Integer, CultureInfo.CurrentCulture, out int value)) ChangeStickDirections(s => s with { ActivationThresholdPercent = Math.Clamp(value,5,100) }); RefreshStickDirectionControls(); }
        box.Tag = (Action)Commit; box.LostKeyboardFocus += (_,_) => Commit(); box.KeyDown += (_,e) => { if (e.Key == System.Windows.Input.Key.Enter) { Commit(); e.Handled = true; } };
        panel.Children.Add(new TextBlock { Text = SD("Explanation"), TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("CaptionStyle") });
        StickTuningOverlay.Visibility = Visibility.Visible;
        RefreshStickDirectionControls();
    }
    private void ChangeStickDirections(Func<StickDirectionMapping, StickDirectionMapping> change)
    {
        if (_directionRefreshing || !CanEditInputMapping || _stickEditorRow is not { IsStickDirections: true } row || !ReferenceEquals(row, _viewModel.InputMapping.SelectedAnalogBinding)) return;
        row.StickDirectionMapping = change(row.StickDirectionMapping);
        RefreshStickDirectionControls();
    }
    private void RefreshStickDirectionControls()
    {
        if (_stickEditorRow is not { IsStickDirections: true } row) return;
        var mapping = row.StickDirectionMapping;
        _directionRefreshing = true;
        for (int i = 0; i < _directionCombos.Count; i++)
        {
            var combo = _directionCombos[i]; combo.SelectedValue = InputMappingViewModel.DirectionKeyId(mapping.Get(i));
            _directionTileText[i].Text = (combo.SelectedItem as BindingTargetOption)?.Display ?? SD("Unassigned");
        }
        if (_directionThreshold is { } slider) slider.Value = mapping.ActivationThresholdPercent;
        if (_directionThresholdText is { } box) box.Text = mapping.ActivationThresholdPercent.ToString(CultureInfo.CurrentCulture);
        if (_directionDeadzone is { } deadzone)
        {
            deadzone.Width = deadzone.Height = 128 * mapping.ActivationThresholdPercent / 100.0;
            Canvas.SetLeft(deadzone, (128 - deadzone.Width) / 2); Canvas.SetTop(deadzone, (128 - deadzone.Height) / 2);
        }
        _directionRefreshing = false;
        RefreshStickDirectionPreview(row);
    }
    private void RefreshStickDirectionPreview(AnalogBindingRowViewModel row)
    {
        if (_directionDot is not { } dot || _directionRawText is not { } text) return;
        var snapshot = _viewModel.StickPreviewSnapshot;
        bool left = row.Source == AnalogInputSource.LeftStick;
        short x = (short)(left ? snapshot.PhysicalLx : snapshot.PhysicalRx), y = (short)(left ? snapshot.PhysicalLy : snapshot.PhysicalRy);
        int mask = snapshot.Ep81Ready ? StickDirectionMath.GetMask(x,y,row.StickDirectionMapping.ActivationThresholdPercent) : 0;
        dot.Visibility = snapshot.Ep81Ready ? Visibility.Visible : Visibility.Hidden;
        Canvas.SetLeft(dot, 60 + 64 * StickTuningMath.Normalize(x)); Canvas.SetTop(dot, 60 - 64 * StickTuningMath.Normalize(y));
        text.Text = snapshot.Ep81Ready ? $"X {x}  Y {y}" : ST("Unavailable", "无实时输入");
        for (int i = 0; i < _directionTiles.Count; i++)
        {
            bool active = (mask & (1 << i)) != 0 && row.StickDirectionMapping.Get(i).Key != VirtualKeyboardKey.None;
            _directionTiles[i].Background = active ? ActiveFill : PlotFill;
            _directionTiles[i].BorderBrush = active ? Primary : PlotGrid;
        }
    }
}
