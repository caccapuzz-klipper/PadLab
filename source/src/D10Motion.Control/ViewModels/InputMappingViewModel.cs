// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;
using D10MotionControl.Localization;

namespace D10MotionControl.ViewModels;

public sealed class NamedOption<T> : ObservableObject
{
    private string _display;

    public NamedOption(T value, string display)
    {
        Value = value;
        _display = display;
    }

    public T Value { get; }
    public string Display
    {
        get => _display;
        private set => SetProperty(ref _display, value);
    }

    public void RefreshDisplay(string display) => Display = display;
}
public sealed class BindingTargetOption : ObservableObject
{
    private string _display;
    private string _group;
    private string _boundSources = string.Empty;

    public BindingTargetOption(string id, string display, string group)
    {
        Id = id;
        _display = display;
        _group = group;
    }

    public string Id { get; }
    public string Display
    {
        get => _display;
        private set => SetProperty(ref _display, value);
    }

    public string Group
    {
        get => _group;
        private set => SetProperty(ref _group, value);
    }

    public string BoundSources
    {
        get => _boundSources;
        private set => SetProperty(ref _boundSources, value);
    }

    public void SetBoundSources(string value) => BoundSources = value ?? string.Empty;

    public void RefreshPresentation(string display, string group)
    {
        Display = display;
        Group = group;
    }
}

public sealed class ButtonBindingRowViewModel : ObservableObject
{
    private readonly Func<D10InputSource, string, string> _targetDisplayResolver;
    private readonly Func<D10InputSource, string, string> _diagramTargetDisplayResolver;
    private string _displayName;
    private string _selectedTargetId;
    private int _wheelStepCount;
    private bool _wheelRepeatWhileHeld;
    private int _wheelRepeatIntervalMilliseconds;

    public ButtonBindingRowViewModel(
        D10InputSource source,
        string displayName,
        string selectedTargetId,
        int wheelStepCount,
        bool wheelRepeatWhileHeld,
        int wheelRepeatIntervalMilliseconds,
        Func<D10InputSource, string, string> targetDisplayResolver,
        Func<D10InputSource, string, string> diagramTargetDisplayResolver)
    {
        Source = source;
        _displayName = displayName;
        _selectedTargetId = selectedTargetId;
        _wheelStepCount = Math.Clamp(wheelStepCount, 1, 20);
        _wheelRepeatWhileHeld = wheelRepeatWhileHeld;
        _wheelRepeatIntervalMilliseconds = Math.Clamp(wheelRepeatIntervalMilliseconds, 10, 1000);
        _targetDisplayResolver = targetDisplayResolver;
        _diagramTargetDisplayResolver = diagramTargetDisplayResolver;
    }

    public D10InputSource Source { get; }
    public string DisplayName
    {
        get => _displayName;
        private set => SetProperty(ref _displayName, value);
    }
    public bool IsRearButton => Source is D10InputSource.M1 or D10InputSource.M2;
    public string TargetDisplay => _targetDisplayResolver(Source, _selectedTargetId);
    public string DiagramTargetDisplay => _diagramTargetDisplayResolver(Source, _selectedTargetId);

    public string SelectedTargetId
    {
        get => _selectedTargetId;
        set
        {
            if (SetProperty(ref _selectedTargetId, value))
            {
                OnPropertyChanged(nameof(TargetDisplay));
                OnPropertyChanged(nameof(DiagramTargetDisplay));
                OnPropertyChanged(nameof(IsDigitalWheelBinding));
            }
        }
    }

    public int WheelStepCount
    {
        get => _wheelStepCount;
        set => SetProperty(ref _wheelStepCount, Math.Clamp(value, 1, 20));
    }

    public bool WheelRepeatWhileHeld
    {
        get => _wheelRepeatWhileHeld;
        set => SetProperty(ref _wheelRepeatWhileHeld, value);
    }

    public int WheelRepeatIntervalMilliseconds
    {
        get => _wheelRepeatIntervalMilliseconds;
        set => SetProperty(ref _wheelRepeatIntervalMilliseconds, Math.Clamp(value, 10, 1000));
    }

    public bool IsDigitalWheelBinding =>
        SelectedTargetId.StartsWith("mouse:Wheel", StringComparison.Ordinal);

    public void RefreshLocalizedPresentation(string displayName)
    {
        DisplayName = displayName;
        RefreshTargetDisplay();
    }

    public void RefreshTargetDisplay()
    {
        OnPropertyChanged(nameof(TargetDisplay));
        OnPropertyChanged(nameof(DiagramTargetDisplay));
        OnPropertyChanged(nameof(IsDigitalWheelBinding));
    }
}

public sealed class AnalogBindingRowViewModel : ObservableObject
{
    private readonly Func<AnalogInputSource, string, string> _targetDisplayResolver;
    private readonly Func<AnalogInputSource, string, string> _diagramTargetDisplayResolver;
    private string _displayName;
    private string _selectedTargetId;
    private int _sensitivityPercent;
    private int _scrollSensitivityPercent;
    private double _deadzonePercent;
    private int _lowSpeedEndPercent;
    private int _lowSpeedGainPercent;
    private double _middleGainPercent;
    private int _highSpeedStartPercent;
    private double _highSpeedGainStepPerPercent;
    private bool _invertX;
    private bool _invertY;

    public AnalogBindingRowViewModel(
        AnalogInputSource source,
        string displayName,
        string selectedTargetId,
        int sensitivityPercent,
        int scrollSensitivityPercent,
        double deadzonePercent,
        int lowSpeedEndPercent,
        int lowSpeedGainPercent,
        double middleGainPercent,
        int highSpeedStartPercent,
        double highSpeedGainStepPerPercent,
        bool invertX,
        bool invertY,
        Func<AnalogInputSource, string, string> targetDisplayResolver,
        Func<AnalogInputSource, string, string> diagramTargetDisplayResolver)
    {
        Source = source;
        _displayName = displayName;
        _selectedTargetId = selectedTargetId;
        _sensitivityPercent = Math.Clamp(sensitivityPercent, 10, 300);
        _scrollSensitivityPercent = Math.Clamp(scrollSensitivityPercent, 10, 300);
        _deadzonePercent = Math.Round(Math.Clamp(deadzonePercent, 0.0, 20.0), 1, MidpointRounding.AwayFromZero);
        _lowSpeedEndPercent = Math.Clamp(lowSpeedEndPercent, 0, 70);
        _lowSpeedGainPercent = Math.Clamp(lowSpeedGainPercent, 20, 120);
        _middleGainPercent = Math.Clamp(middleGainPercent, Math.Max(50.0, _lowSpeedGainPercent), 200.0);
        _highSpeedStartPercent = Math.Clamp(highSpeedStartPercent, Math.Max(50, _lowSpeedEndPercent + 10), 100);
        _highSpeedGainStepPerPercent = Math.Clamp(highSpeedGainStepPerPercent, 0.0, 0.100);
        _invertX = invertX;
        _invertY = invertY;
        _targetDisplayResolver = targetDisplayResolver;
        _diagramTargetDisplayResolver = diagramTargetDisplayResolver;
    }

    public AnalogInputSource Source { get; }
    public string DisplayName
    {
        get => _displayName;
        private set => SetProperty(ref _displayName, value);
    }
    public string TargetDisplay => _targetDisplayResolver(Source, _selectedTargetId);
    public string DiagramTargetDisplay => _diagramTargetDisplayResolver(Source, _selectedTargetId);
    private StickTuning _gamepadStickTuning = new();
    public StickTuning GamepadStickTuning
    {
        get => _gamepadStickTuning;
        set => SetProperty(ref _gamepadStickTuning, value);
    }
    private TriggerTuning _gamepadTriggerTuning = new();
    public TriggerTuning GamepadTriggerTuning
    {
        get => _gamepadTriggerTuning;
        set => SetProperty(ref _gamepadTriggerTuning, value);
    }
    private StickDirectionMapping _stickDirectionMapping = new();
    public StickDirectionMapping StickDirectionMapping
    {
        get => _stickDirectionMapping;
        set => SetProperty(ref _stickDirectionMapping, value);
    }
    public bool IsStickDirections => IsStick && _selectedTargetId == "stick-directions";
    public bool IsGamepadTrigger => IsTrigger && (_selectedTargetId == "native" || _selectedTargetId.StartsWith("gamepad-axis:", StringComparison.Ordinal));
    public bool IsTriggerTunable => IsTrigger && _selectedTargetId != "none";
    public bool IsGamepadStick => IsStick && (_selectedTargetId == "native" || _selectedTargetId.StartsWith("gamepad-axis:", StringComparison.Ordinal));
    public bool IsStick => Source is AnalogInputSource.LeftStick or AnalogInputSource.RightStick;
    public bool IsTrigger => Source is AnalogInputSource.LeftTrigger or AnalogInputSource.RightTrigger;
    public bool IsMouseAxis => _selectedTargetId.StartsWith("mouse-axis:", StringComparison.Ordinal);
    public bool IsMouseControl => string.Equals(_selectedTargetId, "mouse-axis:MouseControl", StringComparison.Ordinal);
    public bool IsScrollAxis => _selectedTargetId is "mouse-axis:VerticalScroll" or "mouse-axis:HorizontalScroll" or "mouse-axis:FourWayScroll";

    public string SelectedTargetId
    {
        get => _selectedTargetId;
        set
        {
            if (SetProperty(ref _selectedTargetId, value))
            {
                OnPropertyChanged(nameof(TargetDisplay));
                OnPropertyChanged(nameof(DiagramTargetDisplay));
                OnPropertyChanged(nameof(IsGamepadStick));
                OnPropertyChanged(nameof(IsStickDirections));
                OnPropertyChanged(nameof(IsGamepadTrigger));
                OnPropertyChanged(nameof(IsTriggerTunable));
                OnPropertyChanged(nameof(IsMouseAxis));
                OnPropertyChanged(nameof(IsMouseControl));
                OnPropertyChanged(nameof(IsScrollAxis));
            }
        }
    }

    public int SensitivityPercent
    {
        get => _sensitivityPercent;
        set
        {
            if (SetProperty(ref _sensitivityPercent, Math.Clamp(value, 10, 300)))
            {
                OnPropertyChanged(nameof(FullStickOutputPercent));
                OnPropertyChanged(nameof(FullStickOutputText));
            }
        }
    }

    public int ScrollSensitivityPercent
    {
        get => _scrollSensitivityPercent;
        set => SetProperty(ref _scrollSensitivityPercent, Math.Clamp(value, 10, 300));
    }

    public double DeadzonePercent
    {
        get => _deadzonePercent;
        set => SetProperty(
            ref _deadzonePercent,
            Math.Round(Math.Clamp(value, 0.0, 20.0), 1, MidpointRounding.AwayFromZero));
    }

    public int LowSpeedEndPercent
    {
        get => _lowSpeedEndPercent;
        set
        {
            int clamped = Math.Clamp(value, 0, 70);
            if (SetProperty(ref _lowSpeedEndPercent, clamped))
            {
                if (_highSpeedStartPercent < clamped + 10)
                {
                    HighSpeedStartPercent = clamped + 10;
                }
                NotifyCurveDerivedProperties();
            }
        }
    }

    public int LowSpeedGainPercent
    {
        get => _lowSpeedGainPercent;
        set
        {
            int clamped = Math.Clamp(value, 20, 120);
            if (SetProperty(ref _lowSpeedGainPercent, clamped))
            {
                if (_middleGainPercent < clamped)
                {
                    MiddleGainPercent = clamped;
                }
                NotifyCurveDerivedProperties();
            }
        }
    }

    public double MiddleGainPercent
    {
        get => _middleGainPercent;
        set
        {
            double clamped = Math.Clamp(value, Math.Max(50.0, _lowSpeedGainPercent), 200.0);
            if (SetProperty(ref _middleGainPercent, clamped))
            {
                NotifyCurveDerivedProperties();
            }
        }
    }

    public int HighSpeedStartPercent
    {
        get => _highSpeedStartPercent;
        set
        {
            int clamped = Math.Clamp(value, Math.Max(50, _lowSpeedEndPercent + 10), 100);
            if (SetProperty(ref _highSpeedStartPercent, clamped))
            {
                NotifyCurveDerivedProperties();
            }
        }
    }

    public double HighSpeedGainStepPerPercent
    {
        get => _highSpeedGainStepPerPercent;
        set
        {
            double clamped = Math.Clamp(value, 0.0, 0.100);
            if (SetProperty(ref _highSpeedGainStepPerPercent, clamped))
            {
                NotifyCurveDerivedProperties();
            }
        }
    }

    public double FullStickCurvePercent => EvaluateCurve(1.0) * 100.0;
    public double FullStickOutputPercent => SensitivityPercent * EvaluateCurve(1.0);
    public string FullStickOutputText => $"{FullStickOutputPercent:0.#}%";

    private void NotifyCurveDerivedProperties()
    {
        OnPropertyChanged(nameof(FullStickCurvePercent));
        OnPropertyChanged(nameof(FullStickOutputPercent));
        OnPropertyChanged(nameof(FullStickOutputText));
    }

    public double EvaluateCurve(double normalizedRadius)
    {
        double radius = Math.Clamp(normalizedRadius, 0.0, 1.0);
        double lowEnd = LowSpeedEndPercent / 100.0;
        double lowGain = LowSpeedGainPercent / 100.0;
        double middleGain = MiddleGainPercent / 100.0;
        double tailStart = HighSpeedStartPercent / 100.0;
        const double entryWidth = 0.02;

        if (radius <= lowEnd)
        {
            return lowGain * radius;
        }

        double usableEntryWidth = Math.Clamp(entryWidth, 0.0, Math.Max(0.0, tailStart - lowEnd));
        double startValue = lowGain * lowEnd;
        double x = radius - lowEnd;
        if (usableEntryWidth > double.Epsilon && x <= usableEntryWidth)
        {
            return startValue +
                   (lowGain * x) +
                   (((middleGain - lowGain) * x * x) / (2.0 * usableEntryWidth));
        }

        double entryContribution = usableEntryWidth * (lowGain + middleGain) * 0.5;
        double afterEntry = startValue + entryContribution;
        double entryEnd = lowEnd + usableEntryWidth;
        if (radius <= tailStart)
        {
            return afterEntry + (middleGain * Math.Max(0.0, radius - entryEnd));
        }

        double tailStartValue = afterEntry + (middleGain * Math.Max(0.0, tailStart - entryEnd));
        double tailX = radius - tailStart;
        double gainSlopePerRadius = HighSpeedGainStepPerPercent * 100.0;
        return tailStartValue +
               (middleGain * tailX) +
               (0.5 * gainSlopePerRadius * tailX * tailX);
    }

    public bool InvertX
    {
        get => _invertX;
        set => SetProperty(ref _invertX, value);
    }

    public bool InvertY
    {
        get => _invertY;
        set => SetProperty(ref _invertY, value);
    }

    public void RefreshLocalizedPresentation(string displayName)
    {
        DisplayName = displayName;
        RefreshTargetDisplay();
    }

    public void RefreshTargetDisplay()
    {
        OnPropertyChanged(nameof(TargetDisplay));
        OnPropertyChanged(nameof(DiagramTargetDisplay));
    }
}

public sealed class MacroStepEditorViewModel : ObservableObject
{
    private MacroStepKind _kind;
    private MacroStepTargetKind _targetKind;
    private MacroPhase _phase;
    private VirtualGamepadButton _button;
    private VirtualGamepadTrigger _trigger;
    private VirtualKeyboardKey _key;
    private KeyboardModifier _modifiers;
    private VirtualMouseAction _mouseAction;
    private int _delayMilliseconds;
    private int _recordedDelayMilliseconds;
    private bool _isTimingBoundary;
    private bool _useStandardDelayOverride;

    public MacroStepEditorViewModel(MacroStepDefinition definition)
    {
        _kind = definition.Kind;
        _targetKind = definition.TargetKind;
        _phase = definition.Phase;
        _button = definition.Button;
        _trigger = definition.Trigger;
        _key = definition.Key;
        _modifiers = definition.Modifiers;
        _mouseAction = definition.MouseAction;
        _delayMilliseconds = definition.DelayMilliseconds;
        _recordedDelayMilliseconds = definition.RecordedDelayMilliseconds <= 0 ? definition.DelayMilliseconds : definition.RecordedDelayMilliseconds;
        _isTimingBoundary = definition.IsTimingBoundary;
        _useStandardDelayOverride = definition.UseStandardDelayOverride;
    }

    public MacroStepKind Kind
    {
        get => _kind;
        set { if (SetProperty(ref _kind, value)) NotifyDisplay(); }
    }

    public MacroStepTargetKind TargetKind
    {
        get => _targetKind;
        set { if (SetProperty(ref _targetKind, value)) NotifyDisplay(); }
    }

    public MacroPhase Phase
    {
        get => _phase;
        set => SetProperty(ref _phase, value);
    }

    public VirtualGamepadButton Button
    {
        get => _button;
        set { if (SetProperty(ref _button, value)) NotifyDisplay(); }
    }

    public VirtualGamepadTrigger Trigger
    {
        get => _trigger;
        set { if (SetProperty(ref _trigger, value)) NotifyDisplay(); }
    }

    public VirtualKeyboardKey Key
    {
        get => _key;
        set { if (SetProperty(ref _key, value)) NotifyDisplay(); }
    }

    public KeyboardModifier Modifiers
    {
        get => _modifiers;
        set { if (SetProperty(ref _modifiers, value)) NotifyDisplay(); }
    }

    public VirtualMouseAction MouseAction
    {
        get => _mouseAction;
        set { if (SetProperty(ref _mouseAction, value)) NotifyDisplay(); }
    }

    public int DelayMilliseconds
    {
        get => _delayMilliseconds;
        set { if (SetProperty(ref _delayMilliseconds, Math.Clamp(value, 1, 60_000))) NotifyDisplay(); }
    }

    public int RecordedDelayMilliseconds
    {
        get => _recordedDelayMilliseconds;
        set => SetProperty(ref _recordedDelayMilliseconds, Math.Clamp(value, 1, 60_000));
    }

    public bool IsTimingBoundary
    {
        get => _isTimingBoundary;
        set => SetProperty(ref _isTimingBoundary, value);
    }

    public bool UseStandardDelayOverride
    {
        get => _useStandardDelayOverride;
        set => SetProperty(ref _useStandardDelayOverride, value);
    }

    public bool IsDelay => Kind == MacroStepKind.Delay;
    public bool IsButtonStep => Kind is MacroStepKind.Press or MacroStepKind.Release or MacroStepKind.Pulse;
    public string Display => BuildDisplay();
    public string Detail => Kind == MacroStepKind.Delay ? "" : BuildDetail();

    public MacroStepDefinition Build() => new()
    {
        Kind = Kind,
        TargetKind = TargetKind,
        Phase = Phase,
        Button = Button,
        Trigger = Trigger,
        Key = Key,
        Modifiers = Modifiers,
        MouseAction = MouseAction,
        DelayMilliseconds = DelayMilliseconds,
        RecordedDelayMilliseconds = RecordedDelayMilliseconds,
        IsTimingBoundary = IsTimingBoundary,
        UseStandardDelayOverride = UseStandardDelayOverride
    };

