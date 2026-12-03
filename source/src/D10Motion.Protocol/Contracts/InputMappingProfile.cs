// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public enum D10InputSource
{
    DpadUp,
    DpadDown,
    DpadLeft,
    DpadRight,
    Start,
    Back,
    LeftThumb,
    RightThumb,
    LeftShoulder,
    RightShoulder,
    A,
    B,
    X,
    Y,
    M1,
    M2
}

public enum VirtualGamepadButton
{
    DpadUp,
    DpadDown,
    DpadLeft,
    DpadRight,
    Start,
    Back,
    LeftThumb,
    RightThumb,
    LeftShoulder,
    RightShoulder,
    A,
    B,
    X,
    Y
}

public enum VirtualKeyboardKey
{
    None = 0x00,
    Backspace = 0x08,
    Tab = 0x09,
    Enter = 0x0D,
    LeftShift = 0xA0,
    RightShift = 0xA1,
    LeftControl = 0xA2,
    RightControl = 0xA3,
    LeftAlt = 0xA4,
    RightAlt = 0xA5,
    CapsLock = 0x14,
    Escape = 0x1B,
    Space = 0x20,
    PageUp = 0x21,
    PageDown = 0x22,
    End = 0x23,
    Home = 0x24,
    ArrowLeft = 0x25,
    ArrowUp = 0x26,
    ArrowRight = 0x27,
    ArrowDown = 0x28,
    Insert = 0x2D,
    Delete = 0x2E,
    D0 = 0x30,
    D1 = 0x31,
    D2 = 0x32,
    D3 = 0x33,
    D4 = 0x34,
    D5 = 0x35,
    D6 = 0x36,
    D7 = 0x37,
    D8 = 0x38,
    D9 = 0x39,
    A = 0x41,
    B = 0x42,
    C = 0x43,
    D = 0x44,
    E = 0x45,
    F = 0x46,
    G = 0x47,
    H = 0x48,
    I = 0x49,
    J = 0x4A,
    K = 0x4B,
    L = 0x4C,
    M = 0x4D,
    N = 0x4E,
    O = 0x4F,
    P = 0x50,
    Q = 0x51,
    R = 0x52,
    S = 0x53,
    T = 0x54,
    U = 0x55,
    V = 0x56,
    W = 0x57,
    X = 0x58,
    Y = 0x59,
    Z = 0x5A,
    LeftWindows = 0x5B,
    RightWindows = 0x5C,
    Application = 0x5D,
    Numpad0 = 0x60,
    Numpad1 = 0x61,
    Numpad2 = 0x62,
    Numpad3 = 0x63,
    Numpad4 = 0x64,
    Numpad5 = 0x65,
    Numpad6 = 0x66,
    Numpad7 = 0x67,
    Numpad8 = 0x68,
    Numpad9 = 0x69,
    NumpadMultiply = 0x6A,
    NumpadAdd = 0x6B,
    NumpadSubtract = 0x6D,
    NumpadDecimal = 0x6E,
    NumpadDivide = 0x6F,
    F1 = 0x70,
    F2 = 0x71,
    F3 = 0x72,
    F4 = 0x73,
    F5 = 0x74,
    F6 = 0x75,
    F7 = 0x76,
    F8 = 0x77,
    F9 = 0x78,
    F10 = 0x79,
    F11 = 0x7A,
    F12 = 0x7B,
    NumLock = 0x90,
    ScrollLock = 0x91,
    Semicolon = 0xBA,
    Equals = 0xBB,
    Comma = 0xBC,
    Minus = 0xBD,
    Period = 0xBE,
    Slash = 0xBF,
    Backtick = 0xC0,
    LeftBracket = 0xDB,
    Backslash = 0xDC,
    RightBracket = 0xDD,
    Quote = 0xDE,

    // VK_RETURN + extended scan-code flag. Kept as a stable custom enum value.
    NumpadEnter = 0x1000D
}

[Flags]
public enum KeyboardModifier
{
    None = 0,
    Shift = 1
}

public enum InputBindingKind
{
    PassThrough = 0,
    VirtualButton = 1,
    Macro = 2,
    Disabled = 3,
    Keyboard = 4,
    Mouse = 5,
    VirtualTrigger = 6
}

public enum VirtualGamepadTrigger
{
    None = 0,
    LeftTrigger,
    RightTrigger
}

public enum VirtualMouseAction
{
    None = 0,
    LeftButton,
    RightButton,
    MiddleButton,
    Back,
    Forward,
    WheelUp,
    WheelDown,
    WheelLeft,
    WheelRight,
    MediaPlayPause,
    MediaPrevious,
    MediaNext,
    MediaStop,
    VolumeUp,
    VolumeDown,
    VolumeMute
}

public enum AnalogInputSource
{
    LeftStick,
    RightStick,
    LeftTrigger,
    RightTrigger
}

public enum AnalogBindingKind
{
    NativeAxis = 0,
    MouseAction = 1,
    VirtualButton = 2,
    Keyboard = 3,
    Macro = 4,
    MouseAxis = 5,
    GamepadAxis = 6,
    Disabled = 7,
    StickDirections = 8
}

public enum AnalogGamepadTarget
{
    None = 0,
    LeftStick,
    RightStick,
    LeftTrigger,
    RightTrigger
}

public enum AnalogMouseAxisAction
{
    None = 0,
    MouseControl,
    VerticalScroll,
    HorizontalScroll,
    FourWayScroll
}

public sealed class AnalogBindingDefinition
{
    public AnalogInputSource Source { get; set; }
    public AnalogBindingKind Kind { get; set; } = AnalogBindingKind.NativeAxis;
    public VirtualGamepadButton TargetButton { get; set; }
    public VirtualKeyboardKey TargetKey { get; set; } = VirtualKeyboardKey.None;
    public KeyboardModifier TargetModifiers { get; set; } = KeyboardModifier.None;
    public VirtualMouseAction TargetMouseAction { get; set; } = VirtualMouseAction.None;
    public Guid? MacroId { get; set; }
    public AnalogMouseAxisAction TargetMouseAxis { get; set; } = AnalogMouseAxisAction.None;
    public AnalogGamepadTarget TargetGamepadAxis { get; set; } = AnalogGamepadTarget.None;
    // MouseControl sensitivity uses the CurveGUI scale: 100% == the previous 150%.
    public int SensitivityPercent { get; set; } = 135;
    public int ScrollSensitivityPercent { get; set; } = 100;
    // D10 firmware already provides a stable center. Software center lock is opt-in.
    public double DeadzonePercent { get; set; } = 0.0;