    private string BuildDisplay()
    {
        if (Kind == MacroStepKind.Delay)
        {
            return $"{DelayMilliseconds} ms";
        }

        string target = TargetKind switch
        {
            MacroStepTargetKind.GamepadButton => InputMappingViewModel.GetVirtualButtonName(Button),
            MacroStepTargetKind.GamepadTrigger => Trigger == VirtualGamepadTrigger.LeftTrigger ? "LT" : "RT",
            MacroStepTargetKind.KeyboardKey => InputMappingViewModel.GetKeyboardKeyDisplay(Key, Modifiers),
            MacroStepTargetKind.MouseAction => InputMappingViewModel.GetMouseActionDisplay(MouseAction),
            _ => LocalizationService.GetText("Loc.B3.Mapping.Generic.Input", "输入")
        };
        string verb = Kind switch
        {
            MacroStepKind.Press => "↓",
            MacroStepKind.Release => "↑",
            MacroStepKind.Pulse => LocalizationService.GetText("Loc.B3.Mapping.Step.Pulse", "点击"),
            _ => ""
        };
        return $"[{target} {verb}]";
    }

    private string BuildDetail() => TargetKind switch
    {
        MacroStepTargetKind.GamepadButton or MacroStepTargetKind.GamepadTrigger => LocalizationService.GetText("Loc.B3.Mapping.TargetType.Gamepad", "手柄"),
        MacroStepTargetKind.KeyboardKey => LocalizationService.GetText("Loc.B3.Mapping.TargetType.Keyboard", "键盘"),
        MacroStepTargetKind.MouseAction => LocalizationService.GetText("Loc.B3.Mapping.TargetType.Mouse", "鼠标"),
        _ => ""
    };

    public void RefreshLocalizedText() => NotifyDisplay();

    private void NotifyDisplay()
    {
        OnPropertyChanged(nameof(IsDelay));
        OnPropertyChanged(nameof(IsButtonStep));
        OnPropertyChanged(nameof(Display));
        OnPropertyChanged(nameof(Detail));
    }
}

public sealed class MacroEditorViewModel : ObservableObject
{
    private string _name;
    private MacroPlaybackMode _playbackMode;
    private int _standardDelayMilliseconds;
    private int _repeatIntervalMilliseconds;
    private bool _useRecordedDelays;
    private bool _showPressRelease;

    public MacroEditorViewModel(MacroDefinition definition)
    {
        Id = definition.Id;
        _name = definition.Name;
        _playbackMode = definition.PlaybackMode;
        _standardDelayMilliseconds = Math.Clamp(definition.StandardDelayMilliseconds <= 0 ? 50 : definition.StandardDelayMilliseconds, 1, 60_000);
        _repeatIntervalMilliseconds = Math.Clamp(definition.RepeatIntervalMilliseconds <= 0 ? 50 : definition.RepeatIntervalMilliseconds, 10, 60_000);
        _useRecordedDelays = definition.UseRecordedDelays;
        _showPressRelease = definition.ShowPressRelease;
        Steps = new ObservableCollection<MacroStepEditorViewModel>(
            definition.Steps.Select(step => new MacroStepEditorViewModel(step)));
        Steps.CollectionChanged += Steps_CollectionChanged;
        foreach (MacroStepEditorViewModel step in Steps)
        {
            step.PropertyChanged += Step_PropertyChanged;
        }
    }

    public event EventHandler? Changed;