    // MouseControl three-stage radial response. These values are intentionally stored per stick
    // binding so left/right MouseControl can be tuned independently. The 2% establishment ramp
    // remains an internal algorithm constant and is not exposed in the profile.
    public int LowSpeedEndPercent { get; set; } = 40;
    public int LowSpeedGainPercent { get; set; } = 90;
    public double MiddleGainPercent { get; set; } = 122.2936452316488;
    public int HighSpeedStartPercent { get; set; } = 80;
    public double HighSpeedGainStepPerPercent { get; set; } = 0.030;

    public bool InvertX { get; set; }
    public bool InvertY { get; set; }

    public StickTuning GamepadStickTuning { get; set; } = new();
    public TriggerTuning GamepadTriggerTuning { get; set; } = new();
    public StickDirectionMapping StickDirectionMapping { get; set; } = new();

    public AnalogBindingDefinition Clone() => new()
    {
        Source = Source,
        Kind = Kind,
        TargetButton = TargetButton,
        TargetKey = TargetKey,
        TargetModifiers = TargetModifiers,
        TargetMouseAction = TargetMouseAction,
        MacroId = MacroId,
        TargetMouseAxis = TargetMouseAxis,
        TargetGamepadAxis = TargetGamepadAxis,
        SensitivityPercent = SensitivityPercent,
        ScrollSensitivityPercent = ScrollSensitivityPercent,
        DeadzonePercent = DeadzonePercent,
        LowSpeedEndPercent = LowSpeedEndPercent,
        LowSpeedGainPercent = LowSpeedGainPercent,
        MiddleGainPercent = MiddleGainPercent,
        HighSpeedStartPercent = HighSpeedStartPercent,
        HighSpeedGainStepPerPercent = HighSpeedGainStepPerPercent,
        InvertX = InvertX,
        InvertY = InvertY,
        GamepadStickTuning = GamepadStickTuning,
        GamepadTriggerTuning = GamepadTriggerTuning,
        StickDirectionMapping = StickDirectionMapping
    };
}

public enum MacroPlaybackMode
{
    OnceOnPress,
    WhileHeld,
    ToggleLoop,
    Segmented,
    ToggleHold
}

public enum MacroStepKind
{
    Press,
    Release,
    Delay,
    Pulse
}

public enum MacroStepTargetKind
{
    GamepadButton,
    GamepadTrigger,
    KeyboardKey,
    MouseAction
}

public enum MacroPhase
{
    Main,
    Press,
    Hold,
    Release
}

public sealed class InputBindingDefinition
{
    public D10InputSource Source { get; set; }
    public InputBindingKind Kind { get; set; }
    public VirtualGamepadButton TargetButton { get; set; }
    public VirtualKeyboardKey TargetKey { get; set; } = VirtualKeyboardKey.None;
    public KeyboardModifier TargetModifiers { get; set; } = KeyboardModifier.None;
    public VirtualMouseAction TargetMouseAction { get; set; } = VirtualMouseAction.None;
    public VirtualGamepadTrigger TargetTrigger { get; set; } = VirtualGamepadTrigger.None;
    public Guid? MacroId { get; set; }

    // Schema 14: digital wheel mappings own their repeat behavior per physical source.
    // One press always emits one pulse; optional repeat exists only while the source remains held.
    public int WheelStepCount { get; set; } = 1;
    public bool WheelRepeatWhileHeld { get; set; }
    public int WheelRepeatIntervalMilliseconds { get; set; } = 50;

    public InputBindingDefinition Clone() => new()
    {
        Source = Source,
        Kind = Kind,
        TargetButton = TargetButton,
        TargetKey = TargetKey,
        TargetModifiers = TargetModifiers,
        TargetMouseAction = TargetMouseAction,
        TargetTrigger = TargetTrigger,
        MacroId = MacroId,
        WheelStepCount = WheelStepCount,
        WheelRepeatWhileHeld = WheelRepeatWhileHeld,
        WheelRepeatIntervalMilliseconds = WheelRepeatIntervalMilliseconds
    };
}

public sealed class MacroStepDefinition
{
    public MacroStepKind Kind { get; set; }
    public MacroStepTargetKind TargetKind { get; set; } = MacroStepTargetKind.GamepadButton;
    public MacroPhase Phase { get; set; } = MacroPhase.Main;
    public VirtualGamepadButton Button { get; set; }
    public VirtualGamepadTrigger Trigger { get; set; } = VirtualGamepadTrigger.None;
    public VirtualKeyboardKey Key { get; set; } = VirtualKeyboardKey.None;
    public KeyboardModifier Modifiers { get; set; } = KeyboardModifier.None;
    public VirtualMouseAction MouseAction { get; set; } = VirtualMouseAction.None;
    public int DelayMilliseconds { get; set; } = 50;
    public int RecordedDelayMilliseconds { get; set; } = 50;
    // Schema 13: automatic inter-input timing boundaries are distinct from explicit manual waits.
    public bool IsTimingBoundary { get; set; }
    public bool UseStandardDelayOverride { get; set; }

    public static int ResolveDelay(bool timingBoundary, bool standardOverride, bool useRecorded, int recorded, int standard) =>
        timingBoundary && (standardOverride || !useRecorded) ? standard : recorded;

    public MacroStepDefinition Clone() => new()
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
}