    public Guid Id { get; }
    public ObservableCollection<MacroStepEditorViewModel> Steps { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public MacroPlaybackMode PlaybackMode
    {
        get => _playbackMode;
        set
        {
            if (SetProperty(ref _playbackMode, value))
            {
                OnPropertyChanged(nameof(Summary));
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }


    public int StandardDelayMilliseconds
    {
        get => _standardDelayMilliseconds;
        set
        {
            int normalized = Math.Clamp(value, 1, 60_000);
            if (SetProperty(ref _standardDelayMilliseconds, normalized))
            {
                ApplyTimingModeToSteps();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public int RepeatIntervalMilliseconds
    {
        get => _repeatIntervalMilliseconds;
        set
        {
            int normalized = Math.Clamp(value, 10, 60_000);
            if (SetProperty(ref _repeatIntervalMilliseconds, normalized))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool UseRecordedDelays
    {
        get => _useRecordedDelays;
        set
        {
            if (SetProperty(ref _useRecordedDelays, value))
            {
                ApplyTimingModeToSteps();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool ShowPressRelease
    {
        get => _showPressRelease;
        set
        {
            if (SetProperty(ref _showPressRelease, value))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public string Summary => LocalizationService.FormatText(
        "Loc.B3.Mapping.Macro.EventSummary",
        $"{Steps.Count(step => !step.IsDelay)} 个输入事件 · {InputMappingViewModel.GetMacroPlaybackDisplay(PlaybackMode)}");

    public void AddStep(MacroStepEditorViewModel step)
    {
        Steps.Add(step);
        OnPropertyChanged(nameof(Summary));
    }

    public void RemoveStep(MacroStepEditorViewModel step)
    {
        Steps.Remove(step);
        OnPropertyChanged(nameof(Summary));
    }

    public void DeleteTimelineEvent(MacroStepEditorViewModel step)
    {
        var phase = Steps.Where(item => item.Phase == step.Phase).ToList();
        int index = phase.IndexOf(step);
        for (int i = index - 1; i >= 0 && phase[i].IsDelay && phase[i].IsTimingBoundary; i--)
            RemoveStep(phase[i]);
        RemoveStep(step);
        // A new first event has no preceding input to separate from.
        if (!phase.Take(index).Any(item => !item.IsDelay))
        {
            foreach (var leading in Steps.Where(item => item.Phase == step.Phase)
                         .TakeWhile(item => item.IsDelay && item.IsTimingBoundary).ToArray())
                RemoveStep(leading);
        }
    }

    public MacroStepEditorViewModel? EditTimelineDelay(MacroPhase phase, IReadOnlyList<MacroStepEditorViewModel> steps,
        MacroStepEditorViewModel? nextEvent, bool automatic, int? value)
    {
        int index = steps.Count > 0 ? Steps.IndexOf(steps[0]) : Steps.IndexOf(nextEvent!);
        if (!automatic && value is null)
        {
            foreach (var step in steps) RemoveStep(step);
            return null;
        }
        // Replacing one displayed gap does not change any other gap or the global mode.
        int recorded = value ?? (steps.Count == 0 ? StandardDelayMilliseconds : steps[0].RecordedDelayMilliseconds);
        foreach (var step in steps) RemoveStep(step);
        var replacement = new MacroStepEditorViewModel(new MacroStepDefinition
        {
            Kind = MacroStepKind.Delay, Phase = phase,
            IsTimingBoundary = value is null, UseStandardDelayOverride = value is null,
            RecordedDelayMilliseconds = recorded, DelayMilliseconds = value ?? StandardDelayMilliseconds
        });
        Steps.Insert(index, replacement);
        return replacement;
    }

    public void MoveStep(MacroStepEditorViewModel step, int delta)
    {
        int oldIndex = Steps.IndexOf(step);
        if (oldIndex < 0)
        {
            return;
        }

        int newIndex = oldIndex + delta;
        if (newIndex < 0 || newIndex >= Steps.Count)
        {
            return;
        }

        Steps.Move(oldIndex, newIndex);
        OnPropertyChanged(nameof(Summary));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Summary));
        foreach (MacroStepEditorViewModel step in Steps)
        {
            step.RefreshLocalizedText();
        }
    }

    public MacroDefinition Build() => new()
    {
        Id = Id,
        Name = string.IsNullOrWhiteSpace(Name) ? "未命名宏" : Name.Trim(),
        PlaybackMode = PlaybackMode,
        StandardDelayMilliseconds = StandardDelayMilliseconds,
        RepeatIntervalMilliseconds = RepeatIntervalMilliseconds,
        UseRecordedDelays = UseRecordedDelays,
        ShowPressRelease = ShowPressRelease,
        Steps = Steps.Select(step => step.Build()).ToList()
    };

    public void ApplyTimingModeToSteps()
    {
        foreach (MacroStepEditorViewModel step in Steps.Where(step => step.IsDelay && step.IsTimingBoundary))
        {
            step.DelayMilliseconds = MacroStepDefinition.ResolveDelay(step.IsTimingBoundary, step.UseStandardDelayOverride,
                UseRecordedDelays, step.RecordedDelayMilliseconds, StandardDelayMilliseconds);
        }
    }

    private void Steps_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (MacroStepEditorViewModel step in e.OldItems)
            {
                step.PropertyChanged -= Step_PropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (MacroStepEditorViewModel step in e.NewItems)
            {
                step.PropertyChanged += Step_PropertyChanged;
            }
        }

        OnPropertyChanged(nameof(Summary));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Step_PropertyChanged(object? sender, PropertyChangedEventArgs e) =>
        Changed?.Invoke(this, EventArgs.Empty);
}

public sealed record InputMappingEditCheckpoint(
    InputMappingProfile Snapshot,
    bool WasDirty,
    long ChangeVersion);

public sealed class InputMappingViewModel : ObservableObject
{
    private readonly D10PipeClient _client;
    private readonly GuiFatalWriteGuard _fatalWriteGuard;
    private MacroEditorViewModel? _selectedMacro;
    private AnalogBindingRowViewModel? _selectedAnalogBinding;
    private bool _isDirty;
    private bool _isLoaded;
    private string _statusText = string.Empty;
    private LocalizedMessage? _statusPresentation = new(
        "Loc.B4.Mapping.Runtime.WaitBackend",
        "等待后台按键配置…");
    private InputMappingProfile _lastSaved = InputMappingProfile.CreateDefault();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _autoSaveCts;
    private long _changeVersion;
    private bool _deferAutoSave;
    private InputMappingProfile? _deferredPersistenceSnapshot;
    private bool _engineeringWorkspaceAuthorityActive;
    private bool _batchUpdatingDigitalWheelSettings;
    private bool _digitalWheelRepeatAllEnabled;
    private bool _digitalWheelRepeatIntervalAllEnabled;
    private int _digitalWheelRepeatIntervalAllMilliseconds = 50;

    public bool DigitalWheelRepeatAllEnabled
    {
        get => _digitalWheelRepeatAllEnabled;
        private set => SetProperty(ref _digitalWheelRepeatAllEnabled, value);
    }

    public bool DigitalWheelRepeatIntervalAllEnabled
    {
        get => _digitalWheelRepeatIntervalAllEnabled;
        private set => SetProperty(ref _digitalWheelRepeatIntervalAllEnabled, value);
    }

    public int DigitalWheelRepeatIntervalAllMilliseconds
    {
        get => _digitalWheelRepeatIntervalAllMilliseconds;
        private set => SetProperty(ref _digitalWheelRepeatIntervalAllMilliseconds, Math.Clamp(value, 10, 1000));
    }

    internal InputMappingViewModel(D10PipeClient client, GuiFatalWriteGuard fatalWriteGuard)
    {
        _client = client;
        _fatalWriteGuard = fatalWriteGuard;
        Bindings = new ObservableCollection<ButtonBindingRowViewModel>();
        AnalogBindings = new ObservableCollection<AnalogBindingRowViewModel>();
        Macros = new ObservableCollection<MacroEditorViewModel>();
        BindingTargetOptions = new ObservableCollection<BindingTargetOption>();
        ButtonPaletteOptions = new ObservableCollection<BindingTargetOption>();
        AnalogButtonPaletteOptions = new ObservableCollection<BindingTargetOption>();
        KeyboardPaletteOptions = new ObservableCollection<BindingTargetOption>();
        MousePaletteOptions = new ObservableCollection<BindingTargetOption>();
        MousePaletteView = CollectionViewSource.GetDefaultView(MousePaletteOptions);
        MousePaletteView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(BindingTargetOption.Group)));
        AnalogMousePaletteOptions = new ObservableCollection<BindingTargetOption>();
        AnalogGamepadAxisPaletteOptions = new ObservableCollection<BindingTargetOption>();
        AnalogMouseAxisPaletteOptions = new ObservableCollection<BindingTargetOption>();
        AnalogMousePaletteView = CollectionViewSource.GetDefaultView(AnalogMousePaletteOptions);
        AnalogMousePaletteView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(BindingTargetOption.Group)));
        KeyboardPaletteView = CollectionViewSource.GetDefaultView(KeyboardPaletteOptions);
        KeyboardPaletteView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(BindingTargetOption.Group)));
        MacroPaletteOptions = new ObservableCollection<BindingTargetOption>();

        PlaybackModeOptions = new[]
        {
            new NamedOption<MacroPlaybackMode>(MacroPlaybackMode.OnceOnPress, GetMacroPlaybackDisplay(MacroPlaybackMode.OnceOnPress)),
            new NamedOption<MacroPlaybackMode>(MacroPlaybackMode.WhileHeld, GetMacroPlaybackDisplay(MacroPlaybackMode.WhileHeld)),
            new NamedOption<MacroPlaybackMode>(MacroPlaybackMode.ToggleLoop, GetMacroPlaybackDisplay(MacroPlaybackMode.ToggleLoop)),
            new NamedOption<MacroPlaybackMode>(MacroPlaybackMode.Segmented, GetMacroPlaybackDisplay(MacroPlaybackMode.Segmented)),
            new NamedOption<MacroPlaybackMode>(MacroPlaybackMode.ToggleHold, GetMacroPlaybackDisplay(MacroPlaybackMode.ToggleHold))
        };
        StepKindOptions = new[]
        {
            new NamedOption<MacroStepKind>(MacroStepKind.Press, GetMacroStepKindDisplay(MacroStepKind.Press)),
            new NamedOption<MacroStepKind>(MacroStepKind.Delay, GetMacroStepKindDisplay(MacroStepKind.Delay)),
            new NamedOption<MacroStepKind>(MacroStepKind.Release, GetMacroStepKindDisplay(MacroStepKind.Release)),
            new NamedOption<MacroStepKind>(MacroStepKind.Pulse, GetMacroStepKindDisplay(MacroStepKind.Pulse))
        };
        VirtualButtonOptions = Enum.GetValues<VirtualGamepadButton>()
            .Select(button => new NamedOption<VirtualGamepadButton>(button, GetVirtualButtonName(button)))
            .ToArray();

        SaveCommand = new AsyncRelayCommand(SaveAsync, () => IsDirty && IsLoaded);
        ResetCommand = new RelayCommand(_ => ResetToDefaultAndAutoSave());
        AddMacroCommand = new RelayCommand(_ => AddMacro());
        DeleteMacroCommand = new RelayCommand(_ => DeleteSelectedMacro(), _ => SelectedMacro is not null);
        AddPressStepCommand = new RelayCommand(_ => AddStep(MacroStepKind.Press));
        AddDelayStepCommand = new RelayCommand(_ => AddStep(MacroStepKind.Delay));
        AddReleaseStepCommand = new RelayCommand(_ => AddStep(MacroStepKind.Release));
        DeleteStepCommand = new RelayCommand(step => DeleteStep(step as MacroStepEditorViewModel));
        MoveStepUpCommand = new RelayCommand(step => MoveStep(step as MacroStepEditorViewModel, -1));
        MoveStepDownCommand = new RelayCommand(step => MoveStep(step as MacroStepEditorViewModel, +1));

        LoadProfile(_lastSaved, markDirty: false);
        _isLoaded = false;
        SetLocalizedStatus("Loc.B4.Mapping.Runtime.WaitBackend", "等待后台按键配置…");
    }

    public ObservableCollection<ButtonBindingRowViewModel> Bindings { get; }
    public ObservableCollection<AnalogBindingRowViewModel> AnalogBindings { get; }
    public ObservableCollection<MacroEditorViewModel> Macros { get; }
    public ObservableCollection<BindingTargetOption> BindingTargetOptions { get; }
    public ObservableCollection<BindingTargetOption> ButtonPaletteOptions { get; }
    public ObservableCollection<BindingTargetOption> AnalogButtonPaletteOptions { get; }
    public BindingTargetOption StickDirectionOption { get; } = new("stick-directions", L("Loc.StickDirections.Action", "四方向映射"), L("Loc.StickDirections.Group", "摇杆方向"));
    public static StickDirectionKey ParseDirectionKey(string id) => id == "none" ? new(VirtualKeyboardKey.None) : TryParseKeyboardTargetId(id, out var key, out var modifiers) ? new(key, modifiers) : throw new ArgumentException("Not a keyboard target.", nameof(id));
    public static string DirectionKeyId(StickDirectionKey key) => key.Key == VirtualKeyboardKey.None ? "none" : KeyboardTargetId(key.Key, key.Modifiers);
    public ObservableCollection<BindingTargetOption> KeyboardPaletteOptions { get; }
    public ICollectionView KeyboardPaletteView { get; }
    public ObservableCollection<BindingTargetOption> MousePaletteOptions { get; }
    public ICollectionView MousePaletteView { get; }
    public ObservableCollection<BindingTargetOption> AnalogMousePaletteOptions { get; }
    public ObservableCollection<BindingTargetOption> AnalogGamepadAxisPaletteOptions { get; }
    public ObservableCollection<BindingTargetOption> AnalogMouseAxisPaletteOptions { get; }
    public ICollectionView AnalogMousePaletteView { get; }
    public ObservableCollection<BindingTargetOption> MacroPaletteOptions { get; }

    public ButtonBindingRowViewModel DpadUpBinding => GetBinding(D10InputSource.DpadUp);
    public ButtonBindingRowViewModel DpadDownBinding => GetBinding(D10InputSource.DpadDown);
    public ButtonBindingRowViewModel DpadLeftBinding => GetBinding(D10InputSource.DpadLeft);
    public ButtonBindingRowViewModel DpadRightBinding => GetBinding(D10InputSource.DpadRight);
    public ButtonBindingRowViewModel StartBinding => GetBinding(D10InputSource.Start);
    public ButtonBindingRowViewModel BackBinding => GetBinding(D10InputSource.Back);
    public ButtonBindingRowViewModel LeftThumbBinding => GetBinding(D10InputSource.LeftThumb);
    public ButtonBindingRowViewModel RightThumbBinding => GetBinding(D10InputSource.RightThumb);
    public ButtonBindingRowViewModel LeftShoulderBinding => GetBinding(D10InputSource.LeftShoulder);
    public ButtonBindingRowViewModel RightShoulderBinding => GetBinding(D10InputSource.RightShoulder);
    public ButtonBindingRowViewModel ABinding => GetBinding(D10InputSource.A);
    public ButtonBindingRowViewModel BBinding => GetBinding(D10InputSource.B);
    public ButtonBindingRowViewModel XBinding => GetBinding(D10InputSource.X);
    public ButtonBindingRowViewModel YBinding => GetBinding(D10InputSource.Y);
    public ButtonBindingRowViewModel M1Binding => GetBinding(D10InputSource.M1);
    public ButtonBindingRowViewModel M2Binding => GetBinding(D10InputSource.M2);
    public AnalogBindingRowViewModel LeftStickAnalogBinding => GetAnalogBinding(AnalogInputSource.LeftStick);
    public AnalogBindingRowViewModel RightStickAnalogBinding => GetAnalogBinding(AnalogInputSource.RightStick);
    public AnalogBindingRowViewModel LeftTriggerAnalogBinding => GetAnalogBinding(AnalogInputSource.LeftTrigger);
    public AnalogBindingRowViewModel RightTriggerAnalogBinding => GetAnalogBinding(AnalogInputSource.RightTrigger);

    // Rear-view positions are visually mirrored, but each interactive hotspot must still own
    // the physical trigger it labels: screen-left RT -> RightTrigger, screen-right LT -> LeftTrigger.
    public string RearLeftTriggerDiagramTargetDisplay => RightTriggerAnalogBinding.DiagramTargetDisplay;

    public string RearRightTriggerDiagramTargetDisplay => LeftTriggerAnalogBinding.DiagramTargetDisplay;
    public IReadOnlyList<NamedOption<MacroPlaybackMode>> PlaybackModeOptions { get; }
    public IReadOnlyList<NamedOption<MacroStepKind>> StepKindOptions { get; }
    public IReadOnlyList<NamedOption<VirtualGamepadButton>> VirtualButtonOptions { get; }

    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand ResetCommand { get; }
    public RelayCommand AddMacroCommand { get; }
    public RelayCommand DeleteMacroCommand { get; }
    public RelayCommand AddPressStepCommand { get; }
    public RelayCommand AddDelayStepCommand { get; }
    public RelayCommand AddReleaseStepCommand { get; }
    public RelayCommand DeleteStepCommand { get; }
    public RelayCommand MoveStepUpCommand { get; }
    public RelayCommand MoveStepDownCommand { get; }

    public event EventHandler? EngineeringSnapshotChanged;

    public Func<CancellationToken, Task<bool>>? EngineeringWorkspaceSaveHandler { get; set; }

    public Func<InputMappingProfile, CancellationToken, Task<bool>>? EngineeringWorkspaceDeferredSaveHandler { get; set; }

    public bool UsesEngineeringWorkspaceAuthority =>
        _engineeringWorkspaceAuthorityActive && EngineeringWorkspaceSaveHandler is not null;

    public MacroEditorViewModel? SelectedMacro
    {
        get => _selectedMacro;
        set
        {
            if (SetProperty(ref _selectedMacro, value))
            {
                OnPropertyChanged(nameof(HasSelectedMacro));
                DeleteMacroCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public AnalogBindingRowViewModel? SelectedAnalogBinding
    {
        get => _selectedAnalogBinding;
        private set
        {
            if (SetProperty(ref _selectedAnalogBinding, value))
            {
                OnPropertyChanged(nameof(HasSelectedAnalogBinding));
                OnPropertyChanged(nameof(HasSelectedAnalogMouseAxis));
            }
        }
    }

    public bool HasSelectedAnalogBinding => SelectedAnalogBinding is not null;
    public bool HasSelectedAnalogMouseAxis => SelectedAnalogBinding?.IsMouseAxis == true;

    public bool HasSelectedMacro => SelectedMacro is not null;
    public bool IsLoaded => _isLoaded;

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetProperty(ref _isDirty, value))
            {
                SaveCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(SaveButtonText));
            }
        }
    }

    public string SaveButtonText => IsDirty
        ? L("Loc.B3.Mapping.Save.Apply", "保存并应用")
        : L("Loc.B3.Mapping.Save.Saved", "已保存");

    public string StatusText
    {
        get => _statusPresentation?.Resolve() ?? _statusText;
        private set
        {
            bool hadPresentation = _statusPresentation is not null;
            _statusPresentation = null;
            bool changed = SetProperty(ref _statusText, value);
            if (hadPresentation && !changed)
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    private void SetLocalizedStatus(string key, string fallbackFormat, params object?[] arguments)
    {
        _statusPresentation = new LocalizedMessage(key, fallbackFormat, arguments);
        _statusText = string.Empty;
        OnPropertyChanged(nameof(StatusText));
    }

    internal Func<string> CaptureStatusPresentationResolver()
    {
        LocalizedMessage? presentation = _statusPresentation;
        string rawText = _statusText;
        return presentation is null
            ? () => rawText
            : presentation.Resolve;
    }

    public string MappingSummary
    {
        get
        {
            int remapCount = Bindings.Count(row => row.SelectedTargetId != DefaultTargetId(row.Source));
            int keyboardCount = Bindings.Count(row => row.SelectedTargetId.StartsWith("key:", StringComparison.Ordinal));
            int mouseCount = Bindings.Count(row => row.SelectedTargetId.StartsWith("mouse:", StringComparison.Ordinal));
            int analogCount = AnalogBindings.Count(row => row.SelectedTargetId != "native");
            int mouseAxisCount = AnalogBindings.Count(row => row.SelectedTargetId.StartsWith("mouse-axis:", StringComparison.Ordinal));
            int macroCount = Macros.Count;
            return LF(
                "Loc.B3.Mapping.Summary",
                $"{remapCount} 个改键 · {keyboardCount} 个键盘映射 · {mouseCount} 个鼠标映射 · {analogCount} 个模拟轴映射 · {mouseAxisCount} 个鼠标模拟轴 · {macroCount} 个宏");
        }
    }

    public Task<MacroRecordingSnapshot> StartMacroRecordingAsync(CancellationToken cancellationToken = default) =>
        _client.StartMacroRecordingAsync(cancellationToken);

    public Task<MacroRecordingSnapshot> GetMacroRecordingAsync(CancellationToken cancellationToken = default) =>
        _client.GetMacroRecordingAsync(cancellationToken);

    public Task<MacroRecordingSnapshot> StopMacroRecordingAsync(CancellationToken cancellationToken = default) =>
        _client.StopMacroRecordingAsync(cancellationToken);

    public InputMappingEditCheckpoint BeginDeferredEdit()
    {
        CancelPendingAutoSave();
        InputMappingProfile snapshot = BuildProfile().CloneValidated();
        _deferredPersistenceSnapshot = snapshot.CloneValidated();
        _deferAutoSave = true;
        return new InputMappingEditCheckpoint(snapshot, IsDirty, _changeVersion);
    }

    public bool HasDeferredEditChanges(InputMappingEditCheckpoint checkpoint) =>
        checkpoint is not null && _changeVersion != checkpoint.ChangeVersion;

    public async Task<bool> CommitDeferredEditAsync(InputMappingEditCheckpoint checkpoint)
    {
        if (checkpoint is null)
        {
            return true;
        }

        CancelPendingAutoSave();
        if (IsDirty)
        {
            bool saved;
            if (_engineeringWorkspaceAuthorityActive && EngineeringWorkspaceSaveHandler is not null)
            {
                if (EngineeringWorkspaceDeferredSaveHandler is null)
                {
                    SetLocalizedStatus("Loc.B4.Mapping.Runtime.MacroSaveUnavailable", "宏保存事务入口未就绪；草稿仍保持未提交状态。");
                    return false;
                }

                try
                {
                    InputMappingProfile draft = BuildProfile().CloneValidated();
                    // Keep _deferAutoSave=true for the entire in-flight commit. Generic Workspace
                    // capture must continue to see the pre-edit baseline until THIS explicit draft
                    // transaction is durably accepted; otherwise a concurrent barrier/metadata save
                    // could leak the draft even when this commit later reports failure.
                    saved = await EngineeringWorkspaceDeferredSaveHandler(draft, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    SetLocalizedStatus(
                        "Loc.B4.Mapping.Runtime.MacroSaveFailed",
                        "宏保存失败：{0}",
                        new UserFacingRawDetail(ex.Message, "Loc.B4.RawDetail.Generic", "详细信息请查看诊断或日志中的原始记录。"));
                    return false;
                }
            }
            else
            {
                // Compatibility fallback for a non-Workspace host. Only this legacy path may
                // temporarily leave deferred mode before using the old persistence route.
                _deferAutoSave = false;
                saved = await PersistCurrentAsync();
                if (!saved)
                {
                    _deferAutoSave = true;
                }
            }

            if (!saved)
            {
                // The draft remains isolated and the original persistence baseline remains valid.
                return false;
            }
        }

        AcceptDeferredPersistenceCommit();
        return true;
    }

    public void AcceptDeferredPersistenceCommit()
    {
        // Idempotent acceptance handshake for the Workspace authority. MainWindow calls this while
        // the explicit Macro writer lock is still held, so generic Workspace capture cannot see
        // the pre-edit baseline again after the draft has already become durable. The caller in
        // CommitDeferredEditAsync repeats the call harmlessly for legacy/non-Workspace hosts.
        _deferAutoSave = false;
        _deferredPersistenceSnapshot = null;
        RefreshBindingTargets();
    }

    public void DiscardDeferredEdit(InputMappingEditCheckpoint checkpoint)
    {
        if (checkpoint is null)
        {
            return;
        }

        CancelPendingAutoSave();
        _deferAutoSave = false;
        LoadProfile(checkpoint.Snapshot, markDirty: checkpoint.WasDirty);
        _deferredPersistenceSnapshot = null;
        _changeVersion++;
        if (checkpoint.WasDirty)
        {
            ScheduleAutoSave(TimeSpan.FromMilliseconds(350));
        }
    }

    private void CancelPendingAutoSave()
    {
        _autoSaveCts?.Cancel();
        _autoSaveCts?.Dispose();
        _autoSaveCts = null;
    }

    internal void EnterFatalWriteGuard()
    {
        CancelPendingAutoSave();
    }

    public async Task EnsureLoadedAsync(CancellationToken cancellationToken = default)
    {
        if (_isLoaded)
        {
            return;
        }

        InputMappingProfile profile = await _client.GetInputMappingAsync(cancellationToken);
        _lastSaved = profile.CloneValidated();
        LoadProfile(_lastSaved, markDirty: false);
        _isLoaded = true;
        StatusText = string.Empty;
        SaveCommand.RaiseCanExecuteChanged();
        EngineeringSnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    public InputMappingProfile CaptureEngineeringSnapshot()
    {
        if (_deferAutoSave && _deferredPersistenceSnapshot is not null)
        {
            // Macro editor sessions are transactional: unrelated Workspace autosaves, metadata
            // saves, motion barriers, and migration capture must never persist the uncommitted
            // draft. Explicit CommitDeferredEditAsync keeps defer active and uses the dedicated
            // draft-persistence handler, so generic Workspace capture continues to see this baseline.
            return _deferredPersistenceSnapshot.CloneValidated();
        }

        if (_isLoaded)
        {
            try
            {
                return BuildProfile().CloneValidated();
            }
            catch
            {
            }
        }

        return _lastSaved.CloneValidated();
    }

    public void LoadEngineeringSnapshot(InputMappingProfile profile)
    {
        InputMappingProfile validated = (profile ?? InputMappingProfile.CreateDefault()).CloneValidated();
        CancelPendingAutoSave();
        _deferAutoSave = false;
        _deferredPersistenceSnapshot = null;
        _engineeringWorkspaceAuthorityActive = true;
        _lastSaved = validated.CloneValidated();
        LoadProfile(validated, markDirty: false);
        _isLoaded = true;
        IsDirty = false;
        StatusText = string.Empty;
        SaveCommand.RaiseCanExecuteChanged();
        RefreshBindingTargets();
        EngineeringSnapshotChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> TryPersistEngineeringSnapshotAsync(CancellationToken cancellationToken = default)
    {
        InputMappingProfile? saved = await CommitEngineeringSnapshotAsync(
            CaptureEngineeringSnapshot(),
            cancellationToken);
        if (saved is null)
        {
            return false;
        }

        _lastSaved = saved.CloneValidated();
        LoadProfile(_lastSaved, markDirty: false);
        _isLoaded = true;
        IsDirty = false;
        StatusText = string.Empty;
        SaveCommand.RaiseCanExecuteChanged();
        return true;
    }

    public async Task<bool> TryPersistEngineeringCacheSnapshotAsync(
        InputMappingProfile requestedProfile,
        CancellationToken cancellationToken = default)
    {
        // This path only advances the disposable Service cache to an already-durable Workspace
        // snapshot. Never cancel the editor's pending 0/350 ms autosave here: a newer Mapping edit
        // can arrive while an older cache sync is in flight, and that newer editor obligation must
        // remain scheduled even though this exact durable snapshot still needs to reach Service.
        bool saveGateAcquired = false;
        try
        {
            await _saveGate.WaitAsync(cancellationToken);
            saveGateAcquired = true;
            using IDisposable? writeLease = _fatalWriteGuard.TryEnterWrite();
            if (writeLease is null)
            {
                return false;
            }
            InputMappingProfile requested = (requestedProfile ?? InputMappingProfile.CreateDefault()).CloneValidated();
            InputMappingProfile saved = await _client.SaveInputMappingAsync(requested, cancellationToken, preserveMappingWhenUnchanged: true);
            InputMappingProfile verified = await _client.GetInputMappingAsync(cancellationToken);
            if (!EngineeringMappingProfilesEquivalent(saved, verified) ||
                !EngineeringMappingProfilesEquivalent(requested, verified))
            {
                throw new InvalidDataException("后台按键映射读回与工作区 durable snapshot 不一致。");
            }

            AcknowledgeEngineeringWorkspaceDurable(requested);
            StatusText = string.Empty;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            SetLocalizedStatus(
                "Loc.B4.Mapping.Runtime.BackendCacheSyncFailed",
                "后台按键映射缓存同步失败：{0}",
                new UserFacingRawDetail(ex.Message, "Loc.B4.RawDetail.Generic", "详细信息请查看诊断或日志中的原始记录。"));
            return false;
        }
        finally
        {
            if (saveGateAcquired)
            {
                _saveGate.Release();
            }
        }
    }

    public void AcknowledgeEngineeringWorkspaceDurable(InputMappingProfile persistedSnapshot)
    {
        if (!_isLoaded)
        {
            return;
        }

        InputMappingProfile persisted = (persistedSnapshot ?? InputMappingProfile.CreateDefault()).CloneValidated();
        try
        {
            InputMappingProfile current = BuildProfile().CloneValidated();
            if (!EngineeringMappingProfilesEquivalent(current, persisted))
            {
                return;
            }
        }
        catch
        {
            return;
        }

        _lastSaved = persisted;
        IsDirty = false;
        OnPropertyChanged(nameof(MappingSummary));
        SaveCommand.RaiseCanExecuteChanged();
    }

    public async Task<InputMappingProfile?> CommitEngineeringSnapshotAsync(
        InputMappingProfile requestedProfile,
        CancellationToken cancellationToken = default)
    {
        CancelPendingAutoSave();
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            using IDisposable? writeLease = _fatalWriteGuard.TryEnterWrite();
            if (writeLease is null)
            {
                return null;
            }
            InputMappingProfile requested = (requestedProfile ?? InputMappingProfile.CreateDefault()).CloneValidated();
            InputMappingProfile saved = await _client.SaveInputMappingAsync(requested, cancellationToken);
            InputMappingProfile verified = await _client.GetInputMappingAsync(cancellationToken);
            if (!EngineeringMappingProfilesEquivalent(saved, verified) ||
                !EngineeringMappingProfilesEquivalent(requested, verified))
            {
                throw new InvalidDataException("后台按键映射读回与事务目标不一致。");
            }

            StatusText = string.Empty;
            return verified.CloneValidated();
        }
        catch (Exception ex)
        {
            SetLocalizedStatus(
                "Loc.B4.Mapping.Runtime.ProfileSwitchFailed",
                "配置切换失败：{0}",
                new UserFacingRawDetail(ex.Message, "Loc.B4.RawDetail.Generic", "详细信息请查看诊断或日志中的原始记录。"));
            return null;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public async Task<bool> FlushPendingSaveAsync(CancellationToken cancellationToken = default)
    {
        CancelPendingAutoSave();
        if (_engineeringWorkspaceAuthorityActive && EngineeringWorkspaceSaveHandler is not null)
        {
            if (!IsDirty || !_isLoaded)
            {
                return true;
            }
            return await PersistCurrentAsync(cancellationToken);
        }

        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            if (!IsDirty || !_isLoaded)
            {
                return true;
            }

            using IDisposable? writeLease = _fatalWriteGuard.TryEnterWrite();
            if (writeLease is null)
            {
                return false;
            }
            long savingVersion = _changeVersion;
            InputMappingProfile profile = BuildProfile();
            InputMappingProfile saved = await _client.SaveInputMappingAsync(profile, cancellationToken, preserveMappingWhenUnchanged: true);
            _lastSaved = saved.CloneValidated();
            _isLoaded = true;

            // Do not reload the profile after auto-save: rebuilding the editor collections would
            // disturb drag selection and macro text focus. Only clear dirty state if no newer edit
            // arrived while this snapshot was in flight.
            if (savingVersion == _changeVersion)
            {
                IsDirty = false;
                OnPropertyChanged(nameof(MappingSummary));
            }

            StatusText = string.Empty;
            SaveCommand.RaiseCanExecuteChanged();
            return !IsDirty;
        }
        catch (Exception ex)
        {
            SetLocalizedStatus(
                "Loc.B4.Mapping.Runtime.AutoSaveFailed",
                "自动保存失败：{0}",
                new UserFacingRawDetail(ex.Message, "Loc.B4.RawDetail.Generic", "详细信息请查看诊断或日志中的原始记录。"));
            return false;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public async Task DrainPendingSaveAsync(CancellationToken cancellationToken = default)
    {
        CancelPendingAutoSave();
        await _saveGate.WaitAsync(cancellationToken);
        _saveGate.Release();
    }

    private async Task SaveAsync()
    {
        _ = await PersistCurrentAsync();
    }

    private async Task<bool> PersistCurrentAsync(CancellationToken cancellationToken = default)
    {
        if (_engineeringWorkspaceAuthorityActive && EngineeringWorkspaceSaveHandler is not null)
        {
            try
            {
                bool durable = await EngineeringWorkspaceSaveHandler(cancellationToken);
                if (!durable)
                {
                    SetLocalizedStatus(
                        "Loc.B4.Mapping.Runtime.WorkspaceSaveFailedDraft",
                        "工作区保存失败；按键映射仍仅保留在当前内存草稿中。");
                }
                return durable;
            }
            catch (Exception ex)
            {
                SetLocalizedStatus(
                    "Loc.B4.Mapping.Runtime.WorkspaceSaveFailed",
                    "工作区保存失败：{0}",
                    new UserFacingRawDetail(ex.Message, "Loc.B4.RawDetail.Generic", "详细信息请查看诊断或日志中的原始记录。"));
                return false;
            }
        }

        return await FlushPendingSaveAsync(cancellationToken);
    }

    private static bool EngineeringMappingProfilesEquivalent(
        InputMappingProfile left,
        InputMappingProfile right)
    {
        InputMappingProfile normalizedLeft = left.CloneValidated();
        InputMappingProfile normalizedRight = right.CloneValidated();
        normalizedLeft.ModifiedAt = DateTimeOffset.UnixEpoch;
        normalizedRight.ModifiedAt = DateTimeOffset.UnixEpoch;
        return string.Equals(
            JsonSerializer.Serialize(normalizedLeft, D10PipeProtocol.JsonOptions),
            JsonSerializer.Serialize(normalizedRight, D10PipeProtocol.JsonOptions),
            StringComparison.Ordinal);
    }

    private void ResetToDefaultAndAutoSave()
    {
        if (!_isLoaded)
        {
            return;
        }

        // "恢复所有映射" resets digital/analog assignments and their per-binding parameters,
        // but deliberately preserves the user's macro library. Macro deletion remains an explicit action.
        InputMappingProfile defaults = InputMappingProfile.CreateDefault();
        defaults.Rumble = Rumble;
        defaults.Macros = Macros.Select(macro => macro.Build()).ToList();
        LoadProfile(defaults, markDirty: true);
        _changeVersion++;
        StatusText = string.Empty;
        ScheduleAutoSave(TimeSpan.Zero);
    }

    private void ScheduleAutoSave(TimeSpan delay)
    {
        if (_fatalWriteGuard.IsEngaged() || !_isLoaded || _deferAutoSave)
        {
            return;
        }

        CancelPendingAutoSave();
        _autoSaveCts = new CancellationTokenSource();
        CancellationToken token = _autoSaveCts.Token;
        _ = AutoSaveAfterDelayAsync(delay, token);
    }

    private async Task AutoSaveAfterDelayAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, token);
            }

            token.ThrowIfCancellationRequested();
            await SaveAsync();
        }
        catch (OperationCanceledException)
        {
            // A newer edit replaced this pending auto-save request.
        }
    }

    public bool RoundedStickInput { get; private set; }
    public void SetRoundedStickInput(bool value)
    {
        if (RoundedStickInput == value) return;
        RoundedStickInput = value;
        MarkDirty();
    }

    public RumbleTuning Rumble { get; private set; } = new();

    public void EditRumble(RumbleTuning tuning, bool immediately = false)
    {
        tuning.Validate();
        if (!_isLoaded || Rumble == tuning) return;
        Rumble = tuning;
        OnPropertyChanged(nameof(Rumble));
        MarkDirty(immediately);
    }

    private InputMappingProfile BuildProfile()
    {
        var profile = new InputMappingProfile
        {
            SchemaVersion = InputMappingProfile.CurrentSchemaVersion,
            RoundedStickInput = RoundedStickInput,
            Rumble = Rumble,
            ModifiedAt = DateTimeOffset.Now,
            DigitalWheelRepeatAllEnabled = DigitalWheelRepeatAllEnabled,
            DigitalWheelRepeatIntervalAllEnabled = DigitalWheelRepeatIntervalAllEnabled,
            DigitalWheelRepeatIntervalAllMilliseconds = DigitalWheelRepeatIntervalAllMilliseconds,
            Macros = Macros.Select(macro => macro.Build()).ToList(),
            Bindings = Bindings.Select(BuildBinding).ToList(),
            AnalogBindings = AnalogBindings.Select(BuildAnalogBinding).ToList()
        };
        profile.Validate();
        return profile;
    }

    private static InputBindingDefinition BuildBinding(ButtonBindingRowViewModel row)
    {
        string id = row.SelectedTargetId ?? "none";
        if (id == "pass")
        {
            return new InputBindingDefinition
            {
                Source = row.Source,
                Kind = row.Source is D10InputSource.M1 or D10InputSource.M2
                    ? InputBindingKind.Disabled
                    : InputBindingKind.PassThrough
            };
        }

        if (id == "none")
        {
            return new InputBindingDefinition
            {
                Source = row.Source,
                Kind = InputBindingKind.Disabled
            };
        }

        if (id.StartsWith("btn:", StringComparison.Ordinal) &&
            Enum.TryParse(id[4..], out VirtualGamepadButton button))
        {
            return new InputBindingDefinition
            {
                Source = row.Source,
                Kind = InputBindingKind.VirtualButton,
                TargetButton = button
            };
        }

        if (TryParseTriggerTargetId(id, out VirtualGamepadTrigger trigger))
        {
            return new InputBindingDefinition
            {
                Source = row.Source,
                Kind = InputBindingKind.VirtualTrigger,
                TargetTrigger = trigger
            };
        }

        if (TryParseKeyboardTargetId(id, out VirtualKeyboardKey keyboardKey, out KeyboardModifier keyboardModifiers))
        {
            return new InputBindingDefinition
            {
                Source = row.Source,
                Kind = InputBindingKind.Keyboard,
                TargetKey = keyboardKey,
                TargetModifiers = keyboardModifiers
            };
        }

        if (TryParseMouseTargetId(id, out VirtualMouseAction mouseAction))
        {
            bool wheel = InputMappingProfile.IsWheelMouseAction(mouseAction);
            return new InputBindingDefinition
            {
                Source = row.Source,
                Kind = InputBindingKind.Mouse,
                TargetMouseAction = mouseAction,
                WheelStepCount = wheel ? row.WheelStepCount : 1,
                WheelRepeatWhileHeld = wheel && row.WheelRepeatWhileHeld,
                WheelRepeatIntervalMilliseconds = wheel ? row.WheelRepeatIntervalMilliseconds : 50
            };
        }

        if (id.StartsWith("macro:", StringComparison.Ordinal) &&
            Guid.TryParseExact(id[6..], "N", out Guid macroId))
        {
            return new InputBindingDefinition
            {
                Source = row.Source,
                Kind = InputBindingKind.Macro,
                MacroId = macroId
            };
        }

        throw new InvalidOperationException(LF("Loc.B3.Mapping.Error.InvalidTarget", $"{row.DisplayName} 的目标设置无效。"));
    }

    private static AnalogBindingDefinition BuildAnalogBinding(AnalogBindingRowViewModel row)
    {
        string id = row.SelectedTargetId ?? "native";
        var common = new AnalogBindingDefinition
        {
            Source = row.Source,
            SensitivityPercent = row.SensitivityPercent,
            ScrollSensitivityPercent = row.ScrollSensitivityPercent,
            DeadzonePercent = row.DeadzonePercent,
            LowSpeedEndPercent = row.LowSpeedEndPercent,
            LowSpeedGainPercent = row.LowSpeedGainPercent,
            MiddleGainPercent = row.MiddleGainPercent,
            HighSpeedStartPercent = row.HighSpeedStartPercent,
            HighSpeedGainStepPerPercent = row.HighSpeedGainStepPerPercent,
            InvertX = row.InvertX,
            InvertY = row.InvertY,
            GamepadStickTuning = row.GamepadStickTuning,
            GamepadTriggerTuning = row.GamepadTriggerTuning,
            StickDirectionMapping = row.StickDirectionMapping
        };

        if (id == "stick-directions")
        {
            common.Kind = AnalogBindingKind.StickDirections;
            return common;
        }

        if (id == "native")
        {
            common.Kind = AnalogBindingKind.NativeAxis;
            return common;
        }

        if (id == "none")
        {
            common.Kind = AnalogBindingKind.Disabled;
            return common;
        }

        if (TryParseGamepadAxisTargetId(id, out AnalogGamepadTarget gamepadAxis))
        {
            common.Kind = AnalogBindingKind.GamepadAxis;
            common.TargetGamepadAxis = gamepadAxis;
            return common;
        }

        if (id.StartsWith("btn:", StringComparison.Ordinal) &&
            Enum.TryParse(id[4..], out VirtualGamepadButton button))
        {
            common.Kind = AnalogBindingKind.VirtualButton;
            common.TargetButton = button;
            return common;
        }

        if (TryParseKeyboardTargetId(id, out VirtualKeyboardKey keyboardKey, out KeyboardModifier keyboardModifiers))
        {
            common.Kind = AnalogBindingKind.Keyboard;
            common.TargetKey = keyboardKey;
            common.TargetModifiers = keyboardModifiers;
            return common;
        }

        if (TryParseMouseTargetId(id, out VirtualMouseAction mouseAction))
        {
            common.Kind = AnalogBindingKind.MouseAction;
            common.TargetMouseAction = mouseAction;
            return common;
        }

        if (TryParseMouseAxisTargetId(id, out AnalogMouseAxisAction mouseAxis))
        {
            common.Kind = AnalogBindingKind.MouseAxis;
            common.TargetMouseAxis = mouseAxis;
            return common;
        }

        if (id.StartsWith("macro:", StringComparison.Ordinal) &&
            Guid.TryParseExact(id[6..], "N", out Guid macroId))
        {
            common.Kind = AnalogBindingKind.Macro;
            common.MacroId = macroId;
            return common;
        }

        throw new InvalidOperationException(LF("Loc.B3.Mapping.Error.InvalidAnalogTarget", $"{row.DisplayName} 的模拟轴目标设置无效。"));
    }

    private void LoadProfile(InputMappingProfile profile, bool markDirty)
    {
        InputMappingProfile validated = profile.CloneValidated();
        Rumble = validated.Rumble;
        OnPropertyChanged(nameof(Rumble));
        RoundedStickInput = validated.RoundedStickInput;
        DigitalWheelRepeatAllEnabled = validated.DigitalWheelRepeatAllEnabled;
        DigitalWheelRepeatIntervalAllEnabled = validated.DigitalWheelRepeatIntervalAllEnabled;
        DigitalWheelRepeatIntervalAllMilliseconds = validated.DigitalWheelRepeatIntervalAllMilliseconds;

        foreach (ButtonBindingRowViewModel row in Bindings)
        {
            row.PropertyChanged -= BindingRow_PropertyChanged;
        }
        foreach (AnalogBindingRowViewModel row in AnalogBindings)
        {
            row.PropertyChanged -= AnalogBindingRow_PropertyChanged;
        }
        foreach (MacroEditorViewModel macro in Macros)
        {
            macro.Changed -= Macro_Changed;
        }

        Bindings.Clear();
        AnalogBindings.Clear();
        Macros.Clear();

        foreach (MacroDefinition macro in validated.Macros)
        {
            var editor = new MacroEditorViewModel(macro);
            editor.Changed += Macro_Changed;
            Macros.Add(editor);
        }

        RefreshBindingTargets();
        foreach (D10InputSource source in Enum.GetValues<D10InputSource>())
        {
            InputBindingDefinition definition = validated.Bindings.Single(binding => binding.Source == source);
            var row = new ButtonBindingRowViewModel(
                source,
                GetSourceName(source),
                TargetId(definition),
                definition.WheelStepCount,
                definition.WheelRepeatWhileHeld,
                definition.WheelRepeatIntervalMilliseconds,
                ResolveTargetDisplay,
                ResolveDiagramTargetDisplay);
            row.PropertyChanged += BindingRow_PropertyChanged;
            Bindings.Add(row);
        }

        foreach (AnalogInputSource source in Enum.GetValues<AnalogInputSource>())
        {
            AnalogBindingDefinition definition = validated.AnalogBindings.Single(binding => binding.Source == source);
            var row = new AnalogBindingRowViewModel(
                source,
                GetAnalogSourceName(source),
                AnalogTargetId(definition),
                definition.SensitivityPercent,
                definition.ScrollSensitivityPercent,
                definition.DeadzonePercent,
                definition.LowSpeedEndPercent,
                definition.LowSpeedGainPercent,
                definition.MiddleGainPercent,
                definition.HighSpeedStartPercent,
                definition.HighSpeedGainStepPerPercent,
                definition.InvertX,
                definition.InvertY,
                ResolveAnalogTargetDisplay,
                ResolveAnalogDiagramTargetDisplay);
            row.GamepadStickTuning = definition.GamepadStickTuning;
            row.GamepadTriggerTuning = definition.GamepadTriggerTuning;
            row.StickDirectionMapping = definition.StickDirectionMapping;
            row.PropertyChanged += AnalogBindingRow_PropertyChanged;
            AnalogBindings.Add(row);
        }

        RefreshPaletteBoundSources();
        SelectedMacro = Macros.FirstOrDefault();
        SelectedAnalogBinding = null;
        RaiseBindingReferenceProperties();
        IsDirty = markDirty;
        OnPropertyChanged(nameof(MappingSummary));
        if (markDirty)
        {
            SetLocalizedStatus("Loc.B3.Mapping.Status.Unsaved", "存在未保存更改。");
        }
    }

    private void AddMacro()
    {
        CreateMacro(NextMacroName(), MacroPlaybackMode.OnceOnPress);
    }

    public MacroEditorViewModel CreateMacro(string name, MacroPlaybackMode playbackMode)
    {
        string trimmed = string.IsNullOrWhiteSpace(name) ? NextMacroName() : name.Trim();
        if (Macros.Any(macro => string.Equals(macro.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(LF("Loc.B3.Mapping.Error.DuplicateMacroName", $"宏名称已存在：{trimmed}。"));
        }

        var definition = new MacroDefinition
        {
            Name = trimmed,
            PlaybackMode = playbackMode,
            StandardDelayMilliseconds = 50,
            RepeatIntervalMilliseconds = 50,
            Steps = new List<MacroStepDefinition>()
        };
        return AppendMacro(definition);
    }

    public MacroEditorViewModel AppendMacro(MacroDefinition definition)
    {
        var editor = new MacroEditorViewModel(definition);
        editor.Changed += Macro_Changed;
        Macros.Add(editor);
        SelectedMacro = editor;
        RefreshBindingTargets();
        MarkDirty();
        return editor;
    }

    public void SelectMacro(Guid id)
    {
        SelectedMacro = Macros.FirstOrDefault(macro => macro.Id == id);
    }

    public void AddMacroStep(MacroStepDefinition definition)
    {
        if (SelectedMacro is null)
        {
            return;
        }

        SelectedMacro.AddStep(new MacroStepEditorViewModel(definition));
        MarkDirty();
    }

    public void AddMacroSteps(IEnumerable<MacroStepDefinition> definitions)
    {
        if (SelectedMacro is null)
        {
            return;
        }

        foreach (MacroStepDefinition definition in definitions)
        {
            SelectedMacro.AddStep(new MacroStepEditorViewModel(definition));
        }
        MarkDirty();
    }

    public void ClearMacroPhase(MacroPhase phase)
    {
        if (SelectedMacro is null)
        {
            return;
        }

        foreach (MacroStepEditorViewModel step in SelectedMacro.Steps.Where(step => step.Phase == phase).ToArray())
        {
            SelectedMacro.RemoveStep(step);
        }
        MarkDirty();
    }

    public void RemoveMacroStep(MacroStepEditorViewModel step) => DeleteStep(step);

    public void MoveMacroStep(MacroStepEditorViewModel step, int delta) => MoveStep(step, delta);

    public bool DeleteMacro(Guid id)
    {
        MacroEditorViewModel? macro = Macros.FirstOrDefault(item => item.Id == id);
        if (macro is null)
        {
            return false;
        }

        DeleteMacroCore(macro);
        return true;
    }

    private void DeleteSelectedMacro()
    {
        if (SelectedMacro is MacroEditorViewModel macro)
        {
            DeleteMacroCore(macro);
        }
    }

    private void DeleteMacroCore(MacroEditorViewModel macro)
    {
        string targetId = MacroTargetId(macro.Id);
        macro.Changed -= Macro_Changed;
        Macros.Remove(macro);
        foreach (ButtonBindingRowViewModel row in Bindings.Where(row => row.SelectedTargetId == targetId))
        {
            row.SelectedTargetId = row.Source is D10InputSource.M1 or D10InputSource.M2 ? "none" : "pass";
        }
        foreach (AnalogBindingRowViewModel row in AnalogBindings.Where(row => row.SelectedTargetId == targetId))
        {
            // An analog LT/RT macro reference must not survive deletion of the macro.
            row.SelectedTargetId = "native";
        }

        SelectedMacro = Macros.FirstOrDefault();
        RefreshBindingTargets();
        MarkDirty();
    }

    private void AddStep(MacroStepKind kind)
    {
        if (SelectedMacro is null)
        {
            return;
        }

        var step = new MacroStepEditorViewModel(new MacroStepDefinition
        {
            Kind = kind,
            Button = VirtualGamepadButton.A,
            DelayMilliseconds = 50
        });
        SelectedMacro.AddStep(step);
        MarkDirty();
    }

    private void DeleteStep(MacroStepEditorViewModel? step)
    {
        if (SelectedMacro is null || step is null)
        {
            return;
        }

        SelectedMacro.RemoveStep(step);
        MarkDirty();
    }

    private void MoveStep(MacroStepEditorViewModel? step, int delta)
    {
        if (SelectedMacro is null || step is null)
        {
            return;
        }

        SelectedMacro.MoveStep(step, delta);
        MarkDirty();
    }

    public void ReplaceMacroPhaseStepOrder(MacroPhase phase, IEnumerable<MacroStepEditorViewModel> orderedSteps)
    {
        if (SelectedMacro is null)
        {
            return;
        }

        MacroStepEditorViewModel[] ordered = orderedSteps.ToArray();
        foreach (MacroStepEditorViewModel step in SelectedMacro.Steps.Where(step => step.Phase == phase).ToArray())
        {
            SelectedMacro.RemoveStep(step);
        }
        foreach (MacroStepEditorViewModel step in ordered)
        {
            SelectedMacro.AddStep(step);
        }
        SelectedMacro.ApplyTimingModeToSteps();
        MarkDirty();
    }

    private void RefreshBindingTargets()
    {
        BindingTargetOptions.Clear();
        ButtonPaletteOptions.Clear();
        AnalogButtonPaletteOptions.Clear();
        KeyboardPaletteOptions.Clear();
        MousePaletteOptions.Clear();
        AnalogMousePaletteOptions.Clear();
        AnalogGamepadAxisPaletteOptions.Clear();
        AnalogMouseAxisPaletteOptions.Clear();
        MacroPaletteOptions.Clear();

        AddTargetOption(new BindingTargetOption("pass", L("Loc.B3.Mapping.Target.KeepDefault", "保持默认"), L("Loc.B3.Mapping.Group.Basic", "基础")), includeInButtonPalette: false);
        AddTargetOption(new BindingTargetOption("none", L("Loc.B3.Mapping.Target.DisabledNoOutput", "禁用 / 不生成软件输出"), L("Loc.B3.Mapping.Group.Basic", "基础")), includeInButtonPalette: false);
        foreach (VirtualGamepadButton button in Enum.GetValues<VirtualGamepadButton>())
        {
            // Full target names stay unchanged for assignment summaries/device labels.
            BindingTargetOptions.Add(new BindingTargetOption(
                ButtonTargetId(button),
                GetVirtualButtonName(button),
                L("Loc.B3.Mapping.Group.GamepadButtons", "手柄按键")));
        }

        VirtualGamepadButton[] paletteOrder =
        [
            VirtualGamepadButton.A,
            VirtualGamepadButton.B,
            VirtualGamepadButton.X,
            VirtualGamepadButton.Y,
            VirtualGamepadButton.DpadUp,
            VirtualGamepadButton.DpadLeft,
            VirtualGamepadButton.DpadDown,
            VirtualGamepadButton.DpadRight,
            VirtualGamepadButton.LeftShoulder,
            VirtualGamepadButton.RightShoulder,
            VirtualGamepadButton.LeftThumb,
            VirtualGamepadButton.RightThumb,
            VirtualGamepadButton.Back,
            VirtualGamepadButton.Start
        ];

        foreach (VirtualGamepadButton button in paletteOrder)
        {
            var option = new BindingTargetOption(
                ButtonTargetId(button),
                GetButtonPaletteDisplay(button),
                L("Loc.B3.Mapping.Group.GamepadButtons", "手柄按键"));
            AnalogButtonPaletteOptions.Add(option);
            ButtonPaletteOptions.Add(option);

            if (button == VirtualGamepadButton.RightShoulder)
            {
                ButtonPaletteOptions.Add(new BindingTargetOption(
                    TriggerTargetId(VirtualGamepadTrigger.LeftTrigger),
                    GetTriggerTargetName(VirtualGamepadTrigger.LeftTrigger),
                    L("Loc.B3.Mapping.Group.GamepadButtons", "手柄按键")));
                ButtonPaletteOptions.Add(new BindingTargetOption(
                    TriggerTargetId(VirtualGamepadTrigger.RightTrigger),
                    GetTriggerTargetName(VirtualGamepadTrigger.RightTrigger),
                    L("Loc.B3.Mapping.Group.GamepadButtons", "手柄按键")));
            }
        }

        // Trigger targets are digital-button-mode only, but still belong to the complete
        // assignment registry used by TryAssignTarget/profile serialization.
        foreach (BindingTargetOption option in ButtonPaletteOptions.Where(option =>
                     option.Id.StartsWith("trigger:", StringComparison.Ordinal)))
        {
            BindingTargetOptions.Add(option);
        }

        foreach (KeyboardPaletteDefinition item in KeyboardPaletteOrder)
        {
            var option = new BindingTargetOption(
                KeyboardTargetId(item.Key, item.Modifiers),
                GetKeyboardPaletteDisplay(item),
                GetKeyboardPaletteSection(item));
            BindingTargetOptions.Add(option);
            KeyboardPaletteOptions.Add(option);
        }

        foreach (MousePaletteDefinition item in MousePaletteOrder)
        {
            var option = new BindingTargetOption(
                MouseTargetId(item.Action),
                GetMousePaletteDisplay(item),
                GetMousePaletteSection(item));
            BindingTargetOptions.Add(option);
            MousePaletteOptions.Add(option);
            if (!InputMappingProfile.IsWheelMouseAction(item.Action))
            {
                AnalogMousePaletteOptions.Add(option);
            }
        }


        foreach (AnalogGamepadTarget target in new[]
        {
            AnalogGamepadTarget.LeftStick,
            AnalogGamepadTarget.RightStick,
            AnalogGamepadTarget.LeftTrigger,
            AnalogGamepadTarget.RightTrigger
        })
        {
            AnalogGamepadAxisPaletteOptions.Add(new BindingTargetOption(
                GamepadAxisTargetId(target),
                GetGamepadAxisTargetName(target),
                L("Loc.B3.Mapping.Group.GamepadAxes", "手柄模拟轴")));
        }

        foreach (AnalogMouseAxisAction action in new[]
        {
            AnalogMouseAxisAction.MouseControl,
            AnalogMouseAxisAction.HorizontalScroll,
            AnalogMouseAxisAction.VerticalScroll,
            AnalogMouseAxisAction.FourWayScroll
        })
        {
            AnalogMouseAxisPaletteOptions.Add(new BindingTargetOption(
                MouseAxisTargetId(action),
                GetMouseAxisTargetName(action),
                L("Loc.B3.Mapping.Group.MouseAxes", "鼠标模拟轴")));
        }

        foreach (MacroEditorViewModel macro in Macros)
        {
            var option = new BindingTargetOption(
                MacroTargetId(macro.Id),
                LF("Loc.B3.Mapping.Macro.PaletteItem", $"宏 · {(string.IsNullOrWhiteSpace(macro.Name) ? L("Loc.B3.Mapping.Macro.Untitled", "未命名") : macro.Name.Trim())}"),
                L("Loc.B3.Mapping.Group.Macro", "宏"));
            BindingTargetOptions.Add(option);
            MacroPaletteOptions.Add(option);
        }

        foreach (ButtonBindingRowViewModel row in Bindings)
        {
            row.RefreshTargetDisplay();
        }
        foreach (AnalogBindingRowViewModel row in AnalogBindings)
        {
            row.RefreshTargetDisplay();
        }

        RefreshPaletteBoundSources();
    }

    private void AddTargetOption(BindingTargetOption option, bool includeInButtonPalette)
    {
        BindingTargetOptions.Add(option);
        if (includeInButtonPalette)
        {
            ButtonPaletteOptions.Add(option);
        }
    }

    public bool TryAssignTarget(D10InputSource source, string targetId) =>
        TryAssignTargetCore(source, targetId, applyWheelDefaults: true);

    private bool TryAssignTargetCore(D10InputSource source, string targetId, bool applyWheelDefaults)
    {
        if (string.IsNullOrWhiteSpace(targetId) ||
            !BindingTargetOptions.Any(option => string.Equals(option.Id, targetId, StringComparison.Ordinal)))
        {
            return false;
        }

        ButtonBindingRowViewModel row = GetBinding(source);
        if (source is D10InputSource.M1 or D10InputSource.M2 && targetId == "pass")
        {
            // M1/M2 have no software pass-through bit. "保持默认" therefore means
            // leave the dedicated software mapping unassigned; any onboard mapping is independent.
            targetId = "none";
        }

        bool targetIsWheel = TryParseMouseTargetId(targetId, out VirtualMouseAction targetMouseAction) &&
            InputMappingProfile.IsWheelMouseAction(targetMouseAction);
        bool sourceWasWheel = row.IsDigitalWheelBinding;
        if (applyWheelDefaults && targetIsWheel && !sourceWasWheel)
        {
            // Palette/click assignment creates a NEW wheel mapping. Global policies are defaults
            // only for this case; wheel->wheel retargeting preserves the source row's tuned values.
            row.WheelStepCount = 1;
            row.WheelRepeatWhileHeld = DigitalWheelRepeatAllEnabled;
            row.WheelRepeatIntervalMilliseconds = DigitalWheelRepeatIntervalAllEnabled
                ? DigitalWheelRepeatIntervalAllMilliseconds
                : 50;
        }

        row.SelectedTargetId = targetId;
        return true;
    }

    public string GetTargetDisplay(D10InputSource source) => GetBinding(source).TargetDisplay;

    public string GetDiagramTargetDisplay(D10InputSource source) => GetBinding(source).DiagramTargetDisplay;

    public InputBindingDefinition GetDraggableDigitalBinding(D10InputSource source)
    {
        ButtonBindingRowViewModel row = GetBinding(source);
        InputBindingDefinition binding = BuildBinding(row);
        if (binding.Kind == InputBindingKind.PassThrough &&
            InputMappingProfile.TryGetPassThroughTarget(source, out VirtualGamepadButton passThroughTarget))
        {
            binding.Kind = InputBindingKind.VirtualButton;
            binding.TargetButton = passThroughTarget;
        }
        return binding;
    }

    public bool TryAssignDigitalBinding(D10InputSource destination, InputBindingDefinition template)
    {
        ArgumentNullException.ThrowIfNull(template);
        string targetId = TargetId(template);
        ButtonBindingRowViewModel row = GetBinding(destination);
        bool wheel = template.Kind == InputBindingKind.Mouse && InputMappingProfile.IsWheelMouseAction(template.TargetMouseAction);
        row.WheelStepCount = wheel ? template.WheelStepCount : 1;
        row.WheelRepeatWhileHeld = wheel && template.WheelRepeatWhileHeld;
        row.WheelRepeatIntervalMilliseconds = wheel ? template.WheelRepeatIntervalMilliseconds : 50;

        // Entity drag means exact relocation/copy of the already tuned binding. Do NOT apply any
        // global default here: the user's step count, repeat-enable and interval are copied verbatim.
        // Still pass through the normal target validation/M1-M2 normalization path.
        return TryAssignTargetCore(destination, targetId, applyWheelDefaults: false);
    }

    public AnalogBindingDefinition GetDraggableAnalogBinding(AnalogInputSource source)
    {
        AnalogBindingDefinition binding = BuildAnalogBinding(GetAnalogBinding(source));
        if (binding.Kind == AnalogBindingKind.NativeAxis)
        {
            binding.Kind = AnalogBindingKind.GamepadAxis;
            binding.TargetGamepadAxis = source switch
            {
                AnalogInputSource.LeftStick => AnalogGamepadTarget.LeftStick,
                AnalogInputSource.RightStick => AnalogGamepadTarget.RightStick,
                AnalogInputSource.LeftTrigger => AnalogGamepadTarget.LeftTrigger,
                AnalogInputSource.RightTrigger => AnalogGamepadTarget.RightTrigger,
                _ => AnalogGamepadTarget.None
            };
        }

        return binding;
    }

    public bool CanAssignAnalogBinding(AnalogInputSource destination, AnalogBindingDefinition template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return CanAssignAnalogTarget(destination, AnalogTargetId(template));
    }

    public bool TryCopyAnalogBinding(AnalogInputSource destination, AnalogBindingDefinition template)
    {
        ArgumentNullException.ThrowIfNull(template);
        string targetId = AnalogTargetId(template);
        if (!CanAssignAnalogTarget(destination, targetId))
        {
            return false;
        }

        AnalogBindingRowViewModel row = GetAnalogBinding(destination);
        // Copy Mouse2 tuning before SelectedTargetId, because target changes use immediate
        // auto-save and must see the complete parameter snapshot in that same save.
        row.GamepadStickTuning = template.GamepadStickTuning;
        row.GamepadTriggerTuning = template.GamepadTriggerTuning;
        row.StickDirectionMapping = template.StickDirectionMapping;
        row.SensitivityPercent = template.SensitivityPercent;
        row.ScrollSensitivityPercent = template.ScrollSensitivityPercent;
        row.DeadzonePercent = template.DeadzonePercent;
        row.LowSpeedEndPercent = template.LowSpeedEndPercent;
        row.LowSpeedGainPercent = template.LowSpeedGainPercent;
        row.MiddleGainPercent = template.MiddleGainPercent;
        row.HighSpeedStartPercent = template.HighSpeedStartPercent;
        row.HighSpeedGainStepPerPercent = template.HighSpeedGainStepPerPercent;
        row.InvertX = template.InvertX;
        row.InvertY = template.InvertY;
        row.SelectedTargetId = targetId;
        return true;
    }

    public bool CanAssignAnalogTarget(AnalogInputSource source, string targetId)
    {
        if (targetId is "native" or "none")
        {
            return true;
        }

        bool stick = source is AnalogInputSource.LeftStick or AnalogInputSource.RightStick;
        bool trigger = source is AnalogInputSource.LeftTrigger or AnalogInputSource.RightTrigger;

        if (TryParseGamepadAxisTargetId(targetId, out AnalogGamepadTarget gamepadAxis))
        {
            bool targetStick = gamepadAxis is AnalogGamepadTarget.LeftStick or AnalogGamepadTarget.RightStick;
            bool targetTrigger = gamepadAxis is AnalogGamepadTarget.LeftTrigger or AnalogGamepadTarget.RightTrigger;
            return (stick && targetStick) || (trigger && targetTrigger);
        }

        if (TryParseMouseAxisTargetId(targetId, out _))
        {
            return stick;
        }

        if (targetId == "stick-directions") return stick;

        if (!trigger)
        {
            return false;
        }

        if (targetId.StartsWith("btn:", StringComparison.Ordinal) &&
            Enum.TryParse(targetId[4..], out VirtualGamepadButton _))
        {
            return true;
        }
        if (TryParseKeyboardTargetId(targetId, out _, out _))
        {
            return true;
        }
        if (TryParseMouseTargetId(targetId, out VirtualMouseAction action))
        {
            return !InputMappingProfile.IsWheelMouseAction(action);
        }
        if (targetId.StartsWith("macro:", StringComparison.Ordinal) &&
            Guid.TryParseExact(targetId[6..], "N", out Guid macroId))
        {
            return Macros.Any(macro => macro.Id == macroId);
        }

        return false;
    }

    public bool TryAssignAnalogTarget(AnalogInputSource source, string targetId)
    {
        if (!CanAssignAnalogTarget(source, targetId))
        {
            return false;
        }

        GetAnalogBinding(source).SelectedTargetId = targetId;
        return true;
    }

    public void SelectAnalogBinding(AnalogInputSource source)
    {
        SelectedAnalogBinding = GetAnalogBinding(source);
        OnPropertyChanged(nameof(HasSelectedAnalogMouseAxis));
    }

    public void ClearSelectedAnalogBinding()
    {
        SelectedAnalogBinding = null;
    }

    public string GetAnalogTargetDisplay(AnalogInputSource source) => GetAnalogBinding(source).TargetDisplay;

    public string GetAnalogDiagramTargetDisplay(AnalogInputSource source) => GetAnalogBinding(source).DiagramTargetDisplay;

    private ButtonBindingRowViewModel GetBinding(D10InputSource source)
    {
        ButtonBindingRowViewModel? row = Bindings.FirstOrDefault(item => item.Source == source);
        if (row is null)
        {
            throw new InvalidOperationException($"找不到 {source} 的按键映射行。");
        }
        return row;
    }

    private AnalogBindingRowViewModel GetAnalogBinding(AnalogInputSource source)
    {
        AnalogBindingRowViewModel? row = AnalogBindings.FirstOrDefault(item => item.Source == source);
        if (row is null)
        {
            throw new InvalidOperationException($"找不到 {source} 的模拟轴映射行。");
        }
        return row;
    }

    private string ResolveTargetDisplay(D10InputSource source, string targetId)
    {
        if (targetId == "pass")
        {
            return source is D10InputSource.M1 or D10InputSource.M2 ? L("Loc.B3.Mapping.Target.Unassigned", "未分配") : GetSourceName(source);
        }
        if (targetId == "none")
        {
            return source is D10InputSource.M1 or D10InputSource.M2 ? L("Loc.B3.Mapping.Target.Unassigned", "未分配") : L("Loc.B3.Mapping.Target.Disabled", "已禁用");
        }
        if (targetId.StartsWith("btn:", StringComparison.Ordinal) &&
            Enum.TryParse(targetId[4..], out VirtualGamepadButton button))
        {
            return GetVirtualButtonName(button);
        }
        if (TryParseTriggerTargetId(targetId, out VirtualGamepadTrigger trigger))
        {
            return GetTriggerTargetName(trigger);
        }
        if (TryParseKeyboardTargetId(targetId, out VirtualKeyboardKey keyboardKey, out KeyboardModifier keyboardModifiers))
        {
            return L("Loc.B3.Mapping.Prefix.Keyboard", "键盘 · ") + GetKeyboardTargetName(keyboardKey, keyboardModifiers);
        }
        if (TryParseMouseTargetId(targetId, out VirtualMouseAction mouseAction))
        {
            return L("Loc.B3.Mapping.Prefix.Mouse", "鼠标 · ") + GetMouseTargetName(mouseAction);
        }
        if (targetId.StartsWith("macro:", StringComparison.Ordinal))
        {
            BindingTargetOption? macro = MacroPaletteOptions.FirstOrDefault(option =>
                string.Equals(option.Id, targetId, StringComparison.Ordinal));
            return macro?.Display ?? L("Loc.B3.Mapping.Group.Macro", "宏");
        }
        return L("Loc.B3.Mapping.Target.Unassigned", "未分配");
    }

    private string ResolveDiagramTargetDisplay(D10InputSource source, string targetId)
    {
        if (targetId == "pass")
        {
            return source is D10InputSource.M1 or D10InputSource.M2 ? L("Loc.B3.Mapping.Target.Unassigned", "未分配") : GetSourceDiagramName(source);
        }
        if (targetId == "none")
        {
            return source is D10InputSource.M1 or D10InputSource.M2 ? L("Loc.B3.Mapping.Target.Unassigned", "未分配") : L("Loc.B3.Mapping.Target.Disabled", "已禁用");
        }
        if (targetId.StartsWith("btn:", StringComparison.Ordinal) &&
            Enum.TryParse(targetId[4..], out VirtualGamepadButton button))
        {
            return GetButtonPaletteDisplay(button);
        }
        if (TryParseTriggerTargetId(targetId, out VirtualGamepadTrigger trigger))
        {
            return GetTriggerTargetName(trigger);
        }
        if (TryParseKeyboardTargetId(targetId, out VirtualKeyboardKey keyboardKey, out KeyboardModifier keyboardModifiers))
        {
            return GetKeyboardTargetName(keyboardKey, keyboardModifiers);
        }
        if (TryParseMouseTargetId(targetId, out VirtualMouseAction mouseAction))
        {
            return GetMouseTargetName(mouseAction);
        }
        if (targetId.StartsWith("macro:", StringComparison.Ordinal) &&
            Guid.TryParseExact(targetId[6..], "N", out Guid macroId))
        {
            MacroEditorViewModel? macro = Macros.FirstOrDefault(item => item.Id == macroId);
            return string.IsNullOrWhiteSpace(macro?.Name) ? L("Loc.B3.Mapping.Group.Macro", "宏") : macro.Name.Trim();
        }
        return L("Loc.B3.Mapping.Target.Unassigned", "未分配");
    }

    private string ResolveAnalogTargetDisplay(AnalogInputSource source, string targetId)
    {
        if (targetId == "stick-directions") return L("Loc.StickDirections.Action", "四方向映射");
        if (targetId == "native")
        {
            return GetAnalogSourceName(source);
        }
        if (targetId == "none")
        {
            return L("Loc.B3.Mapping.Target.Disabled", "已禁用");
        }
        if (TryParseGamepadAxisTargetId(targetId, out AnalogGamepadTarget gamepadAxis))
        {
            return L("Loc.B3.Mapping.Prefix.GamepadAxis", "手柄模拟轴 · ") + GetGamepadAxisTargetName(gamepadAxis);
        }
        if (targetId.StartsWith("btn:", StringComparison.Ordinal) &&
            Enum.TryParse(targetId[4..], out VirtualGamepadButton button))
        {
            return L("Loc.B3.Mapping.Prefix.Gamepad", "手柄 · ") + GetVirtualButtonName(button);
        }
        if (TryParseKeyboardTargetId(targetId, out VirtualKeyboardKey key, out KeyboardModifier modifiers))
        {
            return L("Loc.B3.Mapping.Prefix.Keyboard", "键盘 · ") + GetKeyboardTargetName(key, modifiers);
        }
        if (TryParseMouseTargetId(targetId, out VirtualMouseAction mouseAction))
        {
            return L("Loc.B3.Mapping.Prefix.Mouse", "鼠标 · ") + GetMouseTargetName(mouseAction);
        }
        if (TryParseMouseAxisTargetId(targetId, out AnalogMouseAxisAction axisAction))
        {
            return L("Loc.B3.Mapping.Prefix.MouseAxis", "鼠标模拟轴 · ") + GetMouseAxisTargetName(axisAction);
        }
        if (targetId.StartsWith("macro:", StringComparison.Ordinal))
        {
            BindingTargetOption? macro = MacroPaletteOptions.FirstOrDefault(option =>
                string.Equals(option.Id, targetId, StringComparison.Ordinal));
            return macro?.Display ?? L("Loc.B3.Mapping.Group.Macro", "宏");
        }
        return L("Loc.B3.Mapping.Target.Unassigned", "未分配");
    }

    private string ResolveAnalogDiagramTargetDisplay(AnalogInputSource source, string targetId)
    {
        if (targetId == "stick-directions") return L("Loc.StickDirections.Short", "四方向");
        if (targetId == "native")
        {
            return GetAnalogSourceName(source);
        }
        if (targetId == "none")
        {
            return L("Loc.B3.Mapping.Target.Disabled", "已禁用");
        }
        if (TryParseGamepadAxisTargetId(targetId, out AnalogGamepadTarget gamepadAxis))
        {
            return GetGamepadAxisTargetName(gamepadAxis);
        }
        if (targetId.StartsWith("btn:", StringComparison.Ordinal) &&
            Enum.TryParse(targetId[4..], out VirtualGamepadButton button))
        {
            return GetButtonPaletteDisplay(button);
        }
        if (TryParseKeyboardTargetId(targetId, out VirtualKeyboardKey key, out KeyboardModifier modifiers))
        {
            return GetKeyboardTargetName(key, modifiers);
        }
        if (TryParseMouseTargetId(targetId, out VirtualMouseAction mouseAction))
        {
            return GetMouseTargetName(mouseAction);
        }
        if (TryParseMouseAxisTargetId(targetId, out AnalogMouseAxisAction axisAction))
        {
            return GetMouseAxisTargetName(axisAction);
        }
        if (targetId.StartsWith("macro:", StringComparison.Ordinal) &&
            Guid.TryParseExact(targetId[6..], "N", out Guid macroId))
        {
            MacroEditorViewModel? macro = Macros.FirstOrDefault(item => item.Id == macroId);
            return string.IsNullOrWhiteSpace(macro?.Name) ? L("Loc.B3.Mapping.Group.Macro", "宏") : macro.Name.Trim();
        }
        return L("Loc.B3.Mapping.Target.Unassigned", "未分配");
    }

    private void RefreshPaletteBoundSources()
    {
        // Reverse lookup is intentionally display-only and crosses the hard digital/analog edit boundary.
        // The palette answers only “which physical sources currently produce this target?”.
        // No extra mode label is needed because the source names themselves are unambiguous.
        var sourcesByTarget = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (ButtonBindingRowViewModel row in Bindings)
        {
            string targetId = GetEffectivePaletteTargetId(row);
            if (targetId is "none" or "pass")
            {
                continue;
            }

            AddPaletteSource(sourcesByTarget, targetId, GetPaletteSourceName(row.Source));
        }

        foreach (AnalogBindingRowViewModel row in AnalogBindings)
        {
            string targetId = GetEffectivePaletteTargetId(row);
            if (targetId is "none" or "native")
            {
                continue;
            }

            AddPaletteSource(sourcesByTarget, targetId, GetPaletteSourceName(row.Source));
        }

        // Refresh every object that can actually be rendered in a palette. Some hand-button
        // palette entries intentionally use display-specific BindingTargetOption instances rather
        // than the registry objects in BindingTargetOptions, so updating the registry alone leaves
        // their right-side reverse hints blank even though the reverse index is correct.
        IEnumerable<BindingTargetOption> paletteOptions = BindingTargetOptions
            .Concat(ButtonPaletteOptions)
            .Concat(AnalogButtonPaletteOptions)
            .Concat(KeyboardPaletteOptions)
            .Append(StickDirectionOption)
            .Concat(MousePaletteOptions)
            .Concat(AnalogMousePaletteOptions)
            .Concat(MacroPaletteOptions)
            .Concat(AnalogGamepadAxisPaletteOptions)
            .Concat(AnalogMouseAxisPaletteOptions)
            .Distinct();

        foreach (BindingTargetOption option in paletteOptions)
        {
            option.SetBoundSources(sourcesByTarget.TryGetValue(option.Id, out List<string>? names)
                ? string.Join(" / ", names)
                : string.Empty);
        }
    }

    private static void AddPaletteSource(
        Dictionary<string, List<string>> sourcesByTarget,
        string targetId,
        string sourceName)
    {
        if (!sourcesByTarget.TryGetValue(targetId, out List<string>? names))
        {
            names = new List<string>();
            sourcesByTarget[targetId] = names;
        }

        if (!names.Contains(sourceName, StringComparer.Ordinal))
        {
            names.Add(sourceName);
        }
    }

    private static string GetEffectivePaletteTargetId(ButtonBindingRowViewModel row)
    {
        if (row.SelectedTargetId == "pass" &&
            InputMappingProfile.TryGetPassThroughTarget(row.Source, out VirtualGamepadButton passThroughTarget))
        {
            return ButtonTargetId(passThroughTarget);
        }

        return row.SelectedTargetId;
    }

    private static string GetEffectivePaletteTargetId(AnalogBindingRowViewModel row)
    {
        if (row.SelectedTargetId != "native")
        {
            return row.SelectedTargetId;
        }

        AnalogGamepadTarget nativeTarget = row.Source switch
        {
            AnalogInputSource.LeftStick => AnalogGamepadTarget.LeftStick,
            AnalogInputSource.RightStick => AnalogGamepadTarget.RightStick,
            AnalogInputSource.LeftTrigger => AnalogGamepadTarget.LeftTrigger,
            AnalogInputSource.RightTrigger => AnalogGamepadTarget.RightTrigger,
            _ => AnalogGamepadTarget.None
        };
        return nativeTarget == AnalogGamepadTarget.None ? "native" : GamepadAxisTargetId(nativeTarget);
    }

    public static string GetPaletteSourceName(D10InputSource source) => source switch
    {
        D10InputSource.DpadUp => "↑",
        D10InputSource.DpadDown => "↓",
        D10InputSource.DpadLeft => "←",
        D10InputSource.DpadRight => "→",
        D10InputSource.Start => "START",
        D10InputSource.Back => "VIEW",
        D10InputSource.LeftThumb => "LS",
        D10InputSource.RightThumb => "RS",
        D10InputSource.LeftShoulder => "LB",
        D10InputSource.RightShoulder => "RB",
        D10InputSource.A => "A",
        D10InputSource.B => "B",
        D10InputSource.X => "X",
        D10InputSource.Y => "Y",
        D10InputSource.M1 => "M1",
        D10InputSource.M2 => "M2",
        _ => source.ToString()
    };

    public static string GetPaletteSourceName(AnalogInputSource source) => source switch
    {
        AnalogInputSource.LeftStick => L("Loc.B3.Mapping.AnalogSource.LeftStick", "左摇杆"),
        AnalogInputSource.RightStick => L("Loc.B3.Mapping.AnalogSource.RightStick", "右摇杆"),
        AnalogInputSource.LeftTrigger => "LT",
        AnalogInputSource.RightTrigger => "RT",
        _ => source.ToString()
    };

    private void RaiseBindingReferenceProperties()
    {
        OnPropertyChanged(nameof(DpadUpBinding));
        OnPropertyChanged(nameof(DpadDownBinding));
        OnPropertyChanged(nameof(DpadLeftBinding));
        OnPropertyChanged(nameof(DpadRightBinding));
        OnPropertyChanged(nameof(StartBinding));
        OnPropertyChanged(nameof(BackBinding));
        OnPropertyChanged(nameof(LeftThumbBinding));
        OnPropertyChanged(nameof(RightThumbBinding));
        OnPropertyChanged(nameof(LeftShoulderBinding));
        OnPropertyChanged(nameof(RightShoulderBinding));
        OnPropertyChanged(nameof(ABinding));
        OnPropertyChanged(nameof(BBinding));
        OnPropertyChanged(nameof(XBinding));
        OnPropertyChanged(nameof(YBinding));
        OnPropertyChanged(nameof(M1Binding));
        OnPropertyChanged(nameof(M2Binding));
        OnPropertyChanged(nameof(LeftStickAnalogBinding));
        OnPropertyChanged(nameof(RightStickAnalogBinding));
        OnPropertyChanged(nameof(LeftTriggerAnalogBinding));
        OnPropertyChanged(nameof(RightTriggerAnalogBinding));
        OnPropertyChanged(nameof(RearLeftTriggerDiagramTargetDisplay));
        OnPropertyChanged(nameof(RearRightTriggerDiagramTargetDisplay));
    }

    private void BindingRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_batchUpdatingDigitalWheelSettings)
        {
            return;
        }

        if (e.PropertyName == nameof(ButtonBindingRowViewModel.SelectedTargetId))
        {
            RefreshPaletteBoundSources();
            MarkDirty(saveImmediately: true);
        }
        else if (e.PropertyName == nameof(ButtonBindingRowViewModel.WheelRepeatIntervalMilliseconds) &&
                 sender is ButtonBindingRowViewModel intervalSource &&
                 intervalSource.IsDigitalWheelBinding &&
                 DigitalWheelRepeatIntervalAllEnabled)
        {
            // Shared-interval mode is live synchronization: editing any current wheel binding
            // broadcasts that interval to all other current wheel bindings and updates the future default.
            ApplyDigitalWheelRepeatIntervalToAll(intervalSource.WheelRepeatIntervalMilliseconds);
        }
        else if (e.PropertyName is nameof(ButtonBindingRowViewModel.WheelStepCount) or
                 nameof(ButtonBindingRowViewModel.WheelRepeatWhileHeld) or
                 nameof(ButtonBindingRowViewModel.WheelRepeatIntervalMilliseconds))
        {
            // Wheel sliders / repeat toggles may change quickly; coalesce save+IPC updates.
            MarkDirty();
        }
    }

    public void SetDigitalWheelRepeatAllEnabled(bool enabled)
    {
        if (!_isLoaded)
        {
            return;
        }

        // One-way valve semantics:
        //   OFF -> ON: enable repeat on every CURRENT wheel binding and use ON for FUTURE new wheels.
        //   ON  -> OFF: stop future automatic enabling only; never roll back current per-key states.
        // The left per-binding checkbox stays fully independent in both directions.
        bool policyChanged = DigitalWheelRepeatAllEnabled != enabled;
        bool bindingChanged = false;
        DigitalWheelRepeatAllEnabled = enabled;

        if (enabled)
        {
            _batchUpdatingDigitalWheelSettings = true;
            try
            {
                foreach (ButtonBindingRowViewModel row in Bindings.Where(row => row.IsDigitalWheelBinding))
                {
                    if (!row.WheelRepeatWhileHeld)
                    {
                        row.WheelRepeatWhileHeld = true;
                        bindingChanged = true;
                    }
                }
            }
            finally
            {
                _batchUpdatingDigitalWheelSettings = false;
            }
        }

        if (policyChanged || bindingChanged)
        {
            MarkDirty();
        }
    }

    public void SetDigitalWheelRepeatIntervalAllEnabled(bool enabled, int sourceIntervalMilliseconds)
    {
        if (!_isLoaded)
        {
            return;
        }

        bool policyChanged = DigitalWheelRepeatIntervalAllEnabled != enabled;
        DigitalWheelRepeatIntervalAllEnabled = enabled;
        if (enabled)
        {
            ApplyDigitalWheelRepeatIntervalToAll(sourceIntervalMilliseconds, policyChanged);
            return;
        }

        // Disabling shared interval is also one-way/non-destructive: preserve the last applied
        // interval on every existing binding and merely stop future synchronization/defaulting.
        if (policyChanged)
        {
            MarkDirty();
        }
    }

    private void ApplyDigitalWheelRepeatIntervalToAll(int intervalMilliseconds, bool forceDirty = false)
    {
        int interval = Math.Clamp(intervalMilliseconds, 10, 1000);
        bool policyValueChanged = DigitalWheelRepeatIntervalAllMilliseconds != interval;
        bool bindingChanged = false;
        DigitalWheelRepeatIntervalAllMilliseconds = interval;

        _batchUpdatingDigitalWheelSettings = true;
        try
        {
            foreach (ButtonBindingRowViewModel row in Bindings.Where(row => row.IsDigitalWheelBinding))
            {
                if (row.WheelRepeatIntervalMilliseconds != interval)
                {
                    row.WheelRepeatIntervalMilliseconds = interval;
                    bindingChanged = true;
                }
            }
        }
        finally
        {
            _batchUpdatingDigitalWheelSettings = false;
        }

        if (forceDirty || policyValueChanged || bindingChanged)
        {
            MarkDirty();
        }
    }

    public void ResetDigitalWheelRepeatIntervalToDefault(ButtonBindingRowViewModel row)
    {
        if (!_isLoaded || !row.IsDigitalWheelBinding)
        {
            return;
        }

        const int defaultIntervalMilliseconds = 50;
        if (DigitalWheelRepeatIntervalAllEnabled)
        {
            // Shared-interval mode is a live synchronization policy. Restoring the currently
            // edited interval therefore restores the shared value and every current wheel binding.
            ApplyDigitalWheelRepeatIntervalToAll(defaultIntervalMilliseconds);
            return;
        }

        // With shared interval disabled, reset only the currently edited physical binding.
        // BindingRow_PropertyChanged owns the normal dirty/save path for this per-binding edit.
        if (row.WheelRepeatIntervalMilliseconds != defaultIntervalMilliseconds)
        {
            row.WheelRepeatIntervalMilliseconds = defaultIntervalMilliseconds;
        }
    }

    public void ResetAllDigitalWheelRepeatSettings()
    {
        if (!_isLoaded)
        {
            return;
        }

        bool changed = DigitalWheelRepeatAllEnabled || DigitalWheelRepeatIntervalAllEnabled;
        DigitalWheelRepeatAllEnabled = false;
        DigitalWheelRepeatIntervalAllEnabled = false;

        _batchUpdatingDigitalWheelSettings = true;
        try
        {
            foreach (ButtonBindingRowViewModel row in Bindings.Where(row => row.IsDigitalWheelBinding))
            {
                if (row.WheelRepeatWhileHeld)
                {
                    row.WheelRepeatWhileHeld = false;
                    changed = true;
                }
            }
        }
        finally
        {
            _batchUpdatingDigitalWheelSettings = false;
        }

        // Preserve every mapping, step count and interval value. This button only clears the
        // repeat-enable layer and both apply-all policies.
        if (changed)
        {
            MarkDirty();
        }
    }

    private void AnalogBindingRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is AnalogBindingRowViewModel row)
        {
            if (ReferenceEquals(row, SelectedAnalogBinding))
            {
                OnPropertyChanged(nameof(HasSelectedAnalogMouseAxis));
            }

            if (e.PropertyName == nameof(AnalogBindingRowViewModel.SelectedTargetId))
            {
                if (row.Source == AnalogInputSource.LeftTrigger)
                {
                    OnPropertyChanged(nameof(RearRightTriggerDiagramTargetDisplay));
                }
                else if (row.Source == AnalogInputSource.RightTrigger)
                {
                    OnPropertyChanged(nameof(RearLeftTriggerDiagramTargetDisplay));
                }

                RefreshPaletteBoundSources();
                // Mapping target changes keep the Mouse1 immediate-save contract.
                MarkDirty(saveImmediately: true);
            }
            else if (e.PropertyName is nameof(AnalogBindingRowViewModel.GamepadStickTuning) or
                     nameof(AnalogBindingRowViewModel.GamepadTriggerTuning) or
                     nameof(AnalogBindingRowViewModel.StickDirectionMapping) or
                     nameof(AnalogBindingRowViewModel.SensitivityPercent) or
                     nameof(AnalogBindingRowViewModel.ScrollSensitivityPercent) or
                     nameof(AnalogBindingRowViewModel.DeadzonePercent) or
                     nameof(AnalogBindingRowViewModel.LowSpeedEndPercent) or
                     nameof(AnalogBindingRowViewModel.LowSpeedGainPercent) or
                     nameof(AnalogBindingRowViewModel.MiddleGainPercent) or
                     nameof(AnalogBindingRowViewModel.HighSpeedStartPercent) or
                     nameof(AnalogBindingRowViewModel.HighSpeedGainStepPerPercent) or
                     nameof(AnalogBindingRowViewModel.InvertX) or
                     nameof(AnalogBindingRowViewModel.InvertY))
            {
                // Sliders can raise many changes per drag; coalesce those disk/IPC writes.
                MarkDirty();
            }
        }
    }

    private void Macro_Changed(object? sender, EventArgs e)
    {
        // Keep assignment ComboBox item collections stable while the user is typing a macro name.
        // The new name is reflected after save/reload; add/delete operations still rebuild the list.
        MarkDirty();
    }

    private void MarkDirty(bool saveImmediately = false)
    {
        IsDirty = true;
        _changeVersion++;
        StatusText = string.Empty;
        OnPropertyChanged(nameof(MappingSummary));
        EngineeringSnapshotChanged?.Invoke(this, EventArgs.Empty);
        // Macro editor sessions deliberately defer disk/IPC persistence until explicit save.
        ScheduleAutoSave(saveImmediately ? TimeSpan.Zero : TimeSpan.FromMilliseconds(350));
    }

    private string NextMacroName()
    {
        int index = 1;
        var existing = new HashSet<string>(Macros.Select(macro => macro.Name), StringComparer.OrdinalIgnoreCase);
        string Candidate(int value) => LF("Loc.B3.Mapping.Macro.DefaultName", $"宏 {value}");
        while (existing.Contains(Candidate(index)))
        {
            index++;
        }
        return Candidate(index);
    }

    private static string TargetId(InputBindingDefinition binding) => binding.Kind switch
    {
        InputBindingKind.PassThrough => "pass",
        InputBindingKind.Disabled => "none",
        InputBindingKind.VirtualButton => ButtonTargetId(binding.TargetButton),
        InputBindingKind.VirtualTrigger when binding.TargetTrigger != VirtualGamepadTrigger.None => TriggerTargetId(binding.TargetTrigger),
        InputBindingKind.Keyboard when binding.TargetKey != VirtualKeyboardKey.None => KeyboardTargetId(binding.TargetKey, binding.TargetModifiers),
        InputBindingKind.Mouse when binding.TargetMouseAction != VirtualMouseAction.None => MouseTargetId(binding.TargetMouseAction),
        InputBindingKind.Macro when binding.MacroId is Guid id => MacroTargetId(id),
        _ => "none"
    };

    private static string DefaultTargetId(D10InputSource source) =>
        source is D10InputSource.M1 or D10InputSource.M2 ? "none" : "pass";

    private static string AnalogTargetId(AnalogBindingDefinition binding) => binding.Kind switch
    {
        AnalogBindingKind.StickDirections => "stick-directions",
        AnalogBindingKind.NativeAxis => "native",
        AnalogBindingKind.Disabled => "none",
        AnalogBindingKind.GamepadAxis when binding.TargetGamepadAxis != AnalogGamepadTarget.None => GamepadAxisTargetId(binding.TargetGamepadAxis),
        AnalogBindingKind.VirtualButton => ButtonTargetId(binding.TargetButton),
        AnalogBindingKind.Keyboard when binding.TargetKey != VirtualKeyboardKey.None => KeyboardTargetId(binding.TargetKey, binding.TargetModifiers),
        AnalogBindingKind.MouseAction when binding.TargetMouseAction != VirtualMouseAction.None => MouseTargetId(binding.TargetMouseAction),
        AnalogBindingKind.Macro when binding.MacroId is Guid id => MacroTargetId(id),
        AnalogBindingKind.MouseAxis when binding.TargetMouseAxis != AnalogMouseAxisAction.None => MouseAxisTargetId(binding.TargetMouseAxis),
        _ => "native"
    };

    private static string GamepadAxisTargetId(AnalogGamepadTarget target) => "gamepad-axis:" + target;

    private static bool TryParseGamepadAxisTargetId(string targetId, out AnalogGamepadTarget target)
    {
        target = AnalogGamepadTarget.None;
        return targetId.StartsWith("gamepad-axis:", StringComparison.Ordinal) &&
               Enum.TryParse(targetId[13..], out target) &&
               target != AnalogGamepadTarget.None;
    }

    private static string MouseTargetId(VirtualMouseAction action) => "mouse:" + action;
    private static string MouseAxisTargetId(AnalogMouseAxisAction action) => "mouse-axis:" + action;

    private static bool TryParseMouseAxisTargetId(string targetId, out AnalogMouseAxisAction action)
    {
        action = AnalogMouseAxisAction.None;
        return targetId.StartsWith("mouse-axis:", StringComparison.Ordinal) &&
               Enum.TryParse(targetId[11..], out action) &&
               action != AnalogMouseAxisAction.None;
    }

    private static bool TryParseMouseTargetId(string targetId, out VirtualMouseAction action)
    {
        action = VirtualMouseAction.None;
        return targetId.StartsWith("mouse:", StringComparison.Ordinal) &&
               Enum.TryParse(targetId[6..], out action) &&
               action != VirtualMouseAction.None;
    }

    private static string ButtonTargetId(VirtualGamepadButton button) => "btn:" + button;
    private static string TriggerTargetId(VirtualGamepadTrigger trigger) => "trigger:" + trigger;

    private static bool TryParseTriggerTargetId(string targetId, out VirtualGamepadTrigger trigger)
    {
        trigger = VirtualGamepadTrigger.None;
        return targetId.StartsWith("trigger:", StringComparison.Ordinal) &&
               Enum.TryParse(targetId[8..], out trigger) &&
               trigger != VirtualGamepadTrigger.None;
    }

    private static string KeyboardTargetId(VirtualKeyboardKey key, KeyboardModifier modifiers = KeyboardModifier.None) =>
        modifiers == KeyboardModifier.None ? "key:" + key : $"key:{key}|{modifiers}";

    private static bool TryParseKeyboardTargetId(
        string targetId,
        out VirtualKeyboardKey key,
        out KeyboardModifier modifiers)
    {
        key = VirtualKeyboardKey.None;
        modifiers = KeyboardModifier.None;
        if (!targetId.StartsWith("key:", StringComparison.Ordinal))
        {
            return false;
        }

        string payload = targetId[4..];
        int separator = payload.IndexOf('|');
        string keyText = separator >= 0 ? payload[..separator] : payload;
        string modifierText = separator >= 0 ? payload[(separator + 1)..] : string.Empty;
        if (!Enum.TryParse(keyText, out key) || key == VirtualKeyboardKey.None)
        {
            key = VirtualKeyboardKey.None;
            return false;
        }

        if (!string.IsNullOrEmpty(modifierText) &&
            (!Enum.TryParse(modifierText, out modifiers) || (modifiers & ~KeyboardModifier.Shift) != 0))
        {
            key = VirtualKeyboardKey.None;
            modifiers = KeyboardModifier.None;
            return false;
        }

        return true;
    }
    private static string MacroTargetId(Guid id) => "macro:" + id.ToString("N");

    private sealed record MousePaletteDefinition(
        VirtualMouseAction Action,
        string Display,
        string Section);

    private static readonly MousePaletteDefinition[] MousePaletteOrder =
    [
        new(VirtualMouseAction.LeftButton, "左键", "鼠标按键"),
        new(VirtualMouseAction.RightButton, "右键", "鼠标按键"),
        new(VirtualMouseAction.MiddleButton, "中键", "鼠标按键"),
        new(VirtualMouseAction.Back, "后退", "鼠标按键"),
        new(VirtualMouseAction.Forward, "前进", "鼠标按键"),
        new(VirtualMouseAction.WheelUp, "向上滚动", "鼠标滚轮"),
        new(VirtualMouseAction.WheelDown, "向下滚动", "鼠标滚轮"),
        new(VirtualMouseAction.WheelLeft, "向左滚动", "鼠标滚轮"),
        new(VirtualMouseAction.WheelRight, "向右滚动", "鼠标滚轮"),
        new(VirtualMouseAction.MediaPlayPause, "播放 / 暂停", "媒体"),
        new(VirtualMouseAction.MediaPrevious, "上一曲", "媒体"),
        new(VirtualMouseAction.MediaNext, "下一曲", "媒体"),
        new(VirtualMouseAction.MediaStop, "停止", "媒体"),
        new(VirtualMouseAction.VolumeUp, "音量增加", "音量"),
        new(VirtualMouseAction.VolumeDown, "音量减少", "音量"),
        new(VirtualMouseAction.VolumeMute, "静音", "音量")
    ];

    private static string GetMouseTargetName(VirtualMouseAction action)
    {
        MousePaletteDefinition? item = MousePaletteOrder.FirstOrDefault(item => item.Action == action);
        return item is null ? action.ToString() : GetMousePaletteDisplay(item);
    }

    private static string GetMousePaletteDisplay(MousePaletteDefinition item) =>
        L($"Loc.B3.Mapping.MouseAction.{item.Action}", item.Display);

    private static string GetMousePaletteSection(MousePaletteDefinition item) =>
        item.Section switch
        {
            "鼠标按键" => L("Loc.B3.Mapping.Group.MouseButtons", item.Section),
            "鼠标滚轮" => L("Loc.B3.Mapping.Group.MouseWheel", item.Section),
            "媒体" => L("Loc.B3.Mapping.Group.Media", item.Section),
            "音量" => L("Loc.B3.Mapping.Group.Volume", item.Section),
            _ => item.Section
        };

    public static string GetMouseAxisTargetName(AnalogMouseAxisAction action) => action switch
    {
        AnalogMouseAxisAction.MouseControl => L("Loc.B3.Mapping.MouseAxis.MouseControl", "鼠标控制"),
        AnalogMouseAxisAction.VerticalScroll => L("Loc.B3.Mapping.MouseAxis.VerticalScroll", "垂直滚动"),
        AnalogMouseAxisAction.HorizontalScroll => L("Loc.B3.Mapping.MouseAxis.HorizontalScroll", "水平滚动"),
        AnalogMouseAxisAction.FourWayScroll => L("Loc.B3.Mapping.MouseAxis.FourWayScroll", "四向滚动"),
        _ => L("Loc.B3.Mapping.Target.Unassigned", "未分配")
    };

    public static string GetGamepadAxisTargetName(AnalogGamepadTarget target) => target switch
    {
        AnalogGamepadTarget.LeftStick => L("Loc.B3.Mapping.GamepadAxis.LeftStick", "左摇杆"),
        AnalogGamepadTarget.RightStick => L("Loc.B3.Mapping.GamepadAxis.RightStick", "右摇杆"),
        AnalogGamepadTarget.LeftTrigger => L("Loc.B3.Mapping.GamepadAxis.LeftTrigger", "LT 线性扳机"),
        AnalogGamepadTarget.RightTrigger => L("Loc.B3.Mapping.GamepadAxis.RightTrigger", "RT 线性扳机"),
        _ => L("Loc.B3.Mapping.Target.Unassigned", "未分配")
    };

    public static string GetAnalogSourceName(AnalogInputSource source) => source switch
    {
        AnalogInputSource.LeftStick => L("Loc.B3.Mapping.AnalogSource.LeftStick", "左摇杆"),
        AnalogInputSource.RightStick => L("Loc.B3.Mapping.AnalogSource.RightStick", "右摇杆"),
        AnalogInputSource.LeftTrigger => "LT",
        AnalogInputSource.RightTrigger => "RT",
        _ => source.ToString()
    };

    private sealed record KeyboardPaletteDefinition(
        VirtualKeyboardKey Key,
        KeyboardModifier Modifiers,
        string Display,
        string Section);

    // Product order is intentional and must not follow physical QWERTY layout:
    // F1-F12 -> 1-0 -> A-Z -> punctuation -> numpad -> remaining function keys.
    private static readonly KeyboardPaletteDefinition[] KeyboardPaletteOrder =
    [
        // 1) F1-F12
        new(VirtualKeyboardKey.F1, KeyboardModifier.None, "F1", "F1–F12"),
        new(VirtualKeyboardKey.F2, KeyboardModifier.None, "F2", "F1–F12"),
        new(VirtualKeyboardKey.F3, KeyboardModifier.None, "F3", "F1–F12"),
        new(VirtualKeyboardKey.F4, KeyboardModifier.None, "F4", "F1–F12"),
        new(VirtualKeyboardKey.F5, KeyboardModifier.None, "F5", "F1–F12"),
        new(VirtualKeyboardKey.F6, KeyboardModifier.None, "F6", "F1–F12"),
        new(VirtualKeyboardKey.F7, KeyboardModifier.None, "F7", "F1–F12"),
        new(VirtualKeyboardKey.F8, KeyboardModifier.None, "F8", "F1–F12"),
        new(VirtualKeyboardKey.F9, KeyboardModifier.None, "F9", "F1–F12"),
        new(VirtualKeyboardKey.F10, KeyboardModifier.None, "F10", "F1–F12"),
        new(VirtualKeyboardKey.F11, KeyboardModifier.None, "F11", "F1–F12"),
        new(VirtualKeyboardKey.F12, KeyboardModifier.None, "F12", "F1–F12"),

        // 2) Top-row numbers, exactly 1..0.
        new(VirtualKeyboardKey.D1, KeyboardModifier.None, "1", "数字 1–0"),
        new(VirtualKeyboardKey.D2, KeyboardModifier.None, "2", "数字 1–0"),
        new(VirtualKeyboardKey.D3, KeyboardModifier.None, "3", "数字 1–0"),
        new(VirtualKeyboardKey.D4, KeyboardModifier.None, "4", "数字 1–0"),
        new(VirtualKeyboardKey.D5, KeyboardModifier.None, "5", "数字 1–0"),
        new(VirtualKeyboardKey.D6, KeyboardModifier.None, "6", "数字 1–0"),
        new(VirtualKeyboardKey.D7, KeyboardModifier.None, "7", "数字 1–0"),
        new(VirtualKeyboardKey.D8, KeyboardModifier.None, "8", "数字 1–0"),
        new(VirtualKeyboardKey.D9, KeyboardModifier.None, "9", "数字 1–0"),
        new(VirtualKeyboardKey.D0, KeyboardModifier.None, "0", "数字 1–0"),

        // 3) Alphabetical A..Z, never QWERTY order.
        new(VirtualKeyboardKey.A, KeyboardModifier.None, "A", "字母 A–Z"),
        new(VirtualKeyboardKey.B, KeyboardModifier.None, "B", "字母 A–Z"),
        new(VirtualKeyboardKey.C, KeyboardModifier.None, "C", "字母 A–Z"),
        new(VirtualKeyboardKey.D, KeyboardModifier.None, "D", "字母 A–Z"),
        new(VirtualKeyboardKey.E, KeyboardModifier.None, "E", "字母 A–Z"),
        new(VirtualKeyboardKey.F, KeyboardModifier.None, "F", "字母 A–Z"),
        new(VirtualKeyboardKey.G, KeyboardModifier.None, "G", "字母 A–Z"),
        new(VirtualKeyboardKey.H, KeyboardModifier.None, "H", "字母 A–Z"),
        new(VirtualKeyboardKey.I, KeyboardModifier.None, "I", "字母 A–Z"),
        new(VirtualKeyboardKey.J, KeyboardModifier.None, "J", "字母 A–Z"),
        new(VirtualKeyboardKey.K, KeyboardModifier.None, "K", "字母 A–Z"),
        new(VirtualKeyboardKey.L, KeyboardModifier.None, "L", "字母 A–Z"),
        new(VirtualKeyboardKey.M, KeyboardModifier.None, "M", "字母 A–Z"),
        new(VirtualKeyboardKey.N, KeyboardModifier.None, "N", "字母 A–Z"),
        new(VirtualKeyboardKey.O, KeyboardModifier.None, "O", "字母 A–Z"),
        new(VirtualKeyboardKey.P, KeyboardModifier.None, "P", "字母 A–Z"),
        new(VirtualKeyboardKey.Q, KeyboardModifier.None, "Q", "字母 A–Z"),
        new(VirtualKeyboardKey.R, KeyboardModifier.None, "R", "字母 A–Z"),
        new(VirtualKeyboardKey.S, KeyboardModifier.None, "S", "字母 A–Z"),
        new(VirtualKeyboardKey.T, KeyboardModifier.None, "T", "字母 A–Z"),
        new(VirtualKeyboardKey.U, KeyboardModifier.None, "U", "字母 A–Z"),
        new(VirtualKeyboardKey.V, KeyboardModifier.None, "V", "字母 A–Z"),
        new(VirtualKeyboardKey.W, KeyboardModifier.None, "W", "字母 A–Z"),
        new(VirtualKeyboardKey.X, KeyboardModifier.None, "X", "字母 A–Z"),
        new(VirtualKeyboardKey.Y, KeyboardModifier.None, "Y", "字母 A–Z"),
        new(VirtualKeyboardKey.Z, KeyboardModifier.None, "Z", "字母 A–Z"),

        // 4) Punctuation/symbols. Shifted symbols are separate targets, not merged labels.
        new(VirtualKeyboardKey.Backtick, KeyboardModifier.None, "`", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Minus, KeyboardModifier.None, "-", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Equals, KeyboardModifier.None, "=", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.LeftBracket, KeyboardModifier.None, "[", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.RightBracket, KeyboardModifier.None, "]", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Backslash, KeyboardModifier.None, "\\", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Semicolon, KeyboardModifier.None, ";", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Quote, KeyboardModifier.None, "'", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Comma, KeyboardModifier.None, ",", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Period, KeyboardModifier.None, ".", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Slash, KeyboardModifier.None, "/", "标点符号（无需 Shift）"),
        new(VirtualKeyboardKey.Backtick, KeyboardModifier.Shift, "~", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D1, KeyboardModifier.Shift, "!", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D2, KeyboardModifier.Shift, "@", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D3, KeyboardModifier.Shift, "#", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D4, KeyboardModifier.Shift, "$", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D5, KeyboardModifier.Shift, "%", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D6, KeyboardModifier.Shift, "^", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D7, KeyboardModifier.Shift, "&", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D8, KeyboardModifier.Shift, "*", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D9, KeyboardModifier.Shift, "(", "标点符号（Shift）"),
        new(VirtualKeyboardKey.D0, KeyboardModifier.Shift, ")", "标点符号（Shift）"),
        new(VirtualKeyboardKey.Minus, KeyboardModifier.Shift, "_", "标点符号（Shift）"),
        new(VirtualKeyboardKey.Equals, KeyboardModifier.Shift, "+", "标点符号（Shift）"),
        new(VirtualKeyboardKey.LeftBracket, KeyboardModifier.Shift, "{", "标点符号（Shift）"),
        new(VirtualKeyboardKey.RightBracket, KeyboardModifier.Shift, "}", "标点符号（Shift）"),
        new(VirtualKeyboardKey.Backslash, KeyboardModifier.Shift, "|", "标点符号（Shift）"),
        new(VirtualKeyboardKey.Semicolon, KeyboardModifier.Shift, ":", "标点符号（Shift）"),
        new(VirtualKeyboardKey.Quote, KeyboardModifier.Shift, "\"", "标点符号（Shift）"),
        new(VirtualKeyboardKey.Comma, KeyboardModifier.Shift, "<", "标点符号（Shift）"),
        new(VirtualKeyboardKey.Period, KeyboardModifier.Shift, ">", "标点符号（Shift）"),
        new(VirtualKeyboardKey.Slash, KeyboardModifier.Shift, "?", "标点符号（Shift）"),

        // 5) Numpad. Num Lock stays with the keypad it controls.
        new(VirtualKeyboardKey.NumLock, KeyboardModifier.None, "Num Lock", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad0, KeyboardModifier.None, "小键盘 0", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad1, KeyboardModifier.None, "小键盘 1", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad2, KeyboardModifier.None, "小键盘 2", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad3, KeyboardModifier.None, "小键盘 3", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad4, KeyboardModifier.None, "小键盘 4", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad5, KeyboardModifier.None, "小键盘 5", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad6, KeyboardModifier.None, "小键盘 6", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad7, KeyboardModifier.None, "小键盘 7", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad8, KeyboardModifier.None, "小键盘 8", "数字小键盘"),
        new(VirtualKeyboardKey.Numpad9, KeyboardModifier.None, "小键盘 9", "数字小键盘"),
        new(VirtualKeyboardKey.NumpadDecimal, KeyboardModifier.None, "小键盘 .", "数字小键盘"),
        new(VirtualKeyboardKey.NumpadDivide, KeyboardModifier.None, "小键盘 /", "数字小键盘"),
        new(VirtualKeyboardKey.NumpadMultiply, KeyboardModifier.None, "小键盘 *", "数字小键盘"),
        new(VirtualKeyboardKey.NumpadSubtract, KeyboardModifier.None, "小键盘 -", "数字小键盘"),
        new(VirtualKeyboardKey.NumpadAdd, KeyboardModifier.None, "小键盘 +", "数字小键盘"),
        new(VirtualKeyboardKey.NumpadEnter, KeyboardModifier.None, "小键盘 Enter", "数字小键盘"),

        // 6) Remaining function/navigation/modifier keys.
        new(VirtualKeyboardKey.Escape, KeyboardModifier.None, "Esc", "功能按键"),
        new(VirtualKeyboardKey.Backspace, KeyboardModifier.None, "Backspace", "功能按键"),
        new(VirtualKeyboardKey.Tab, KeyboardModifier.None, "Tab", "功能按键"),
        new(VirtualKeyboardKey.Enter, KeyboardModifier.None, "Enter", "功能按键"),
        new(VirtualKeyboardKey.Space, KeyboardModifier.None, "Space", "功能按键"),
        new(VirtualKeyboardKey.CapsLock, KeyboardModifier.None, "Caps Lock", "功能按键"),
        new(VirtualKeyboardKey.LeftShift, KeyboardModifier.None, "左 Shift", "功能按键"),
        new(VirtualKeyboardKey.RightShift, KeyboardModifier.None, "右 Shift", "功能按键"),
        new(VirtualKeyboardKey.LeftControl, KeyboardModifier.None, "左 Ctrl", "功能按键"),
        new(VirtualKeyboardKey.RightControl, KeyboardModifier.None, "右 Ctrl", "功能按键"),
        new(VirtualKeyboardKey.LeftAlt, KeyboardModifier.None, "左 Alt", "功能按键"),
        new(VirtualKeyboardKey.RightAlt, KeyboardModifier.None, "右 Alt", "功能按键"),
        new(VirtualKeyboardKey.LeftWindows, KeyboardModifier.None, "左 Win", "功能按键"),
        new(VirtualKeyboardKey.RightWindows, KeyboardModifier.None, "右 Win", "功能按键"),
        new(VirtualKeyboardKey.Application, KeyboardModifier.None, "菜单键", "功能按键"),
        new(VirtualKeyboardKey.Insert, KeyboardModifier.None, "Insert", "功能按键"),
        new(VirtualKeyboardKey.Delete, KeyboardModifier.None, "Delete", "功能按键"),
        new(VirtualKeyboardKey.Home, KeyboardModifier.None, "Home", "功能按键"),
        new(VirtualKeyboardKey.End, KeyboardModifier.None, "End", "功能按键"),
        new(VirtualKeyboardKey.PageUp, KeyboardModifier.None, "Page Up", "功能按键"),
        new(VirtualKeyboardKey.PageDown, KeyboardModifier.None, "Page Down", "功能按键"),
        new(VirtualKeyboardKey.ArrowUp, KeyboardModifier.None, "↑", "功能按键"),
        new(VirtualKeyboardKey.ArrowDown, KeyboardModifier.None, "↓", "功能按键"),
        new(VirtualKeyboardKey.ArrowLeft, KeyboardModifier.None, "←", "功能按键"),
        new(VirtualKeyboardKey.ArrowRight, KeyboardModifier.None, "→", "功能按键"),
        new(VirtualKeyboardKey.ScrollLock, KeyboardModifier.None, "Scroll Lock", "功能按键")
    ];

    private static string GetKeyboardPaletteDisplay(KeyboardPaletteDefinition item) =>
        item.Modifiers == KeyboardModifier.None ? GetKeyboardKeyName(item.Key) : item.Display;

    private static string GetKeyboardPaletteSection(KeyboardPaletteDefinition item) =>
        item.Section switch
        {
            "数字 1–0" => L("Loc.B3.Mapping.KeyboardGroup.Numbers", item.Section),
            "字母 A–Z" => L("Loc.B3.Mapping.KeyboardGroup.Letters", item.Section),
            "标点符号（无需 Shift）" => L("Loc.B3.Mapping.KeyboardGroup.PunctuationNoShift", item.Section),
            "标点符号（Shift）" => L("Loc.B3.Mapping.KeyboardGroup.PunctuationShift", item.Section),
            "数字小键盘" => L("Loc.B3.Mapping.KeyboardGroup.Numpad", item.Section),
            "功能按键" => L("Loc.B3.Mapping.KeyboardGroup.Function", item.Section),
            _ => item.Section
        };

    private static string GetKeyboardTargetName(VirtualKeyboardKey key, KeyboardModifier modifiers)
    {
        KeyboardPaletteDefinition? item = KeyboardPaletteOrder.FirstOrDefault(item =>
            item.Key == key && item.Modifiers == modifiers);
        if (item is not null)
        {
            return GetKeyboardPaletteDisplay(item);
        }

        return modifiers == KeyboardModifier.None
            ? GetKeyboardKeyName(key)
            : $"Shift + {GetKeyboardKeyName(key)}";
    }

    public static string GetKeyboardKeyName(VirtualKeyboardKey key) => key switch
    {
        VirtualKeyboardKey.Escape => "Esc",
        VirtualKeyboardKey.Backspace => "Backspace",
        VirtualKeyboardKey.Tab => "Tab",
        VirtualKeyboardKey.Enter => "Enter",
        VirtualKeyboardKey.Space => "Space",
        VirtualKeyboardKey.CapsLock => "Caps Lock",
        VirtualKeyboardKey.LeftShift => L("Loc.B3.Mapping.KeyboardName.LeftShift", "左 Shift"),
        VirtualKeyboardKey.RightShift => L("Loc.B3.Mapping.KeyboardName.RightShift", "右 Shift"),
        VirtualKeyboardKey.LeftControl => L("Loc.B3.Mapping.KeyboardName.LeftControl", "左 Ctrl"),
        VirtualKeyboardKey.RightControl => L("Loc.B3.Mapping.KeyboardName.RightControl", "右 Ctrl"),
        VirtualKeyboardKey.LeftAlt => L("Loc.B3.Mapping.KeyboardName.LeftAlt", "左 Alt"),
        VirtualKeyboardKey.RightAlt => L("Loc.B3.Mapping.KeyboardName.RightAlt", "右 Alt"),
        VirtualKeyboardKey.LeftWindows => L("Loc.B3.Mapping.KeyboardName.LeftWindows", "左 Win"),
        VirtualKeyboardKey.RightWindows => L("Loc.B3.Mapping.KeyboardName.RightWindows", "右 Win"),
        VirtualKeyboardKey.Application => L("Loc.B3.Mapping.KeyboardName.Application", "菜单键"),
        VirtualKeyboardKey.Insert => "Insert",
        VirtualKeyboardKey.Delete => "Delete",
        VirtualKeyboardKey.Home => "Home",
        VirtualKeyboardKey.End => "End",
        VirtualKeyboardKey.PageUp => "Page Up",
        VirtualKeyboardKey.PageDown => "Page Down",
        VirtualKeyboardKey.ArrowUp => "↑",
        VirtualKeyboardKey.ArrowLeft => "←",
        VirtualKeyboardKey.ArrowDown => "↓",
        VirtualKeyboardKey.ArrowRight => "→",
        VirtualKeyboardKey.Backtick => "`",
        VirtualKeyboardKey.Minus => "-",
        VirtualKeyboardKey.Equals => "=",
        VirtualKeyboardKey.LeftBracket => "[",
        VirtualKeyboardKey.RightBracket => "]",
        VirtualKeyboardKey.Backslash => "\\",
        VirtualKeyboardKey.Semicolon => ";",
        VirtualKeyboardKey.Quote => "'",
        VirtualKeyboardKey.Comma => ",",
        VirtualKeyboardKey.Period => ".",
        VirtualKeyboardKey.Slash => "/",
        VirtualKeyboardKey.NumLock => "Num Lock",
        VirtualKeyboardKey.ScrollLock => "Scroll Lock",
        VirtualKeyboardKey.NumpadDivide => L("Loc.B3.Mapping.KeyboardName.NumpadDivide", "小键盘 /"),
        VirtualKeyboardKey.NumpadMultiply => L("Loc.B3.Mapping.KeyboardName.NumpadMultiply", "小键盘 *"),
        VirtualKeyboardKey.NumpadSubtract => L("Loc.B3.Mapping.KeyboardName.NumpadSubtract", "小键盘 -"),
        VirtualKeyboardKey.NumpadAdd => L("Loc.B3.Mapping.KeyboardName.NumpadAdd", "小键盘 +"),
        VirtualKeyboardKey.NumpadEnter => L("Loc.B3.Mapping.KeyboardName.NumpadEnter", "小键盘 Enter"),
        VirtualKeyboardKey.NumpadDecimal => L("Loc.B3.Mapping.KeyboardName.NumpadDecimal", "小键盘 ."),
        VirtualKeyboardKey.Numpad0 => L("Loc.B3.Mapping.KeyboardName.Numpad0", "小键盘 0"),
        VirtualKeyboardKey.Numpad1 => L("Loc.B3.Mapping.KeyboardName.Numpad1", "小键盘 1"),
        VirtualKeyboardKey.Numpad2 => L("Loc.B3.Mapping.KeyboardName.Numpad2", "小键盘 2"),
        VirtualKeyboardKey.Numpad3 => L("Loc.B3.Mapping.KeyboardName.Numpad3", "小键盘 3"),
        VirtualKeyboardKey.Numpad4 => L("Loc.B3.Mapping.KeyboardName.Numpad4", "小键盘 4"),
        VirtualKeyboardKey.Numpad5 => L("Loc.B3.Mapping.KeyboardName.Numpad5", "小键盘 5"),
        VirtualKeyboardKey.Numpad6 => L("Loc.B3.Mapping.KeyboardName.Numpad6", "小键盘 6"),
        VirtualKeyboardKey.Numpad7 => L("Loc.B3.Mapping.KeyboardName.Numpad7", "小键盘 7"),
        VirtualKeyboardKey.Numpad8 => L("Loc.B3.Mapping.KeyboardName.Numpad8", "小键盘 8"),
        VirtualKeyboardKey.Numpad9 => L("Loc.B3.Mapping.KeyboardName.Numpad9", "小键盘 9"),
        VirtualKeyboardKey.D0 => "0", VirtualKeyboardKey.D1 => "1", VirtualKeyboardKey.D2 => "2",
        VirtualKeyboardKey.D3 => "3", VirtualKeyboardKey.D4 => "4", VirtualKeyboardKey.D5 => "5",
        VirtualKeyboardKey.D6 => "6", VirtualKeyboardKey.D7 => "7", VirtualKeyboardKey.D8 => "8", VirtualKeyboardKey.D9 => "9",
        _ => key.ToString()
    };

    public static string GetSourceName(D10InputSource source) => source switch
    {
        D10InputSource.DpadUp => L("Loc.B3.Mapping.Source.DpadUp", "方向键 ↑"),
        D10InputSource.DpadDown => L("Loc.B3.Mapping.Source.DpadDown", "方向键 ↓"),
        D10InputSource.DpadLeft => L("Loc.B3.Mapping.Source.DpadLeft", "方向键 ←"),
        D10InputSource.DpadRight => L("Loc.B3.Mapping.Source.DpadRight", "方向键 →"),
        D10InputSource.Start => "Menu / Start",
        D10InputSource.Back => "View / Back",
        D10InputSource.LeftThumb => L("Loc.B3.Mapping.Source.LeftThumb", "左摇杆按下 LS"),
        D10InputSource.RightThumb => L("Loc.B3.Mapping.Source.RightThumb", "右摇杆按下 RS"),
        D10InputSource.LeftShoulder => "LB",
        D10InputSource.RightShoulder => "RB",
        D10InputSource.A => "A",
        D10InputSource.B => "B",
        D10InputSource.X => "X",
        D10InputSource.Y => "Y",
        D10InputSource.M1 => L("Loc.B3.Mapping.Source.M1", "M1 背键"),
        D10InputSource.M2 => L("Loc.B3.Mapping.Source.M2", "M2 背键"),
        _ => source.ToString()
    };

    private static string GetButtonPaletteDisplay(VirtualGamepadButton button) => button switch
    {
        VirtualGamepadButton.A => "A",
        VirtualGamepadButton.B => "B",
        VirtualGamepadButton.X => "X",
        VirtualGamepadButton.Y => "Y",
        VirtualGamepadButton.DpadUp => L("Loc.B3.Mapping.ButtonPalette.DpadUp", "方向键 ↑"),
        VirtualGamepadButton.DpadLeft => L("Loc.B3.Mapping.ButtonPalette.DpadLeft", "方向键 ←"),
        VirtualGamepadButton.DpadDown => L("Loc.B3.Mapping.ButtonPalette.DpadDown", "方向键 ↓"),
        VirtualGamepadButton.DpadRight => L("Loc.B3.Mapping.ButtonPalette.DpadRight", "方向键 →"),
        VirtualGamepadButton.LeftShoulder => "LB",
        VirtualGamepadButton.RightShoulder => "RB",
        VirtualGamepadButton.LeftThumb => L("Loc.B3.Mapping.ButtonPalette.LeftThumb", "LS 按键"),
        VirtualGamepadButton.RightThumb => L("Loc.B3.Mapping.ButtonPalette.RightThumb", "RS 按键"),
        VirtualGamepadButton.Back => "VIEW / BACK",
        VirtualGamepadButton.Start => "MENU / START",
        _ => GetVirtualButtonName(button)
    };

    private static string GetTriggerTargetName(VirtualGamepadTrigger trigger) => trigger switch
    {
        VirtualGamepadTrigger.LeftTrigger => L("Loc.B3.Mapping.Trigger.Left", "LT 微动扳机"),
        VirtualGamepadTrigger.RightTrigger => L("Loc.B3.Mapping.Trigger.Right", "RT 微动扳机"),
        _ => L("Loc.B3.Mapping.Target.Unassigned", "未分配")
    };

    private static string GetSourceDiagramName(D10InputSource source) => source switch
    {
        D10InputSource.LeftThumb => L("Loc.B3.Mapping.ButtonPalette.LeftThumb", "LS 按键"),
        D10InputSource.RightThumb => L("Loc.B3.Mapping.ButtonPalette.RightThumb", "RS 按键"),
        _ => GetSourceName(source)
    };

    public static string GetMacroPlaybackDisplay(MacroPlaybackMode mode) => mode switch
    {
        MacroPlaybackMode.OnceOnPress => L("Loc.B3.Mapping.Playback.Once", "单次执行"),
        MacroPlaybackMode.WhileHeld => L("Loc.B3.Mapping.Playback.WhileHeld", "按住循环"),
        MacroPlaybackMode.ToggleLoop => L("Loc.B3.Mapping.Playback.Toggle", "开关循环"),
        MacroPlaybackMode.Segmented => L("Loc.B3.Mapping.Playback.Segmented", "分段触发"),
        MacroPlaybackMode.ToggleHold => L("Loc.B3.Mapping.Playback.ToggleHold", "开关保持"),
        _ => mode.ToString()
    };

    public static string GetMacroStepKindDisplay(MacroStepKind kind) => kind switch
    {
        MacroStepKind.Press => L("Loc.B3.Mapping.Step.Press", "按下"),
        MacroStepKind.Delay => L("Loc.B3.Mapping.Step.Delay", "等待"),
        MacroStepKind.Release => L("Loc.B3.Mapping.Step.Release", "释放"),
        MacroStepKind.Pulse => L("Loc.B3.Mapping.Step.Pulse", "点击"),
        _ => kind.ToString()
    };

    public static string GetMouseActionDisplay(VirtualMouseAction action) => GetMouseTargetName(action);

    public static string GetKeyboardKeyDisplay(VirtualKeyboardKey key, KeyboardModifier modifiers) =>
        GetKeyboardTargetName(key, modifiers);

    public static string GetVirtualButtonName(VirtualGamepadButton button) => button switch
    {
        VirtualGamepadButton.DpadUp => L("Loc.B3.Mapping.VirtualButton.DpadUp", "方向键 ↑"),
        VirtualGamepadButton.DpadDown => L("Loc.B3.Mapping.VirtualButton.DpadDown", "方向键 ↓"),
        VirtualGamepadButton.DpadLeft => L("Loc.B3.Mapping.VirtualButton.DpadLeft", "方向键 ←"),
        VirtualGamepadButton.DpadRight => L("Loc.B3.Mapping.VirtualButton.DpadRight", "方向键 →"),
        VirtualGamepadButton.Start => "Menu / Start",
        VirtualGamepadButton.Back => "View / Back",
        VirtualGamepadButton.LeftThumb => L("Loc.B3.Mapping.VirtualButton.LeftThumb", "左摇杆按下 LS"),
        VirtualGamepadButton.RightThumb => L("Loc.B3.Mapping.VirtualButton.RightThumb", "右摇杆按下 RS"),
        VirtualGamepadButton.LeftShoulder => "LB",
        VirtualGamepadButton.RightShoulder => "RB",
        VirtualGamepadButton.A => "A",
        VirtualGamepadButton.B => "B",
        VirtualGamepadButton.X => "X",
        VirtualGamepadButton.Y => "Y",
        _ => button.ToString()
    };

    public void RefreshLocalizedText()
    {
        // Presentation-only refresh. Stable IDs, selection, dirty/version, macro/profile payloads and
        // collection identities must remain untouched. In particular, do not call RefreshBindingTargets().
        foreach (NamedOption<MacroPlaybackMode> option in PlaybackModeOptions)
        {
            option.RefreshDisplay(GetMacroPlaybackDisplay(option.Value));
        }
        foreach (NamedOption<MacroStepKind> option in StepKindOptions)
        {
            option.RefreshDisplay(GetMacroStepKindDisplay(option.Value));
        }
        foreach (NamedOption<VirtualGamepadButton> option in VirtualButtonOptions)
        {
            option.RefreshDisplay(GetVirtualButtonName(option.Value));
        }

        foreach (ButtonBindingRowViewModel row in Bindings)
        {
            row.RefreshLocalizedPresentation(GetSourceName(row.Source));
        }
        foreach (AnalogBindingRowViewModel row in AnalogBindings)
        {
            row.RefreshLocalizedPresentation(GetAnalogSourceName(row.Source));
        }
        foreach (MacroEditorViewModel macro in Macros)
        {
            macro.RefreshLocalizedText();
        }

        foreach (BindingTargetOption option in BindingTargetOptions
                     .Concat(ButtonPaletteOptions)
                     .Concat(AnalogButtonPaletteOptions)
                     .Concat(KeyboardPaletteOptions)
                     .Concat(MousePaletteOptions)
                     .Concat(AnalogMousePaletteOptions)
                     .Concat(AnalogGamepadAxisPaletteOptions)
                     .Concat(AnalogMouseAxisPaletteOptions)
                     .Concat(MacroPaletteOptions)
                     .Distinct())
        {
            RefreshTargetOptionPresentation(option);
        }

        StickDirectionOption.RefreshPresentation(L("Loc.StickDirections.Action", "四方向映射"), L("Loc.StickDirections.Group", "摇杆方向"));
        KeyboardPaletteView.Refresh();
        MousePaletteView.Refresh();
        AnalogMousePaletteView.Refresh();
        RefreshPaletteBoundSources();
        OnPropertyChanged(nameof(SaveButtonText));
        OnPropertyChanged(nameof(MappingSummary));
        OnPropertyChanged(nameof(StatusText));
        RaiseBindingReferenceProperties();
    }

    private void RefreshTargetOptionPresentation(BindingTargetOption option)
    {
        string display = option.Display;
        string group = option.Group;
        if (option.Id == "pass")
        {
            display = L("Loc.B3.Mapping.Target.KeepDefault", "保持默认");
            group = L("Loc.B3.Mapping.Group.Basic", "基础");
        }
        else if (option.Id == "none")
        {
            display = L("Loc.B3.Mapping.Target.DisabledNoOutput", "禁用 / 不生成软件输出");
            group = L("Loc.B3.Mapping.Group.Basic", "基础");
        }
        else if (option.Id.StartsWith("btn:", StringComparison.Ordinal) &&
                 Enum.TryParse(option.Id[4..], out VirtualGamepadButton button))
        {
            display = ButtonPaletteOptions.Contains(option) || AnalogButtonPaletteOptions.Contains(option)
                ? GetButtonPaletteDisplay(button)
                : GetVirtualButtonName(button);
            group = L("Loc.B3.Mapping.Group.GamepadButtons", "手柄按键");
        }
        else if (TryParseTriggerTargetId(option.Id, out VirtualGamepadTrigger trigger))
        {
            display = GetTriggerTargetName(trigger);
            group = L("Loc.B3.Mapping.Group.GamepadButtons", "手柄按键");
        }
        else if (TryParseKeyboardTargetId(option.Id, out VirtualKeyboardKey key, out KeyboardModifier modifiers))
        {
            KeyboardPaletteDefinition? item = KeyboardPaletteOrder.FirstOrDefault(candidate => candidate.Key == key && candidate.Modifiers == modifiers);
            display = item is null ? GetKeyboardTargetName(key, modifiers) : GetKeyboardPaletteDisplay(item);
            group = item is null ? group : GetKeyboardPaletteSection(item);
        }
        else if (TryParseMouseTargetId(option.Id, out VirtualMouseAction mouseAction))
        {
            MousePaletteDefinition? item = MousePaletteOrder.FirstOrDefault(candidate => candidate.Action == mouseAction);
            display = item is null ? GetMouseTargetName(mouseAction) : GetMousePaletteDisplay(item);
            group = item is null ? group : GetMousePaletteSection(item);
        }
        else if (TryParseGamepadAxisTargetId(option.Id, out AnalogGamepadTarget gamepadAxis))
        {
            display = GetGamepadAxisTargetName(gamepadAxis);
            group = L("Loc.B3.Mapping.Group.GamepadAxes", "手柄模拟轴");
        }
        else if (TryParseMouseAxisTargetId(option.Id, out AnalogMouseAxisAction mouseAxis))
        {
            display = GetMouseAxisTargetName(mouseAxis);
            group = L("Loc.B3.Mapping.Group.MouseAxes", "鼠标模拟轴");
        }
        else if (option.Id.StartsWith("macro:", StringComparison.Ordinal) &&
                 Guid.TryParseExact(option.Id[6..], "N", out Guid macroId))
        {
            MacroEditorViewModel? macro = Macros.FirstOrDefault(item => item.Id == macroId);
            string name = string.IsNullOrWhiteSpace(macro?.Name) ? L("Loc.B3.Mapping.Macro.Untitled", "未命名") : macro.Name.Trim();
            display = LF("Loc.B3.Mapping.Macro.PaletteItem", $"宏 · {name}");
            group = L("Loc.B3.Mapping.Group.Macro", "宏");
        }

        option.RefreshPresentation(display, group);
    }

    private static string L(string key, string fallback) => LocalizationService.GetText(key, fallback);
    private static string LF(string key, FormattableString fallback) => LocalizationService.FormatText(key, fallback);
    private static string Detail(string? raw) => LocalizationService.UserFacingDetail(raw, "Loc.B4.RawDetail.Generic", "详细信息请查看诊断或日志中的原始记录。");
}