public sealed class MacroDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "新建宏";
    public MacroPlaybackMode PlaybackMode { get; set; } = MacroPlaybackMode.OnceOnPress;
    public int StandardDelayMilliseconds { get; set; } = 50;
    // Schema 15: one complete repeat/phase cycle owns an explicit boundary interval.
    // It is intentionally independent from the per-action standard/recorded timing mode.
    public int RepeatIntervalMilliseconds { get; set; } = 50;
    public bool UseRecordedDelays { get; set; }
    // Presentation preference only: raw edge playback data remains preserved either way.
    public bool ShowPressRelease { get; set; } = true;
    public List<MacroStepDefinition> Steps { get; set; } = new();

    public MacroDefinition Clone() => new()
    {
        Id = Id,
        Name = Name,
        PlaybackMode = PlaybackMode,
        StandardDelayMilliseconds = StandardDelayMilliseconds,
        RepeatIntervalMilliseconds = RepeatIntervalMilliseconds,
        UseRecordedDelays = UseRecordedDelays,
        ShowPressRelease = ShowPressRelease,
        Steps = Steps?.Select(step => step.Clone()).ToList() ?? new List<MacroStepDefinition>()
    };
}

/// <summary>
/// Input-mapping policy for digital controls plus the isolated analog-axis mapping plane.
/// This stays separate from MotionProfile/AME: changing an assignment must never reconfigure
/// or restart the motion pipeline.
/// </summary>
public sealed class InputMappingProfile
{
    public const int CurrentSchemaVersion = 22;
    public const int MaxMacroSteps = 16_384;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<InputBindingDefinition> Bindings { get; set; } = new();
    public bool RoundedStickInput { get; set; }
    public RumbleTuning Rumble { get; set; } = new();
    public List<AnalogBindingDefinition> AnalogBindings { get; set; } = new();
    public List<MacroDefinition> Macros { get; set; } = new();
    // Schema 16: persistent one-way default/propagation policy for digital wheel repeat-enable.
    // OFF -> ON propagates repeat-enable to current wheel bindings and becomes the default for
    // future NEW wheel assignments. ON -> OFF stops future propagation only; it never rolls back
    // repeat-enable already present on individual bindings. Per-binding held state remains independent.
    public bool DigitalWheelRepeatAllEnabled { get; set; }

    // Schema 17: optional shared repeat-interval policy for digital wheel bindings. Enabling it
    // immediately broadcasts the interval from the currently edited wheel binding; while enabled,
    // any subsequent per-wheel interval edit is broadcast to every current wheel binding and the
    // stored shared interval becomes the default for future NEW wheel assignments. Disabling it
    // stops synchronization without rolling back intervals already applied.
    public bool DigitalWheelRepeatIntervalAllEnabled { get; set; }
    public int DigitalWheelRepeatIntervalAllMilliseconds { get; set; } = 50;
    public DateTimeOffset ModifiedAt { get; set; } = DateTimeOffset.Now;

    public static InputMappingProfile CreateDefault()
    {
        var profile = new InputMappingProfile();
        foreach (D10InputSource source in Enum.GetValues<D10InputSource>())
        {
            bool special = source is D10InputSource.M1 or D10InputSource.M2;
            profile.Bindings.Add(new InputBindingDefinition
            {
                Source = source,
                Kind = special ? InputBindingKind.Disabled : InputBindingKind.PassThrough,
                TargetButton = ToVirtualButton(source),
                TargetKey = VirtualKeyboardKey.None,
                TargetModifiers = KeyboardModifier.None,
                MacroId = null
            });
        }

        foreach (AnalogInputSource source in Enum.GetValues<AnalogInputSource>())
        {
            profile.AnalogBindings.Add(new AnalogBindingDefinition
            {
                Source = source,
                Kind = AnalogBindingKind.NativeAxis,
                TargetMouseAction = VirtualMouseAction.None
            });
        }

        return profile;
    }

    public void UpgradeToCurrentSchema()
    {
        if (SchemaVersion < 4)
        {
            AnalogBindings ??= new List<AnalogBindingDefinition>();
            if (AnalogBindings.Count == 0)
            {
                foreach (AnalogInputSource source in Enum.GetValues<AnalogInputSource>())
                {
                    AnalogBindings.Add(new AnalogBindingDefinition { Source = source });
                }
            }
        }

        if (SchemaVersion < 5)
        {
            AnalogBindings ??= new List<AnalogBindingDefinition>();
            foreach (AnalogBindingDefinition binding in AnalogBindings)
            {
                binding.SensitivityPercent = binding.SensitivityPercent <= 0 ? 100 : binding.SensitivityPercent;
                binding.DeadzonePercent = Math.Clamp(binding.DeadzonePercent, 0, 20);
                binding.TargetMouseAxis = AnalogMouseAxisAction.None;
            }
        }

        if (SchemaVersion < 6)
        {
            AnalogBindings ??= new List<AnalogBindingDefinition>();
            foreach (AnalogBindingDefinition binding in AnalogBindings)
            {
                binding.TargetGamepadAxis = AnalogGamepadTarget.None;
                binding.ScrollSensitivityPercent = binding.ScrollSensitivityPercent <= 0 ? 100 : binding.ScrollSensitivityPercent;
            }
        }

        if (SchemaVersion < 7)
        {
            Bindings ??= new List<InputBindingDefinition>();
            foreach (InputBindingDefinition binding in Bindings)
            {
                binding.TargetTrigger = VirtualGamepadTrigger.None;
            }
        }

        // Schema 8 appends AnalogBindingKind.Disabled. Existing profiles require no
        // field rewrite.

        if (SchemaVersion < 9)
        {
            AnalogBindings ??= new List<AnalogBindingDefinition>();
            foreach (AnalogBindingDefinition binding in AnalogBindings)
            {
                // CurveGUI deliberately redefines MouseControl sensitivity so new 100% equals
                // the previous 150%. Convert old saved values to preserve actual cursor speed.
                if (SchemaVersion >= 5)
                {
                    int oldSensitivity = binding.SensitivityPercent <= 0 ? 100 : binding.SensitivityPercent;
                    binding.SensitivityPercent = Math.Clamp(
                        (int)Math.Round(oldSensitivity / 1.5, MidpointRounding.AwayFromZero),
                        10,
                        300);
                }
                else
                {
                    // Pre-Mouse2 schemas never had a meaningful cursor sensitivity to preserve.
                    binding.SensitivityPercent = 135;
                }

                // New curve fields deserialize to these defaults for old JSON, but assign them
                // explicitly here so migration intent stays auditable.
                binding.LowSpeedEndPercent = 40;
                binding.LowSpeedGainPercent = 90;
                binding.MiddleGainPercent = 122.2936452316488;
                binding.HighSpeedStartPercent = 80;
                binding.HighSpeedGainStepPerPercent = 0.030;
            }
        }

        if (SchemaVersion < 10)
        {
            AnalogBindings ??= new List<AnalogBindingDefinition>();
            foreach (AnalogBindingDefinition binding in AnalogBindings)
            {
                // Schema 10 changes software center lock from integer percent to a decimal percent.
                // JSON integer values from v9 deserialize exactly into double; keep the same physical
                // lock radius while canonicalizing the saved value to one decimal place.
                binding.DeadzonePercent = Math.Round(
                    Math.Clamp(binding.DeadzonePercent, 0.0, 20.0),
                    1,
                    MidpointRounding.AwayFromZero);
            }
        }

        if (SchemaVersion < 11)
        {
            Macros ??= new List<MacroDefinition>();
            foreach (MacroDefinition macro in Macros)
            {
                macro.Steps ??= new List<MacroStepDefinition>();
                foreach (MacroStepDefinition step in macro.Steps)
                {
                    // v10 macros were gamepad-only and had a single timeline.
                    step.TargetKind = MacroStepTargetKind.GamepadButton;
                    step.Phase = MacroPhase.Main;
                    step.Key = VirtualKeyboardKey.None;
                    step.Modifiers = KeyboardModifier.None;
                    step.MouseAction = VirtualMouseAction.None;
                }
            }
        }

        if (SchemaVersion < 12)
        {
            Macros ??= new List<MacroDefinition>();
            foreach (MacroDefinition macro in Macros)
            {
                macro.Steps ??= new List<MacroStepDefinition>();
                macro.StandardDelayMilliseconds = 50;
                // Preserve the exact v11 playback timing. Existing v11 delay values become
                // the recorded-time layer, and the migrated macro starts in recorded-delay mode.
                bool hasDelay = false;
                foreach (MacroStepDefinition step in macro.Steps)
                {
                    if (step.Kind != MacroStepKind.Delay)
                    {
                        continue;
                    }

                    int legacyDelay = Math.Clamp(step.DelayMilliseconds, 1, 60_000);
                    step.RecordedDelayMilliseconds = legacyDelay;
                    step.DelayMilliseconds = legacyDelay;
                    hasDelay = true;
                }
                macro.UseRecordedDelays = hasDelay;
            }
        }

        if (SchemaVersion < 13)
        {
            Macros ??= new List<MacroDefinition>();
            foreach (MacroDefinition macro in Macros)
            {
                macro.Steps ??= new List<MacroStepDefinition>();
                macro.ShowPressRelease = true;
                // v12 had only one Delay kind and timing mode rewrote every stored Delay. Mark all
                // migrated delays as timing boundaries to preserve those stored-delay semantics;
                // Schema 13 intentionally fixes standard-mode adjacency where v12 stored no Delay.
                foreach (MacroStepDefinition step in macro.Steps.Where(step => step.Kind == MacroStepKind.Delay))
                {
                    step.IsTimingBoundary = true;
                }
            }
        }

        if (SchemaVersion < 14)
        {
            Bindings ??= new List<InputBindingDefinition>();
            foreach (InputBindingDefinition binding in Bindings)
            {
                binding.WheelStepCount = 1;
                binding.WheelRepeatWhileHeld = false;
                binding.WheelRepeatIntervalMilliseconds = 50;
            }
        }

        if (SchemaVersion < 15)
        {
            Macros ??= new List<MacroDefinition>();
            foreach (MacroDefinition macro in Macros)
            {
                // Older schemas had no explicit repeat/phase boundary interval.
                // Preserve their action timing while giving every repeating mode the new safe default.
                macro.RepeatIntervalMilliseconds = 50;
            }
        }

        if (SchemaVersion < 16)
        {
            Bindings ??= new List<InputBindingDefinition>();
            // UIFix8 stored repeat enable per binding and its apply-all checkbox was transient.
            // Migrate into one persistent master state without silently losing an existing enabled
            // repeat: if any existing digital wheel used while-held repeat, promote the master to on
            // and normalize every currently wheel-bound source to that policy.
            DigitalWheelRepeatAllEnabled = Bindings.Any(binding =>
                binding.Kind == InputBindingKind.Mouse &&
                IsWheelMouseAction(binding.TargetMouseAction) &&
                binding.WheelRepeatWhileHeld);
            foreach (InputBindingDefinition binding in Bindings)
            {
                if (binding.Kind == InputBindingKind.Mouse && IsWheelMouseAction(binding.TargetMouseAction))
                {
                    binding.WheelRepeatWhileHeld = DigitalWheelRepeatAllEnabled;
                }
            }
        }

        if (SchemaVersion < 17)
        {
            // UIFix10 had no shared interval policy. Preserve every existing per-binding interval
            // exactly and start interval synchronization disabled; the first explicit enable takes
            // its source value from the currently edited wheel binding.
            DigitalWheelRepeatIntervalAllEnabled = false;
            DigitalWheelRepeatIntervalAllMilliseconds = 50;
        }

        SchemaVersion = CurrentSchemaVersion;
    }

    public InputMappingProfile CloneValidated()
    {
        Validate();
        return new InputMappingProfile
        {
            SchemaVersion = SchemaVersion,
            Bindings = Bindings.Select(binding => binding.Clone()).ToList(),
            RoundedStickInput = RoundedStickInput,
            Rumble = Rumble,
            AnalogBindings = AnalogBindings.Select(binding => binding.Clone()).ToList(),
            Macros = Macros.Select(macro => macro.Clone()).ToList(),
            DigitalWheelRepeatAllEnabled = DigitalWheelRepeatAllEnabled,
            DigitalWheelRepeatIntervalAllEnabled = DigitalWheelRepeatIntervalAllEnabled,
            DigitalWheelRepeatIntervalAllMilliseconds = DigitalWheelRepeatIntervalAllMilliseconds,
            ModifiedAt = ModifiedAt
        };
    }

    public void Validate()
    {
        if (Rumble is null) throw new InvalidOperationException("Missing rumble tuning.");
        Rumble.Validate();
        Bindings ??= new List<InputBindingDefinition>();
        AnalogBindings ??= new List<AnalogBindingDefinition>();
        Macros ??= new List<MacroDefinition>();

        if (SchemaVersion is < 1 or > CurrentSchemaVersion)
            throw new InvalidOperationException($"不支持的按键配置版本：{SchemaVersion}。");
        if (Bindings.Count != Enum.GetValues<D10InputSource>().Length)
            throw new InvalidOperationException("按键配置必须包含每一个可编程输入源。");
        if (Bindings.GroupBy(binding => binding.Source).Any(group => group.Count() != 1))
            throw new InvalidOperationException("按键配置中存在缺失或重复的物理输入源。");
        if (DigitalWheelRepeatIntervalAllMilliseconds is < 10 or > 1000)
            throw new InvalidOperationException("按键滚轮的全局连续间隔必须在 10 到 1000 ms 之间。");
        if (AnalogBindings.Count != Enum.GetValues<AnalogInputSource>().Length)
            throw new InvalidOperationException("模拟轴配置必须包含左/右摇杆与 LT/RT。");
        if (AnalogBindings.GroupBy(binding => binding.Source).Any(group => group.Count() != 1))
            throw new InvalidOperationException("模拟轴配置中存在缺失或重复的输入源。");
        if (Macros.Count > 32)
            throw new InvalidOperationException("单个配置最多允许 32 个宏。");

        var macroIds = new HashSet<Guid>();
        var macroNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MacroDefinition macro in Macros)
        {
            if (macro.Id == Guid.Empty || !macroIds.Add(macro.Id))
                throw new InvalidOperationException("宏 ID 无效或重复。");
            if (string.IsNullOrWhiteSpace(macro.Name) || macro.Name.Trim().Length > 64)
                throw new InvalidOperationException("宏名称不能为空，且不能超过 64 个字符。");
            if (!macroNames.Add(macro.Name.Trim()))
                throw new InvalidOperationException($"宏名称重复：{macro.Name.Trim()}。");
            if (!Enum.IsDefined(macro.PlaybackMode))
                throw new InvalidOperationException($"宏“{macro.Name}”的播放方式无效。");
            if (macro.StandardDelayMilliseconds is < 1 or > 60_000)
                throw new InvalidOperationException($"宏“{macro.Name}”的标准延迟必须在 1 到 60000 ms 之间。");
            if (macro.RepeatIntervalMilliseconds is < 10 or > 60_000)
                throw new InvalidOperationException($"宏“{macro.Name}”的循环/阶段间隔必须在 10 到 60000 ms 之间。");
            if (macro.Steps is null || macro.Steps.Count > MaxMacroSteps)
                throw new InvalidOperationException($"宏“{macro.Name}”超过内部安全步骤上限。");

            int totalDelay = 0;
            int actionCount = 0;
            foreach (MacroStepDefinition step in macro.Steps)
            {
                if (!Enum.IsDefined(step.Kind) ||
                    !Enum.IsDefined(step.TargetKind) ||
                    !Enum.IsDefined(step.Phase) ||
                    !Enum.IsDefined(step.Button) ||
                    !Enum.IsDefined(step.Trigger) ||
                    !Enum.IsDefined(step.Key) ||
                    !Enum.IsDefined(step.Modifiers) ||
                    !Enum.IsDefined(step.MouseAction))
                    throw new InvalidOperationException($"宏“{macro.Name}”包含无效步骤。");

                if (macro.PlaybackMode == MacroPlaybackMode.Segmented && step.Phase == MacroPhase.Main)
                    throw new InvalidOperationException($"分段触发宏“{macro.Name}”不能包含主时间线步骤。");
                if (macro.PlaybackMode != MacroPlaybackMode.Segmented && step.Phase != MacroPhase.Main)
                    throw new InvalidOperationException($"普通宏“{macro.Name}”不能包含分段步骤。");

                if (step.Kind == MacroStepKind.Delay)
                {
                    if (step.RecordedDelayMilliseconds is < 1 or > 60_000)
                        throw new InvalidOperationException($"宏“{macro.Name}”的延迟必须在 1 到 60000 ms 之间。");
                    int expectedDelay = MacroStepDefinition.ResolveDelay(step.IsTimingBoundary, step.UseStandardDelayOverride,
                        macro.UseRecordedDelays, step.RecordedDelayMilliseconds, macro.StandardDelayMilliseconds);
                    if (step.DelayMilliseconds != expectedDelay)
                        throw new InvalidOperationException($"宏“{macro.Name}”的有效延迟与延迟来源/当前模式不一致。");
                    continue;
                }

                actionCount++;
                switch (step.TargetKind)
                {
                    case MacroStepTargetKind.GamepadButton:
                        break;
                    case MacroStepTargetKind.GamepadTrigger when step.Trigger != VirtualGamepadTrigger.None:
                        break;
                    case MacroStepTargetKind.KeyboardKey when step.Key != VirtualKeyboardKey.None:
                        break;
                    case MacroStepTargetKind.MouseAction when step.MouseAction != VirtualMouseAction.None:
                        if (step.Kind is MacroStepKind.Press or MacroStepKind.Release &&
                            !IsMacroHoldableMouseAction(step.MouseAction))
                            throw new InvalidOperationException($"宏“{macro.Name}”包含不能保持按下状态的鼠标动作。");
                        break;
                    default:
                        throw new InvalidOperationException($"宏“{macro.Name}”包含未指定目标的动作。");
                }

                if (step.Kind == MacroStepKind.Pulse &&
                    (step.TargetKind != MacroStepTargetKind.MouseAction || IsStatefulMouseButton(step.MouseAction)))
                    throw new InvalidOperationException($"宏“{macro.Name}”的单次点击步骤只用于媒体/音量动作。");

            }

            if (macro.Steps.Count > 0 && actionCount < 1)
                throw new InvalidOperationException($"宏“{macro.Name}”至少需要一个输入动作。");

            foreach (MacroPhase phase in Enum.GetValues<MacroPhase>())
            {
                int effectiveDelay = CalculateEffectivePhaseDelay(macro, phase);
                totalDelay = checked(totalDelay + effectiveDelay);
                if (totalDelay > 120_000)
                    throw new InvalidOperationException($"宏“{macro.Name}”单轮总等待时间不能超过 120 秒。");
            }

            // Schema 15 throttles every repeating boundary explicitly through
            // RepeatIntervalMilliseconds. Internal phase content is therefore allowed to contain
            // no Delay at all without creating a zero-delay hot loop.
        }

        foreach (InputBindingDefinition binding in Bindings)
        {
            if (!Enum.IsDefined(binding.Source) ||
                !Enum.IsDefined(binding.Kind) ||
                !Enum.IsDefined(binding.TargetButton) ||
                !Enum.IsDefined(binding.TargetKey) ||
                !Enum.IsDefined(binding.TargetModifiers) ||
                !Enum.IsDefined(binding.TargetMouseAction) ||
                !Enum.IsDefined(binding.TargetTrigger))
                throw new InvalidOperationException("按键配置包含无效枚举值。");

            if (binding.WheelStepCount is < 1 or > 20)
                throw new InvalidOperationException($"{binding.Source} 的单次滚动档数必须在 1 到 20 之间。");
            if (binding.WheelRepeatIntervalMilliseconds is < 10 or > 1000)
                throw new InvalidOperationException($"{binding.Source} 的连续滚动间隔必须在 10 到 1000 ms 之间。");

            bool digitalWheelBinding = binding.Kind == InputBindingKind.Mouse && IsWheelMouseAction(binding.TargetMouseAction);
            // UIFix10: the persistent apply-all/default preference is deliberately NOT an
            // invariant. A user may override WheelRepeatWhileHeld on any individual wheel
            // binding without changing the right-side persistent default checkbox.
            if (!digitalWheelBinding &&
                (binding.WheelStepCount != 1 || binding.WheelRepeatWhileHeld || binding.WheelRepeatIntervalMilliseconds != 50))
            {
                throw new InvalidOperationException($"{binding.Source} 不是数字滚轮绑定，但仍携带了滚轮重复参数。");
            }

            if (binding.Source is D10InputSource.M1 or D10InputSource.M2 &&
                binding.Kind == InputBindingKind.PassThrough)
            {
                throw new InvalidOperationException("M1/M2 没有原生 XInput 对应位，不能使用“保持默认”。");
            }

            if (binding.Kind == InputBindingKind.Keyboard)
            {
                if (binding.TargetKey == VirtualKeyboardKey.None)
                    throw new InvalidOperationException($"{binding.Source} 的键盘绑定缺少目标按键。");
                if ((binding.TargetModifiers & ~KeyboardModifier.Shift) != 0)
                    throw new InvalidOperationException($"{binding.Source} 的键盘绑定包含当前版本不支持的修饰键。");
            }
            else if (binding.TargetKey != VirtualKeyboardKey.None || binding.TargetModifiers != KeyboardModifier.None)
            {
                throw new InvalidOperationException($"{binding.Source} 不是键盘绑定，但仍携带了键盘目标或修饰键。");
            }

            if (binding.Kind == InputBindingKind.Mouse)
            {
                if (binding.TargetMouseAction == VirtualMouseAction.None)
                    throw new InvalidOperationException($"{binding.Source} 的鼠标绑定缺少目标动作。");
            }
            else if (binding.TargetMouseAction != VirtualMouseAction.None)
            {
                throw new InvalidOperationException($"{binding.Source} 不是鼠标绑定，但仍携带了鼠标目标。");
            }

            if (binding.Kind == InputBindingKind.VirtualTrigger)
            {
                if (binding.TargetTrigger == VirtualGamepadTrigger.None)
                    throw new InvalidOperationException($"{binding.Source} 的微动扳机绑定缺少目标扳机。");
            }
            else if (binding.TargetTrigger != VirtualGamepadTrigger.None)
            {
                throw new InvalidOperationException($"{binding.Source} 不是微动扳机绑定，但仍携带了扳机目标。");
            }

            if (binding.Kind == InputBindingKind.Macro)
            {
                if (binding.MacroId is null || !macroIds.Contains(binding.MacroId.Value))
                    throw new InvalidOperationException($"{binding.Source} 指向了不存在的宏。");
            }
            else if (binding.MacroId is not null)
            {
                throw new InvalidOperationException($"{binding.Source} 不是宏绑定，但仍携带了宏 ID。");
            }
        }

        foreach (AnalogBindingDefinition binding in AnalogBindings)
        {
            if (!Enum.IsDefined(binding.Source) ||
                !Enum.IsDefined(binding.Kind) ||
                !Enum.IsDefined(binding.TargetButton) ||
                !Enum.IsDefined(binding.TargetKey) ||
                !Enum.IsDefined(binding.TargetModifiers) ||
                !Enum.IsDefined(binding.TargetMouseAction) ||
                !Enum.IsDefined(binding.TargetMouseAxis) ||
                !Enum.IsDefined(binding.TargetGamepadAxis))
            {
                throw new InvalidOperationException("模拟轴配置包含无效枚举值。");
            }

            if (binding.GamepadStickTuning is null) throw new InvalidOperationException("Missing gamepad stick tuning.");
            binding.GamepadStickTuning.Validate();
            if (binding.GamepadTriggerTuning is null) throw new InvalidOperationException("Missing gamepad trigger tuning.");
            binding.GamepadTriggerTuning.Validate();
            if (binding.StickDirectionMapping is null) throw new InvalidOperationException("Missing stick direction mapping.");
            binding.StickDirectionMapping.Validate();
            bool stick = binding.Source is AnalogInputSource.LeftStick or AnalogInputSource.RightStick;
            bool trigger = binding.Source is AnalogInputSource.LeftTrigger or AnalogInputSource.RightTrigger;

            if (binding.SensitivityPercent is < 10 or > 300)
                throw new InvalidOperationException($"{binding.Source} 的鼠标模拟轴灵敏度必须在 10% 到 300% 之间。");
            if (binding.ScrollSensitivityPercent is < 10 or > 300)
                throw new InvalidOperationException($"{binding.Source} 的滚轮模拟轴速度必须在 10% 到 300% 之间。");
            if (!double.IsFinite(binding.DeadzonePercent) || binding.DeadzonePercent is < 0 or > 20)
                throw new InvalidOperationException($"{binding.Source} 的鼠标模拟轴中心锁定必须在 0.0% 到 20.0% 之间。");
            if (binding.LowSpeedEndPercent is < 0 or > 70)
                throw new InvalidOperationException($"{binding.Source} 的低速区结束位置必须在 0% 到 70% 之间。");
            if (binding.LowSpeedGainPercent is < 20 or > 120)
                throw new InvalidOperationException($"{binding.Source} 的低速传递倍率必须在 20% 到 120% 之间。");
            if (!double.IsFinite(binding.MiddleGainPercent) || binding.MiddleGainPercent is < 50 or > 200)
                throw new InvalidOperationException($"{binding.Source} 的中段传递率必须在 50% 到 200% 之间。");
            if (binding.MiddleGainPercent + 0.000001 < binding.LowSpeedGainPercent)
                throw new InvalidOperationException($"{binding.Source} 的中段传递率不能低于低速传递倍率。");
            if (binding.HighSpeedStartPercent is < 50 or > 100)
                throw new InvalidOperationException($"{binding.Source} 的高速增强起点必须在 50% 到 100% 之间。");
            if (binding.HighSpeedStartPercent < binding.LowSpeedEndPercent + 10)
                throw new InvalidOperationException($"{binding.Source} 的高速增强起点必须至少晚于低速区结束位置 10%。");
            if (!double.IsFinite(binding.HighSpeedGainStepPerPercent) || binding.HighSpeedGainStepPerPercent is < 0 or > 0.1000001)
                throw new InvalidOperationException($"{binding.Source} 的高速增强强度必须在 0.000 到 0.100 之间。");

            switch (binding.Kind)
            {
                case AnalogBindingKind.StickDirections:
                    if (!stick) throw new InvalidOperationException("Four-direction mapping requires a stick.");
                    RequireNoAnalogTargets(binding);
                    break;

                case AnalogBindingKind.NativeAxis:
                    RequireNoAnalogTargets(binding);
                    break;

                case AnalogBindingKind.Disabled:
                    RequireNoAnalogTargets(binding);
                    break;

                case AnalogBindingKind.GamepadAxis:
                    if (binding.TargetGamepadAxis == AnalogGamepadTarget.None)
                        throw new InvalidOperationException($"{binding.Source} 的手柄模拟轴绑定缺少目标模拟轴。");
                    bool targetStick = binding.TargetGamepadAxis is AnalogGamepadTarget.LeftStick or AnalogGamepadTarget.RightStick;
                    bool targetTrigger = binding.TargetGamepadAxis is AnalogGamepadTarget.LeftTrigger or AnalogGamepadTarget.RightTrigger;
                    if ((stick && !targetStick) || (trigger && !targetTrigger))
                        throw new InvalidOperationException($"{binding.Source} 与 {binding.TargetGamepadAxis} 的模拟轴维度不兼容。");
                    if (binding.TargetMouseAction != VirtualMouseAction.None ||
                        binding.TargetKey != VirtualKeyboardKey.None ||
                        binding.TargetModifiers != KeyboardModifier.None ||
                        binding.MacroId is not null ||
                        binding.TargetMouseAxis != AnalogMouseAxisAction.None)
                        throw new InvalidOperationException($"{binding.Source} 的手柄模拟轴绑定携带了不兼容目标。");
                    break;

                case AnalogBindingKind.MouseAxis:
                    if (!stick)
                        throw new InvalidOperationException($"{binding.Source} 不是摇杆，不能映射鼠标模拟轴。");
                    if (binding.TargetMouseAxis == AnalogMouseAxisAction.None)
                        throw new InvalidOperationException($"{binding.Source} 的鼠标模拟轴绑定缺少目标模式。");
                    if (binding.TargetMouseAction != VirtualMouseAction.None ||
                        binding.TargetKey != VirtualKeyboardKey.None ||
                        binding.TargetModifiers != KeyboardModifier.None ||
                        binding.MacroId is not null ||
                        binding.TargetGamepadAxis != AnalogGamepadTarget.None)
                        throw new InvalidOperationException($"{binding.Source} 的鼠标模拟轴绑定携带了不兼容的离散目标。");
                    break;

                case AnalogBindingKind.VirtualButton:
                    if (!trigger)
                        throw new InvalidOperationException($"{binding.Source} 当前不支持离散手柄按键映射。");
                    RequireDiscreteAnalogTargetOnly(binding);
                    break;

                case AnalogBindingKind.Keyboard:
                    if (!trigger)
                        throw new InvalidOperationException($"{binding.Source} 当前不支持键盘按键映射。");
                    if (binding.TargetKey == VirtualKeyboardKey.None)
                        throw new InvalidOperationException($"{binding.Source} 的键盘绑定缺少目标按键。");
                    if ((binding.TargetModifiers & ~KeyboardModifier.Shift) != 0)
                        throw new InvalidOperationException($"{binding.Source} 的键盘绑定包含当前版本不支持的修饰键。");
                    if (binding.TargetMouseAction != VirtualMouseAction.None || binding.MacroId is not null || binding.TargetMouseAxis != AnalogMouseAxisAction.None || binding.TargetGamepadAxis != AnalogGamepadTarget.None)
                        throw new InvalidOperationException($"{binding.Source} 的键盘绑定携带了不兼容目标。");
                    break;

                case AnalogBindingKind.MouseAction:
                    if (!trigger)
                        throw new InvalidOperationException($"{binding.Source} 当前不支持离散鼠标按键映射。");
                    if (binding.TargetMouseAction == VirtualMouseAction.None)
                        throw new InvalidOperationException($"{binding.Source} 的鼠标映射缺少目标动作。");
                    if (IsWheelMouseAction(binding.TargetMouseAction))
                        throw new InvalidOperationException($"{binding.Source} 的模拟轴鼠标按键映射不允许使用离散滚轮动作。");
                    if (binding.TargetKey != VirtualKeyboardKey.None || binding.TargetModifiers != KeyboardModifier.None || binding.MacroId is not null || binding.TargetMouseAxis != AnalogMouseAxisAction.None || binding.TargetGamepadAxis != AnalogGamepadTarget.None)
                        throw new InvalidOperationException($"{binding.Source} 的鼠标绑定携带了不兼容目标。");
                    break;

                case AnalogBindingKind.Macro:
                    if (!trigger)
                        throw new InvalidOperationException($"{binding.Source} 当前不支持宏映射。");
                    if (binding.MacroId is null || !macroIds.Contains(binding.MacroId.Value))
                        throw new InvalidOperationException($"{binding.Source} 指向了不存在的宏。");
                    if (binding.TargetKey != VirtualKeyboardKey.None || binding.TargetModifiers != KeyboardModifier.None || binding.TargetMouseAction != VirtualMouseAction.None || binding.TargetMouseAxis != AnalogMouseAxisAction.None || binding.TargetGamepadAxis != AnalogGamepadTarget.None)
                        throw new InvalidOperationException($"{binding.Source} 的宏绑定携带了不兼容目标。");
                    break;

                default:
                    throw new InvalidOperationException($"{binding.Source} 的模拟轴绑定类型无效。");
            }
        }
    }

    private static void RequireNoAnalogTargets(AnalogBindingDefinition binding)
    {
        if (binding.TargetKey != VirtualKeyboardKey.None ||
            binding.TargetModifiers != KeyboardModifier.None ||
            binding.TargetMouseAction != VirtualMouseAction.None ||
            binding.MacroId is not null ||
            binding.TargetMouseAxis != AnalogMouseAxisAction.None ||
            binding.TargetGamepadAxis != AnalogGamepadTarget.None)
        {
            throw new InvalidOperationException($"{binding.Source} 为原生模拟轴，但仍携带其他映射目标。");
        }
    }

    private static void RequireDiscreteAnalogTargetOnly(AnalogBindingDefinition binding)
    {
        if (binding.TargetKey != VirtualKeyboardKey.None ||
            binding.TargetModifiers != KeyboardModifier.None ||
            binding.TargetMouseAction != VirtualMouseAction.None ||
            binding.MacroId is not null ||
            binding.TargetMouseAxis != AnalogMouseAxisAction.None ||
            binding.TargetGamepadAxis != AnalogGamepadTarget.None)
        {
            throw new InvalidOperationException($"{binding.Source} 的离散手柄按键绑定携带了不兼容目标。");
        }
    }

    public static bool IsStatefulMouseButton(VirtualMouseAction action) => action is
        VirtualMouseAction.LeftButton or
        VirtualMouseAction.RightButton or
        VirtualMouseAction.MiddleButton or
        VirtualMouseAction.Back or
        VirtualMouseAction.Forward;

    public static bool IsMediaKeyMouseAction(VirtualMouseAction action) => action is
        VirtualMouseAction.MediaPlayPause or
        VirtualMouseAction.MediaPrevious or
        VirtualMouseAction.MediaNext or
        VirtualMouseAction.MediaStop or
        VirtualMouseAction.VolumeUp or
        VirtualMouseAction.VolumeDown or
        VirtualMouseAction.VolumeMute;

    public static bool IsMacroHoldableMouseAction(VirtualMouseAction action) =>
        IsStatefulMouseButton(action) || IsMediaKeyMouseAction(action);

    public static bool IsWheelMouseAction(VirtualMouseAction action) => action is
        VirtualMouseAction.WheelUp or
        VirtualMouseAction.WheelDown or
        VirtualMouseAction.WheelLeft or
        VirtualMouseAction.WheelRight;

    public static int CalculateEffectivePhaseDelay(MacroDefinition macro, MacroPhase phase)
    {
        int total = 0;
        bool hasPreviousAction = false;
        bool hasDelaySincePreviousAction = false;

        foreach (MacroStepDefinition step in macro.Steps.Where(step => step.Phase == phase))
        {
            if (step.Kind == MacroStepKind.Delay)
            {
                int effective = MacroStepDefinition.ResolveDelay(step.IsTimingBoundary, step.UseStandardDelayOverride,
                        macro.UseRecordedDelays, step.RecordedDelayMilliseconds, macro.StandardDelayMilliseconds);
                total = checked(total + effective);
                hasDelaySincePreviousAction = true;
                continue;
            }

            if (hasPreviousAction && !hasDelaySincePreviousAction && !macro.UseRecordedDelays)
            {
                total = checked(total + macro.StandardDelayMilliseconds);
            }

            hasPreviousAction = true;
            hasDelaySincePreviousAction = false;
        }

        return total;
    }

    public static bool TryGetPassThroughTarget(D10InputSource source, out VirtualGamepadButton target)
    {
        if (source is D10InputSource.M1 or D10InputSource.M2)
        {
            target = default;
            return false;
        }

        target = ToVirtualButton(source);
        return true;
    }

    private static VirtualGamepadButton ToVirtualButton(D10InputSource source) => source switch
    {
        D10InputSource.DpadUp => VirtualGamepadButton.DpadUp,
        D10InputSource.DpadDown => VirtualGamepadButton.DpadDown,
        D10InputSource.DpadLeft => VirtualGamepadButton.DpadLeft,
        D10InputSource.DpadRight => VirtualGamepadButton.DpadRight,
        D10InputSource.Start => VirtualGamepadButton.Start,
        D10InputSource.Back => VirtualGamepadButton.Back,
        D10InputSource.LeftThumb => VirtualGamepadButton.LeftThumb,
        D10InputSource.RightThumb => VirtualGamepadButton.RightThumb,
        D10InputSource.LeftShoulder => VirtualGamepadButton.LeftShoulder,
        D10InputSource.RightShoulder => VirtualGamepadButton.RightShoulder,
        D10InputSource.A => VirtualGamepadButton.A,
        D10InputSource.B => VirtualGamepadButton.B,
        D10InputSource.X => VirtualGamepadButton.X,
        D10InputSource.Y => VirtualGamepadButton.Y,
        D10InputSource.M1 or D10InputSource.M2 => VirtualGamepadButton.A,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null)
    };
}
