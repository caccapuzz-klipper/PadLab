// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

/// <summary>
/// Digital remapping plus the isolated analog-mapping plane. Sticks may route to
/// left/right virtual sticks or continuous mouse-axis output. LT/RT may route to
/// left/right virtual triggers or discrete gamepad/keyboard/mouse/macro outputs with
/// configurable hysteresis (default 15%/5%). Stick and trigger dimensions never cross. AME data does not enter here.
/// </summary>
internal sealed class ButtonRemapEngine : IDisposable
{
    private static readonly D10InputSource[] Sources = Enum.GetValues<D10InputSource>();
    private static readonly AnalogInputSource[] TriggerMacroSources = { AnalogInputSource.LeftTrigger, AnalogInputSource.RightTrigger };
    private readonly object _gate = new();
    private readonly MacroAggregate _macroAggregate = new();
    private InputMappingProfile _profile;
    private InputBindingDefinition[] _bindings;
    private AnalogBindingDefinition[] _analogBindings;
    private Dictionary<Guid, MacroDefinition> _macros;
    private readonly Dictionary<D10InputSource, ActiveMacro> _activeMacros = new();
    private readonly Dictionary<AnalogInputSource, ActiveMacro> _activeAnalogMacros = new();
    private readonly Dictionary<int, ActiveMacro> _activeAngleMacros = new();
    private int _previousAngleMask;
    private bool _angleRecoveryBaseline;
    private readonly KeyboardOutput _keyboardOutput = new();
    private readonly MouseOutput _mouseOutput = new();
    private readonly AnalogMouseOutputController _analogMouseOutput;
    private readonly TriggerActivationState[] _triggerStates = new TriggerActivationState[2];
    private readonly bool[] _analogOneShotArmed = new bool[2];
    private readonly long[] _digitalWheelNextRepeatQpc = new long[Enum.GetValues<D10InputSource>().Length];
    private readonly List<MacroRecordedControllerEvent> _macroRecordingEvents = new();
    private bool _macroRecording;
    private long _macroRecordingStartedQpc;
    private ulong _recordingPreviousSourceMask;
    private ulong _previousSourceMask;
    private ulong _hotUpdateEdgeBlockedUntilNeutralMask;
    private bool _runtimeSafetyEdgeRearmPending;
    private bool _disposed;

    internal const byte AnalogTriggerPressThreshold = 39;   // >= 15% of 255

    internal ButtonRemapEngine(InputMappingProfile profile)
    {
        _profile = profile.CloneValidated();
        (_bindings, _analogBindings, _macros) = Compile(_profile);
        _analogMouseOutput = new AnalogMouseOutputController(_mouseOutput);
        UpdateAnalogMouseBindingsCore();
    }

    internal (TriggerRuntimeSnapshot Left, TriggerRuntimeSnapshot Right) GetTriggerSnapshot()
    {
        lock (_gate)
        {
            return (TriggerTuningMath.Snapshot(_triggerStates[0], _analogBindings[(int)AnalogInputSource.LeftTrigger].GamepadTriggerTuning),
                TriggerTuningMath.Snapshot(_triggerStates[1], _analogBindings[(int)AnalogInputSource.RightTrigger].GamepadTriggerTuning));
        }
    }

    internal bool IsMacroRecording
    {
        get
        {
            lock (_gate)
            {
                return _macroRecording;
            }
        }
    }

    internal void UpdateProfile(InputMappingProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        InputMappingProfile validated = profile.CloneValidated();
        var compiled = Compile(validated);

        lock (_gate)
        {
            if (_macroRecording)
            {
                // Runtime/Service already gate this path, but keep the invariant local as well:
                // no direct caller may tear an active recording session apart via hot-update.
                throw new InvalidOperationException("宏录制正在进行中，拒绝热更新按键映射。");
            }

            // Mapping hot-update is a handoff, not a hard runtime reset. Preserve the last
            // observed physical held baseline and the aggregate keyboard/mouse desired state so
            // an unchanged held mapping does not become Up -> Down and a changed held mapping
            // cannot invent a new physical Press. Hard Reset()/Dispose still use ResetStateCore();
            // same-engine watchdog/read-error recovery uses its dedicated first-report re-arm path.
            for (int i = 0; i < _bindings.Length; i++)
            {
                if (InputBindingsEquivalent(_bindings[i], compiled.Bindings[i]))
                {
                    continue;
                }

                D10InputSource source = (D10InputSource)i;
                ulong sourceBit = SourceBit(source);
                _digitalWheelNextRepeatQpc[i] = 0;
                if ((_previousSourceMask & sourceBit) != 0)
                {
                    _hotUpdateEdgeBlockedUntilNeutralMask |= sourceBit;
                }
                else
                {
                    _hotUpdateEdgeBlockedUntilNeutralMask &= ~sourceBit;
                }
            }

            bool leftTriggerBindingChanged = !AnalogBindingsEquivalent(
                _analogBindings[(int)AnalogInputSource.LeftTrigger],
                compiled.AnalogBindings[(int)AnalogInputSource.LeftTrigger]);
            bool rightTriggerBindingChanged = !AnalogBindingsEquivalent(
                _analogBindings[(int)AnalogInputSource.RightTrigger],
                compiled.AnalogBindings[(int)AnalogInputSource.RightTrigger]);

            // Re-establish the threshold baseline from the last actual physical report.
            // Changing settings cannot synthesize a new macro press; the next real edge is processed normally.
            for (int i = 0; i < 2; i++)
            {
                int index = (int)AnalogInputSource.LeftTrigger + i;
                var oldTuning = _analogBindings[index].GamepadTriggerTuning;
                var newTuning = compiled.AnalogBindings[index].GamepadTriggerTuning;
                if (!TriggerTuningMath.SameActivation(oldTuning, newTuning))
                {
                    _triggerStates[i] = TriggerTuningMath.Baseline(_triggerStates[i].Raw, newTuning);
                    if (i == 0) leftTriggerBindingChanged = true;
                    else rightTriggerBindingChanged = true;
                }
            }
            _profile = validated;
            _bindings = compiled.Bindings;
            _analogBindings = compiled.AnalogBindings;
            _macros = compiled.Macros;
            ApplyProfileHotUpdateHandoffCore(leftTriggerBindingChanged, rightTriggerBindingChanged);
            UpdateAnalogMouseBindingsCore();
        }
    }

    internal MacroRecordingSnapshot StartMacroRecording()
    {
        lock (_gate)
        {
            if (_macroRecording)
            {
                throw new InvalidOperationException("宏录制已经在进行中。");
            }

            ulong previousMask = _previousSourceMask;
            var previousLeftTrigger = _triggerStates[0];
            var previousRightTrigger = _triggerStates[1];
            ResetStateCore();
            _macroRecordingEvents.Clear();
            _macroRecordingStartedQpc = Stopwatch.GetTimestamp();
            _macroRecording = true;
            _recordingPreviousSourceMask = previousMask;
            _previousSourceMask = previousMask;
            _triggerStates[0] = previousLeftTrigger;
            _triggerStates[1] = previousRightTrigger;
            return BuildMacroRecordingSnapshotCore();
        }
    }

    internal MacroRecordingSnapshot GetMacroRecordingSnapshot()
    {
        lock (_gate)
        {
            return BuildMacroRecordingSnapshotCore();
        }
    }

    internal MacroRecordingSnapshot StopMacroRecording()
    {
        lock (_gate)
        {
            MacroRecordingSnapshot snapshot = BuildMacroRecordingSnapshotCore(activeOverride: false);
            // The first valid pose after recording is a baseline, not a new angle macro press.
            if (_macroRecording)
            {
                _angleRecoveryBaseline = true;
                for (int i = 0; i < 2; i++)
                {
                    if (_analogBindings[(int)AnalogInputSource.LeftTrigger + i].GamepadTriggerTuning.ActivationMode == TriggerActivationMode.Dynamic)
                        _analogOneShotArmed[i] = !_triggerStates[i].Pressed;
                }
            }
            _macroRecording = false;
            return snapshot;
        }
    }

    internal D10GamepadState Process(
        D10GamepadState physical,
        D10SpecialButtons specialButtons,
        long qpcTicks,
        MotionAngleSettings? angles, int angleMask, bool anglePermitted)
    {
        lock (_gate)
        {
            ulong sourceMask = BuildSourceMask(physical.Buttons, specialButtons);
            if (_runtimeSafetyEdgeRearmPending)
            {
                // Runtime safety neutralization keeps this engine alive. The first fresh physical
                // report therefore establishes a new edge baseline before ordinary processing:
                // stateful mappings recover immediately, while held edge mappings do not fabricate
                // a new Press merely because ResetStateCore() cleared their historical baseline.
                _previousSourceMask = sourceMask;
                _triggerStates[0] = TriggerTuningMath.Baseline(physical.LeftTrigger, _analogBindings[(int)AnalogInputSource.LeftTrigger].GamepadTriggerTuning);
                _triggerStates[1] = TriggerTuningMath.Baseline(physical.RightTrigger, _analogBindings[(int)AnalogInputSource.RightTrigger].GamepadTriggerTuning);
                _analogOneShotArmed[0] = false;
                _analogOneShotArmed[1] = false;
                _runtimeSafetyEdgeRearmPending = false;
            }
            if (_macroRecording)
            {
                return ProcessMacroRecordingBypass(physical, sourceMask, qpcTicks);
            }

            _analogMouseOutput.PublishSticks(physical, qpcTicks);

            // Preserve any EP81/XInput bits that are outside the currently programmable set.
            ushort directButtons = (ushort)(physical.Buttons & ~ProgrammableXInputMask);
            Span<VirtualKeyboardKey> desiredKeyboardKeys = stackalloc VirtualKeyboardKey[256];
            int desiredKeyboardKeyCount = 0;
            Span<VirtualMouseAction> desiredMouseButtons = stackalloc VirtualMouseAction[64];
            int desiredMouseButtonCount = 0;
            bool forceLeftTriggerMax = false;
            bool forceRightTriggerMax = false;

            foreach (D10InputSource source in Sources)
            {
                ulong sourceBit = SourceBit(source);
                bool pressed = (sourceMask & sourceBit) != 0;
                bool wasPressed = (_previousSourceMask & sourceBit) != 0;
                bool hotUpdateEdgeBlocked = (_hotUpdateEdgeBlockedUntilNeutralMask & sourceBit) != 0;
                if (!pressed && hotUpdateEdgeBlocked)
                {
                    _hotUpdateEdgeBlockedUntilNeutralMask &= ~sourceBit;
                    hotUpdateEdgeBlocked = false;
                }
                InputBindingDefinition binding = _bindings[(int)source];

                switch (binding.Kind)
                {
                    case InputBindingKind.PassThrough:
                        if (pressed && InputMappingProfile.TryGetPassThroughTarget(source, out var passThroughTarget))
                        {
                            directButtons |= ToXInputMask(passThroughTarget);
                        }
                        break;

                    case InputBindingKind.VirtualButton:
                        if (pressed)
                        {
                            directButtons |= ToXInputMask(binding.TargetButton);
                        }
                        break;

                    case InputBindingKind.VirtualTrigger:
                        if (pressed)
                        {
                            if (binding.TargetTrigger == VirtualGamepadTrigger.LeftTrigger)
                            {
                                forceLeftTriggerMax = true;
                            }
                            else if (binding.TargetTrigger == VirtualGamepadTrigger.RightTrigger)
                            {
                                forceRightTriggerMax = true;
                            }
                        }
                        break;

                    case InputBindingKind.Keyboard:
                        if (pressed && binding.TargetKey != VirtualKeyboardKey.None)
                        {
                            AddKeyboardBinding(
                                binding.TargetKey,
                                binding.TargetModifiers,
                                desiredKeyboardKeys,
                                ref desiredKeyboardKeyCount);
                        }
                        break;

                    case InputBindingKind.Mouse:
                        if (InputMappingProfile.IsStatefulMouseButton(binding.TargetMouseAction))
                        {
                            _digitalWheelNextRepeatQpc[(int)source] = 0;
                            if (pressed)
                            {
                                AddUniqueMouseButton(
                                    desiredMouseButtons,
                                    ref desiredMouseButtonCount,
                                    binding.TargetMouseAction);
                            }
                        }
                        else if (InputMappingProfile.IsWheelMouseAction(binding.TargetMouseAction))
                        {
                            HandleDigitalWheelBinding(source, binding, pressed, wasPressed, hotUpdateEdgeBlocked, qpcTicks);
                        }
                        else
                        {
                            _digitalWheelNextRepeatQpc[(int)source] = 0;
                            if (!hotUpdateEdgeBlocked && !wasPressed && pressed)
                            {
                                _mouseOutput.Pulse(binding.TargetMouseAction);
                            }
                        }
                        break;

                    case InputBindingKind.Macro:
                        if (binding.MacroId is Guid macroId && _macros.TryGetValue(macroId, out var macro))
                        {
                            if (!hotUpdateEdgeBlocked && !wasPressed && pressed)
                            {
                                HandleMacroPressed(_activeMacros, source, macro);
                            }
                            else if (wasPressed && !pressed)
                            {
                                HandleMacroReleased(_activeMacros, source, macro);
                            }
                        }
                        break;

                    case InputBindingKind.Disabled:
                        break;
                }
            }

            ApplyAnalogTriggerMappings(
                physical,
                qpcTicks,
                ref directButtons,
                desiredKeyboardKeys,
                ref desiredKeyboardKeyCount,
                desiredMouseButtons,
                ref desiredMouseButtonCount);
            ApplyStickDirections(_analogBindings[(int)AnalogInputSource.LeftStick], physical.LeftThumbX, physical.LeftThumbY, desiredKeyboardKeys, ref desiredKeyboardKeyCount);
            ApplyStickDirections(_analogBindings[(int)AnalogInputSource.RightStick], physical.RightThumbX, physical.RightThumbY, desiredKeyboardKeys, ref desiredKeyboardKeyCount);
            physical = ApplyAnalogAxisMappings(physical);

            // Digital "micro trigger" targets are independent 0/MAX overlays.  They are
            // applied after all analog routing/discrete-trigger work so pressing one can only
            // raise the final virtual LT/RT to MAX; releasing it immediately reveals the
            // underlying linear/native/remapped trigger value again.
            if (forceLeftTriggerMax)
            {
                physical = physical with { LeftTrigger = byte.MaxValue };
            }
            if (forceRightTriggerMax)
            {
                physical = physical with { RightTrigger = byte.MaxValue };
            }

            MacroAggregate macroAggregate = _macroAggregate;
            macroAggregate.Clear();
            AdvanceDigitalMacros(qpcTicks, sourceMask, macroAggregate);
            AdvanceAnalogMacros(qpcTicks, macroAggregate);
            AdvanceAngleMacros(qpcTicks, angles, angleMask, anglePermitted, macroAggregate);
            directButtons |= macroAggregate.PressedButtons;
            forceLeftTriggerMax |= macroAggregate.LeftTriggerPressed;
            forceRightTriggerMax |= macroAggregate.RightTriggerPressed;
            foreach (VirtualKeyboardKey key in macroAggregate.KeyboardKeys)
            {
                AddUniqueKeyboardKey(desiredKeyboardKeys, ref desiredKeyboardKeyCount, key);
            }
            foreach (VirtualMouseAction action in macroAggregate.MouseButtons)
            {
                AddUniqueMouseButton(desiredMouseButtons, ref desiredMouseButtonCount, action);
            }

            if (forceLeftTriggerMax)
            {
                physical = physical with { LeftTrigger = byte.MaxValue };
            }
            if (forceRightTriggerMax)
            {
                physical = physical with { RightTrigger = byte.MaxValue };
            }

            if (anglePermitted && angles is not null)
            {
                for (int i = 0; i < 4; i++)
                {
                    if ((angleMask & (1 << i)) == 0) continue;
                    MotionAngleBinding binding = angles.Get(i);
                    switch (binding.Kind)
                    {
                        case InputBindingKind.Keyboard:
                            AddUniqueKeyboardKey(desiredKeyboardKeys, ref desiredKeyboardKeyCount, (VirtualKeyboardKey)binding.Target); break;
                        case InputBindingKind.Mouse:
                            AddUniqueMouseButton(desiredMouseButtons, ref desiredMouseButtonCount, (VirtualMouseAction)binding.Target); break;
                        case InputBindingKind.VirtualButton:
                            directButtons |= ToXInputMask((VirtualGamepadButton)binding.Target); break;
                    }
                }
            }
            _keyboardOutput.Apply(desiredKeyboardKeys[..desiredKeyboardKeyCount]);
            _mouseOutput.Apply(desiredMouseButtons[..desiredMouseButtonCount]);
            _mouseOutput.ApplyMacroFunctions(macroAggregate.MouseFunctions);
            _previousSourceMask = sourceMask;
            return physical with { Buttons = directButtons };
        }
    }

    internal void Reset()
    {
        lock (_gate)
        {
            ResetStateCore();
        }
    }

    internal void ResetForRuntimeSafetyRecovery()
    {
        lock (_gate)
        {
            ResetStateCore();
            _runtimeSafetyEdgeRearmPending = true;
            _angleRecoveryBaseline = true;
        }
    }

    private void AdvanceDigitalMacros(long nowQpc, ulong sourceMask, MacroAggregate aggregate)
    {
        if (_activeMacros.Count == 0)
        {
            return;
        }

        foreach (D10InputSource source in Sources)
        {
            if (!_activeMacros.TryGetValue(source, out ActiveMacro? active) || active is null)
            {
                continue;
            }

            bool triggerHeld = (sourceMask & SourceBit(source)) != 0;
            bool completed = Advance(active, nowQpc, triggerHeld);
            if (completed)
            {
                _activeMacros.Remove(source);
                continue;
            }

            aggregate.Include(active);
        }
    }

    private void AdvanceAnalogMacros(long nowQpc, MacroAggregate aggregate)
    {
        foreach (AnalogInputSource source in TriggerMacroSources)
        {
            if (!_activeAnalogMacros.TryGetValue(source, out ActiveMacro? active) || active is null)
            {
                continue;
            }

            int triggerIndex = source == AnalogInputSource.LeftTrigger ? 0 : 1;
            bool triggerHeld = _triggerStates[triggerIndex].Pressed;
            bool completed = Advance(active, nowQpc, triggerHeld);
            if (completed)
            {
                _activeAnalogMacros.Remove(source);
                continue;
            }

            aggregate.Include(active);
        }
    }

    internal void StopAngleMacros(bool recoveryBaseline)
    {
        lock (_gate)
        {
            _activeAngleMacros.Clear();
            _previousAngleMask = 0;
            _angleRecoveryBaseline = recoveryBaseline;
        }
    }

    private void AdvanceAngleMacros(long nowQpc, MotionAngleSettings? angles, int mask, bool permitted, MacroAggregate aggregate)
    {
        if (!permitted || angles is null)
        {
            _activeAngleMacros.Clear();
            _previousAngleMask = 0;
            if (angles is not null) _angleRecoveryBaseline = false;
            return;
        }
        if (_angleRecoveryBaseline)
        {
            _previousAngleMask = mask;
            _angleRecoveryBaseline = false;
        }
        for (int i = 0; i < 4; i++)
        {
            MotionAngleBinding binding = angles.Get(i);
            bool held = (mask & (1 << i)) != 0;
            bool wasHeld = (_previousAngleMask & (1 << i)) != 0;
            if (binding.Kind != InputBindingKind.Macro || binding.MacroId is not Guid id || !_macros.TryGetValue(id, out var macro))
            {
                _activeAngleMacros.Remove(i);
                continue;
            }
            if (held && !wasHeld) HandleMacroPressed(_activeAngleMacros, i, macro);
            else if (!held && wasHeld) HandleMacroReleased(_activeAngleMacros, i, macro);
            if (_activeAngleMacros.TryGetValue(i, out var active))
            {
                if (Advance(active, nowQpc, held)) _activeAngleMacros.Remove(i);
                else aggregate.Include(active);
            }
        }
        _previousAngleMask = mask;
    }

    private bool Advance(ActiveMacro active, long nowQpc, bool triggerHeld)
    {
        const int maximumTransitionsPerPoll = 256;
        int transitions = 0;

        while (transitions++ < maximumTransitionsPerPoll)
        {
            if (active.ResumeQpc > 0)
            {
                if (nowQpc < active.ResumeQpc)
                {
                    return false;
                }

                active.ResumeQpc = 0;
                if (active.PendingBoundary != MacroBoundaryAction.None)
                {
                    MacroBoundaryAction pending = active.ConsumePendingBoundary();
                    if (pending == MacroBoundaryAction.RestartCurrentPhase)
                    {
                        if (active.Definition.PlaybackMode == MacroPlaybackMode.WhileHeld &&
                            (active.StopRequested || !triggerHeld))
                        {
                            active.ClearHeldOutputs();
                            return true;
                        }

                        if (active.Definition.PlaybackMode == MacroPlaybackMode.Segmented &&
                            active.Phase == MacroPhase.Hold &&
                            (active.ReleaseRequested || !triggerHeld))
                        {
                            if (active.HasPhase(MacroPhase.Release))
                            {
                                active.SwitchPhase(MacroPhase.Release, preserveHeldOutputs: true);
                                continue;
                            }

                            active.ClearHeldOutputs();
                            return true;
                        }

                        active.StepIndex = 0;
                        active.ResetTimeline();
                    }
                    else if (pending == MacroBoundaryAction.SwitchToHold)
                    {
                        if (active.ReleaseRequested || !triggerHeld)
                        {
                            if (active.HasPhase(MacroPhase.Release))
                            {
                                active.SwitchPhase(MacroPhase.Release, preserveHeldOutputs: true);
                                continue;
                            }

                            active.ClearHeldOutputs();
                            return true;
                        }

                        active.SwitchPhase(MacroPhase.Hold, preserveHeldOutputs: true);
                    }
                    else if (pending == MacroBoundaryAction.SwitchToRelease)
                    {
                        if (active.HasPhase(MacroPhase.Release))
                        {
                            active.SwitchPhase(MacroPhase.Release, preserveHeldOutputs: true);
                        }
                        else
                        {
                            active.ClearHeldOutputs();
                            return true;
                        }
                    }
                }
            }

            if (active.WaitingForRelease)
            {
                if (!active.ReleaseRequested && triggerHeld)
                {
                    return false;
                }

                active.WaitingForRelease = false;
                if (active.HasPhase(MacroPhase.Release))
                {
                    active.ScheduleBoundary(MacroBoundaryAction.SwitchToRelease, nowQpc);
                    return false;
                }

                active.ClearHeldOutputs();
                return true;
            }

            IReadOnlyList<MacroStepDefinition> steps = active.CurrentSteps;
            if (active.StepIndex >= steps.Count)
            {
                switch (active.Definition.PlaybackMode)
                {
                    case MacroPlaybackMode.WhileHeld:
                        if (active.StopRequested || !triggerHeld)
                        {
                            active.ClearHeldOutputs();
                            return true;
                        }

                        // Each repeat owns a real boundary interval. Clear unmatched held state at
                        // the iteration boundary so an incomplete loop cannot latch an output.
                        active.ClearHeldOutputs();
                        active.ScheduleBoundary(MacroBoundaryAction.RestartCurrentPhase, nowQpc);
                        return false;

                    case MacroPlaybackMode.ToggleHold:
                        return false;

                    case MacroPlaybackMode.ToggleLoop:
                        active.ClearHeldOutputs();
                        active.ScheduleBoundary(MacroBoundaryAction.RestartCurrentPhase, nowQpc);
                        return false;

                    case MacroPlaybackMode.Segmented:
                        if (active.Phase == MacroPhase.Press)
                        {
                            if (active.ReleaseRequested || !triggerHeld)
                            {
                                if (active.HasPhase(MacroPhase.Release))
                                {
                                    active.ScheduleBoundary(MacroBoundaryAction.SwitchToRelease, nowQpc);
                                    return false;
                                }

                                active.ClearHeldOutputs();
                                return true;
                            }

                            if (active.HasPhase(MacroPhase.Hold))
                            {
                                // Press -> Hold is a timed phase boundary, not an immediate jump.
                                active.ScheduleBoundary(MacroBoundaryAction.SwitchToHold, nowQpc);
                                return false;
                            }

                            active.WaitingForRelease = true;
                            return false;
                        }

                        if (active.Phase == MacroPhase.Hold)
                        {
                            if (active.ReleaseRequested || !triggerHeld)
                            {
                                if (active.HasPhase(MacroPhase.Release))
                                {
                                    // Finish the current Hold iteration, then wait one boundary
                                    // interval before Release. Physical release never truncates the
                                    // in-flight Hold sequence.
                                    active.ScheduleBoundary(MacroBoundaryAction.SwitchToRelease, nowQpc);
                                    return false;
                                }

                                active.ClearHeldOutputs();
                                return true;
                            }

                            active.ScheduleBoundary(MacroBoundaryAction.RestartCurrentPhase, nowQpc);
                            return false;
                        }

                        return true;

                    default:
                        return true;
                }
            }

            MacroStepDefinition step = steps[active.StepIndex++];
            switch (step.Kind)
            {
                case MacroStepKind.Press:
                    ApplyMacroPress(active, step);
                    active.MarkActionBoundary(nowQpc);
                    // A transition must survive at least one real output submission.
                    return false;

                case MacroStepKind.Release:
                    ApplyMacroRelease(active, step);
                    active.MarkActionBoundary(nowQpc);
                    return false;

                case MacroStepKind.Pulse:
                    if (step.TargetKind == MacroStepTargetKind.MouseAction)
                    {
                        _mouseOutput.Pulse(step.MouseAction);
                    }
                    active.MarkActionBoundary(nowQpc);
                    return false;

                case MacroStepKind.Delay:
                    if (active.ScheduleTimelineDelay(nowQpc, step.DelayMilliseconds))
                    {
                        return false;
                    }

                    // The absolute due time may already have elapsed while waiting for the
                    // next EP81 poll. Continue immediately instead of charging another report.
                    continue;
            }
        }

        // The transition budget is only a per-poll CPU guard.  Absolute-delay catch-up can
        // legitimately consume many already-expired Delay steps after a stalled report stream;
        // exhausting this budget must yield to the next poll, not semantically complete the macro
        // or clear its held outputs.
        return false;
    }

    private static void HandleMacroPressed<TSource>(
        Dictionary<TSource, ActiveMacro> activeMacros,
        TSource source,
        MacroDefinition macro)
        where TSource : notnull
    {
        if ((macro.PlaybackMode is MacroPlaybackMode.ToggleLoop or MacroPlaybackMode.ToggleHold) && activeMacros.ContainsKey(source))
        {
            // Toggle-off remains immediate by design; only automatic repeat boundaries are delayed.
            activeMacros.Remove(source);
            return;
        }

        activeMacros[source] = macro.PlaybackMode == MacroPlaybackMode.Segmented
            ? ActiveMacro.Start(macro, MacroPhase.Press)
            : ActiveMacro.Start(macro, MacroPhase.Main);
    }

    private static void HandleMacroReleased<TSource>(
        Dictionary<TSource, ActiveMacro> activeMacros,
        TSource source,
        MacroDefinition macro)
        where TSource : notnull
    {
        if (!activeMacros.TryGetValue(source, out ActiveMacro? active) || active is null)
        {
            return;
        }

        if (macro.PlaybackMode == MacroPlaybackMode.WhileHeld)
        {
            // Stop after the current iteration completes; do not truncate an in-flight press/delay/release.
            active.StopRequested = true;
            return;
        }

        if (macro.PlaybackMode == MacroPlaybackMode.Segmented)
        {
            // Release is a request for the next phase. The current Press/Hold sequence finishes first.
            active.ReleaseRequested = true;
        }
    }

    private static void ApplyMacroPress(ActiveMacro active, MacroStepDefinition step)
    {
        switch (step.TargetKind)
        {
            case MacroStepTargetKind.GamepadButton:
                active.PressedButtons |= ToXInputMask(step.Button);
                break;
            case MacroStepTargetKind.GamepadTrigger:
                if (step.Trigger == VirtualGamepadTrigger.LeftTrigger)
                {
                    active.LeftTriggerPressed = true;
                }
                else if (step.Trigger == VirtualGamepadTrigger.RightTrigger)
                {
                    active.RightTriggerPressed = true;
                }
                break;
            case MacroStepTargetKind.KeyboardKey:
                active.PressKeyboardStep(step.Key, step.Modifiers);
                break;
            case MacroStepTargetKind.MouseAction:
                if (InputMappingProfile.IsStatefulMouseButton(step.MouseAction))
                {
                    active.MouseButtons.Add(step.MouseAction);
                }
                else if (InputMappingProfile.IsMediaKeyMouseAction(step.MouseAction))
                {
                    active.MouseFunctions.Add(step.MouseAction);
                }
                break;
        }
    }

    private static void ApplyMacroRelease(ActiveMacro active, MacroStepDefinition step)
    {
        switch (step.TargetKind)
        {
            case MacroStepTargetKind.GamepadButton:
                active.PressedButtons &= unchecked((ushort)~ToXInputMask(step.Button));
                break;
            case MacroStepTargetKind.GamepadTrigger:
                if (step.Trigger == VirtualGamepadTrigger.LeftTrigger)
                {
                    active.LeftTriggerPressed = false;
                }
                else if (step.Trigger == VirtualGamepadTrigger.RightTrigger)
                {
                    active.RightTriggerPressed = false;
                }
                break;
            case MacroStepTargetKind.KeyboardKey:
                active.ReleaseKeyboardStep(step.Key);
                break;
            case MacroStepTargetKind.MouseAction:
                if (InputMappingProfile.IsStatefulMouseButton(step.MouseAction))
                {
                    active.MouseButtons.Remove(step.MouseAction);
                }
                else if (InputMappingProfile.IsMediaKeyMouseAction(step.MouseAction))
                {
                    active.MouseFunctions.Remove(step.MouseAction);
                }
                break;
        }
    }

    private D10GamepadState ProcessMacroRecordingBypass(
        D10GamepadState physical,
        ulong sourceMask,
        long qpcTicks)
    {
        // StartMacroRecording() performs an immediate best-effort release of every synthetic
        // keyboard/mouse output. SendInput may accept only a prefix, so keep retrying any pending
        // KeyUp/MouseUp while raw recording bypass owns the normal Apply path. Once everything is
        // released these calls are no-ops.
        _keyboardOutput.ReleaseAll();
        _mouseOutput.ReleaseAll();

        ulong changed = sourceMask ^ _recordingPreviousSourceMask;
        if (changed != 0)
        {
            foreach (D10InputSource source in Sources)
            {
                ulong bit = SourceBit(source);
                if ((changed & bit) == 0 ||
                    !InputMappingProfile.TryGetPassThroughTarget(source, out VirtualGamepadButton button))
                {
                    continue;
                }

                _macroRecordingEvents.Add(new MacroRecordedControllerEvent(
                    qpcTicks,
                    MacroRecordedControlKind.GamepadButton,
                    button,
                    VirtualGamepadTrigger.None,
                    (sourceMask & bit) != 0));
            }
        }

        RecordTriggerTransition(0, physical.LeftTrigger, VirtualGamepadTrigger.LeftTrigger, qpcTicks);
        RecordTriggerTransition(1, physical.RightTrigger, VirtualGamepadTrigger.RightTrigger, qpcTicks);
        _recordingPreviousSourceMask = sourceMask;
        _previousSourceMask = sourceMask;
        return physical;
    }

    private void RecordTriggerTransition(
        int index,
        byte value,
        VirtualGamepadTrigger trigger,
        long qpcTicks)
    {
        bool pressed = _triggerStates[index].Pressed;
        var tuning = _analogBindings[(int)AnalogInputSource.LeftTrigger + index].GamepadTriggerTuning;
        _triggerStates[index] = TriggerTuningMath.Update(value, _triggerStates[index], tuning);
        bool next = _triggerStates[index].Pressed;

        if (next == pressed)
        {
            return;
        }

        _macroRecordingEvents.Add(new MacroRecordedControllerEvent(
            qpcTicks,
            MacroRecordedControlKind.GamepadTrigger,
            default,
            trigger,
            next));
    }

    private MacroRecordingSnapshot BuildMacroRecordingSnapshotCore(bool? activeOverride = null) =>
        new(
            activeOverride ?? _macroRecording,
            _macroRecordingStartedQpc,
            _macroRecordingEvents.ToArray());

    private void ResetStateCore()
    {
        // StopMacroRecording intentionally leaves its immutable final snapshot available for
        // GUI recovery when the Stop response is lost. Runtime safety Reset may run immediately
        // afterward, so preserve that already-stopped snapshot until the next Start replaces it.
        bool preserveStoppedMacroRecordingSnapshot = !_macroRecording && _macroRecordingStartedQpc > 0;

        _keyboardOutput.ReleaseAll();
        _mouseOutput.ReleaseAll();
        _analogMouseOutput.Reset();
        Array.Clear(_triggerStates, 0, _triggerStates.Length);
        Array.Clear(_analogOneShotArmed, 0, _analogOneShotArmed.Length);
        Array.Clear(_digitalWheelNextRepeatQpc, 0, _digitalWheelNextRepeatQpc.Length);
        _previousSourceMask = 0;
        _hotUpdateEdgeBlockedUntilNeutralMask = 0;
        _runtimeSafetyEdgeRearmPending = false;
        _recordingPreviousSourceMask = 0;
        _macroRecording = false;
        if (!preserveStoppedMacroRecordingSnapshot)
        {
            _macroRecordingStartedQpc = 0;
            _macroRecordingEvents.Clear();
        }
        _activeMacros.Clear();
        _activeAnalogMacros.Clear();
        _activeAngleMacros.Clear();
        _previousAngleMask = 0;
        _angleRecoveryBaseline = false;
    }

    private D10GamepadState ApplyAnalogAxisMappings(D10GamepadState physical)
    {
        D10GamepadState original = physical;
        AnalogBindingDefinition left = _analogBindings[(int)AnalogInputSource.LeftStick];
        AnalogBindingDefinition right = _analogBindings[(int)AnalogInputSource.RightStick];
        AnalogBindingDefinition leftTrigger = _analogBindings[(int)AnalogInputSource.LeftTrigger];
        AnalogBindingDefinition rightTrigger = _analogBindings[(int)AnalogInputSource.RightTrigger];

        // A remapped source no longer leaks its original virtual axis. Explicit gamepad-axis
        // routes are then applied from the immutable physical snapshot so LS<->RS and LT<->RT
        // swaps work without feeding an already-remapped value back into the second route.
        if (left.Kind is AnalogBindingKind.MouseAxis or AnalogBindingKind.GamepadAxis or AnalogBindingKind.Disabled or AnalogBindingKind.StickDirections)
        {
            physical = physical with { LeftThumbX = 0, LeftThumbY = 0 };
        }
        if (right.Kind is AnalogBindingKind.MouseAxis or AnalogBindingKind.GamepadAxis or AnalogBindingKind.Disabled or AnalogBindingKind.StickDirections)
        {
            physical = physical with { RightThumbX = 0, RightThumbY = 0 };
        }
        if (leftTrigger.Kind != AnalogBindingKind.NativeAxis)
        {
            physical = physical with { LeftTrigger = 0 };
        }
        if (rightTrigger.Kind != AnalogBindingKind.NativeAxis)
        {
            physical = physical with { RightTrigger = 0 };
        }

        // Tune each physical source before routing. Native contributions precede explicit routes.
        var leftStick = left.Kind is AnalogBindingKind.NativeAxis or AnalogBindingKind.GamepadAxis
            ? StickTuningMath.Apply(original.LeftThumbX, original.LeftThumbY, left.GamepadStickTuning, _profile.RoundedStickInput)
            : (X: original.LeftThumbX, Y: original.LeftThumbY);
        var rightStick = right.Kind is AnalogBindingKind.NativeAxis or AnalogBindingKind.GamepadAxis
            ? StickTuningMath.Apply(original.RightThumbX, original.RightThumbY, right.GamepadStickTuning, _profile.RoundedStickInput)
            : (X: original.RightThumbX, Y: original.RightThumbY);
        if (left.Kind == AnalogBindingKind.NativeAxis)
            physical = RouteStick(physical, AnalogGamepadTarget.LeftStick, leftStick.X, leftStick.Y);
        if (right.Kind == AnalogBindingKind.NativeAxis)
            physical = RouteStick(physical, AnalogGamepadTarget.RightStick, rightStick.X, rightStick.Y);
        if (left.Kind == AnalogBindingKind.GamepadAxis)
            physical = RouteStick(physical, left.TargetGamepadAxis, leftStick.X, leftStick.Y);
        if (right.Kind == AnalogBindingKind.GamepadAxis)
            physical = RouteStick(physical, right.TargetGamepadAxis, rightStick.X, rightStick.Y);
        byte leftValue = TriggerTuningMath.Apply(original.LeftTrigger, leftTrigger.GamepadTriggerTuning, _triggerStates[0].Pressed);
        byte rightValue = TriggerTuningMath.Apply(original.RightTrigger, rightTrigger.GamepadTriggerTuning, _triggerStates[1].Pressed);
        if (leftTrigger.Kind == AnalogBindingKind.NativeAxis)
            physical = RouteTrigger(physical, AnalogGamepadTarget.LeftTrigger, leftValue);
        if (rightTrigger.Kind == AnalogBindingKind.NativeAxis)
            physical = RouteTrigger(physical, AnalogGamepadTarget.RightTrigger, rightValue);
        if (leftTrigger.Kind == AnalogBindingKind.GamepadAxis)
            physical = RouteTrigger(physical, leftTrigger.TargetGamepadAxis, leftValue);
        if (rightTrigger.Kind == AnalogBindingKind.GamepadAxis)
            physical = RouteTrigger(physical, rightTrigger.TargetGamepadAxis, rightValue);

        return physical;
    }

    private static D10GamepadState RouteStick(
        D10GamepadState state,
        AnalogGamepadTarget target,
        short x,
        short y) => target switch
    {
        AnalogGamepadTarget.LeftStick => state with { LeftThumbX = x, LeftThumbY = y },
        AnalogGamepadTarget.RightStick => state with { RightThumbX = x, RightThumbY = y },
        _ => state
    };

    private static D10GamepadState RouteTrigger(
        D10GamepadState state,
        AnalogGamepadTarget target,
        byte value) => target switch
    {
        AnalogGamepadTarget.LeftTrigger => state with { LeftTrigger = value },
        AnalogGamepadTarget.RightTrigger => state with { RightTrigger = value },
        _ => state
    };

    private void ApplyAnalogTriggerMappings(
        D10GamepadState sourcePhysical,
        long qpcTicks,
        ref ushort directButtons,
        Span<VirtualKeyboardKey> desiredKeyboardKeys,
        ref int desiredKeyboardKeyCount,
        Span<VirtualMouseAction> desiredMouseButtons,
        ref int desiredMouseButtonCount)
    {
        ApplyAnalogTriggerMapping(
            AnalogInputSource.LeftTrigger,
            triggerIndex: 0,
            sourcePhysical.LeftTrigger,
            qpcTicks,
            ref directButtons,
            desiredKeyboardKeys,
            ref desiredKeyboardKeyCount,
            desiredMouseButtons,
            ref desiredMouseButtonCount);

        ApplyAnalogTriggerMapping(
            AnalogInputSource.RightTrigger,
            triggerIndex: 1,
            sourcePhysical.RightTrigger,
            qpcTicks,
            ref directButtons,
            desiredKeyboardKeys,
            ref desiredKeyboardKeyCount,
            desiredMouseButtons,
            ref desiredMouseButtonCount);

    }

    private void ApplyAnalogTriggerMapping(
        AnalogInputSource source,
        int triggerIndex,
        byte value,
        long qpcTicks,
        ref ushort directButtons,
        Span<VirtualKeyboardKey> desiredKeyboardKeys,
        ref int desiredKeyboardKeyCount,
        Span<VirtualMouseAction> desiredMouseButtons,
        ref int desiredMouseButtonCount)
    {
        AnalogBindingDefinition binding = _analogBindings[(int)source];

        // Track the physical LT/RT hysteresis independently from the current mapping kind.
        // This is the trigger equivalent of _previousSourceMask: changing NativeAxis/GamepadAxis
        // to an edge-triggered mapping while the trigger is already held must not fabricate a
        // Press.  The mapping may still take over stateful output immediately.
        var tuning = binding.GamepadTriggerTuning;
        bool wasPressed = _triggerStates[triggerIndex].Pressed;
        _triggerStates[triggerIndex] = TriggerTuningMath.Update(value, _triggerStates[triggerIndex], tuning);
        bool pressed = _triggerStates[triggerIndex].Pressed;
        bool becamePressed = !wasPressed && pressed;
        bool becameReleased = wasPressed && !pressed;

        if (binding.Kind is AnalogBindingKind.NativeAxis or AnalogBindingKind.GamepadAxis or AnalogBindingKind.Disabled)
        {
            _analogOneShotArmed[triggerIndex] = false;
            _activeAnalogMacros.Remove(source);
            return;
        }

        switch (binding.Kind)
        {
            case AnalogBindingKind.VirtualButton:
                _analogOneShotArmed[triggerIndex] = false;
                if (pressed)
                {
                    directButtons |= ToXInputMask(binding.TargetButton);
                }
                break;

            case AnalogBindingKind.Keyboard:
                _analogOneShotArmed[triggerIndex] = false;
                if (pressed && binding.TargetKey != VirtualKeyboardKey.None)
                {
                    AddKeyboardBinding(
                        binding.TargetKey,
                        binding.TargetModifiers,
                        desiredKeyboardKeys,
                        ref desiredKeyboardKeyCount);
                }
                break;

            case AnalogBindingKind.MouseAction:
                VirtualMouseAction action = binding.TargetMouseAction;
                if (InputMappingProfile.IsStatefulMouseButton(action))
                {
                    _analogOneShotArmed[triggerIndex] = false;
                    if (pressed)
                    {
                        AddUniqueMouseButton(desiredMouseButtons, ref desiredMouseButtonCount, action);
                    }
                }
                else
                {
                    // One-shot media/volume actions need a real release before re-arming.
                    if (becameReleased || value <= TriggerTuningMath.ThresholdCode(tuning.ReleasePercent))
                    {
                        _analogOneShotArmed[triggerIndex] = true;
                    }

                    if (becamePressed && _analogOneShotArmed[triggerIndex])
                    {
                        _mouseOutput.Pulse(action);
                        _analogOneShotArmed[triggerIndex] = false;
                    }
                }
                break;

            case AnalogBindingKind.Macro:
                _analogOneShotArmed[triggerIndex] = false;
                if (binding.MacroId is Guid macroId && _macros.TryGetValue(macroId, out MacroDefinition? macro))
                {
                    if (becamePressed)
                    {
                        HandleMacroPressed(_activeAnalogMacros, source, macro);
                    }
                    else if (becameReleased)
                    {
                        HandleMacroReleased(_activeAnalogMacros, source, macro);
                    }
                }
                break;

            case AnalogBindingKind.MouseAxis:
                // Contract validation forbids trigger -> mouse-axis mappings.
                break;

            case AnalogBindingKind.GamepadAxis:
                // Analog output is routed after discrete trigger processing.
                break;

            case AnalogBindingKind.Disabled:
                // Neutralization is handled before analog routing.
                break;
        }

        // Axis neutralization belongs to ApplyAnalogAxisMappings, before any cross-route.
    }

    private void HandleDigitalWheelBinding(
        D10InputSource source,
        InputBindingDefinition binding,
        bool pressed,
        bool wasPressed,
        bool hotUpdateEdgeBlocked,
        long nowQpc)
    {
        int index = (int)source;
        if (hotUpdateEdgeBlocked)
        {
            _digitalWheelNextRepeatQpc[index] = 0;
            return;
        }

        if (!pressed)
        {
            _digitalWheelNextRepeatQpc[index] = 0;
            return;
        }

        if (!wasPressed)
        {
            _mouseOutput.Pulse(binding.TargetMouseAction, binding.WheelStepCount);
            _digitalWheelNextRepeatQpc[index] = binding.WheelRepeatWhileHeld
                ? nowQpc + MillisecondsToQpc(binding.WheelRepeatIntervalMilliseconds)
                : 0;
            return;
        }

        if (!binding.WheelRepeatWhileHeld)
        {
            _digitalWheelNextRepeatQpc[index] = 0;
            return;
        }

        long due = _digitalWheelNextRepeatQpc[index];
        if (due <= 0)
        {
            _digitalWheelNextRepeatQpc[index] = nowQpc + MillisecondsToQpc(binding.WheelRepeatIntervalMilliseconds);
            return;
        }

        if (nowQpc < due)
        {
            return;
        }

        _mouseOutput.Pulse(binding.TargetMouseAction, binding.WheelStepCount);
        // Do not replay timer debt after a stalled report stream. One physical report may emit
        // at most one repeat pulse; the next repeat is scheduled from the current QPC.
        _digitalWheelNextRepeatQpc[index] = nowQpc + MillisecondsToQpc(binding.WheelRepeatIntervalMilliseconds);
    }

    private static void ApplyStickDirections(AnalogBindingDefinition binding, short x, short y,
        Span<VirtualKeyboardKey> keys, ref int count)
    {
        if (binding.Kind != AnalogBindingKind.StickDirections) return;
        var mapping = binding.StickDirectionMapping;
        int mask = StickDirectionMath.GetMask(x, y, mapping.ActivationThresholdPercent);
        for (int i = 0; i < 4; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            var key = mapping.Get(i);
            if (key.Key != VirtualKeyboardKey.None) AddKeyboardBinding(key.Key, key.Modifiers, keys, ref count);
        }
    }

    private static void AddKeyboardBinding(
        VirtualKeyboardKey key,
        KeyboardModifier modifiers,
        Span<VirtualKeyboardKey> desiredKeyboardKeys,
        ref int desiredKeyboardKeyCount)
    {
        if ((modifiers & KeyboardModifier.Shift) != 0)
        {
            AddUniqueKeyboardKey(
                desiredKeyboardKeys,
                ref desiredKeyboardKeyCount,
                VirtualKeyboardKey.LeftShift);
        }

        AddUniqueKeyboardKey(
            desiredKeyboardKeys,
            ref desiredKeyboardKeyCount,
            key);
    }

    private static void AddUniqueKeyboardKey(
        Span<VirtualKeyboardKey> keys,
        ref int count,
        VirtualKeyboardKey key)
    {
        for (int i = 0; i < count; i++)
        {
            if (keys[i] == key)
            {
                return;
            }
        }

        if (count < keys.Length)
        {
            keys[count++] = key;
        }
    }

    private static void AddUniqueMouseButton(
        Span<VirtualMouseAction> actions,
        ref int count,
        VirtualMouseAction action)
    {
        for (int i = 0; i < count; i++)
        {
            if (actions[i] == action)
            {
                return;
            }
        }

        if (count < actions.Length)
        {
            actions[count++] = action;
        }
    }

    private void ApplyProfileHotUpdateHandoffCore(
        bool leftTriggerBindingChanged,
        bool rightTriggerBindingChanged)
    {
        // Preserve _previousSourceMask, _triggerStates and the current aggregate
        // KeyboardOutput/MouseOutput desired state.  The next real Process() performs one
        // old-desired -> new-desired diff, which prevents an unnecessary ReleaseAll flash.
        // Active recording is rejected by UpdateProfile above. If recording has already stopped,
        // retain its final StartedQpc/events so a lost Stop response can still be recovered after
        // an unrelated Mapping hot-update; the next Start explicitly replaces that snapshot.
        _recordingPreviousSourceMask = 0;
        _macroRecording = false;
        _activeMacros.Clear();
        _activeAnalogMacros.Clear();
        _activeAngleMacros.Clear();

        if (leftTriggerBindingChanged)
        {
            // A changed one-shot trigger may arm immediately only when the last observed
            // physical hysteresis state is already neutral. If it was held, require a real
            // release before the new edge mapping can fire. This mirrors the digital
            // changed-while-held quarantine without swallowing the first legitimate press
            // after a neutral hot-update.
            _analogOneShotArmed[0] = !_triggerStates[0].Pressed;
        }
        if (rightTriggerBindingChanged)
        {
            _analogOneShotArmed[1] = !_triggerStates[1].Pressed;
        }
    }

    private static bool InputBindingsEquivalent(InputBindingDefinition left, InputBindingDefinition right) =>
        left.Source == right.Source &&
        left.Kind == right.Kind &&
        left.TargetButton == right.TargetButton &&
        left.TargetKey == right.TargetKey &&
        left.TargetModifiers == right.TargetModifiers &&
        left.TargetMouseAction == right.TargetMouseAction &&
        left.TargetTrigger == right.TargetTrigger &&
        left.MacroId == right.MacroId &&
        left.WheelStepCount == right.WheelStepCount &&
        left.WheelRepeatWhileHeld == right.WheelRepeatWhileHeld &&
        left.WheelRepeatIntervalMilliseconds == right.WheelRepeatIntervalMilliseconds;

    private static bool AnalogBindingsEquivalent(AnalogBindingDefinition left, AnalogBindingDefinition right) =>
        left.Source == right.Source &&
        left.Kind == right.Kind &&
        left.TargetButton == right.TargetButton &&
        left.TargetKey == right.TargetKey &&
        left.TargetModifiers == right.TargetModifiers &&
        left.TargetMouseAction == right.TargetMouseAction &&
        left.MacroId == right.MacroId &&
        left.TargetMouseAxis == right.TargetMouseAxis &&
        left.TargetGamepadAxis == right.TargetGamepadAxis &&
        left.SensitivityPercent == right.SensitivityPercent &&
        left.ScrollSensitivityPercent == right.ScrollSensitivityPercent &&
        left.DeadzonePercent == right.DeadzonePercent &&
        left.LowSpeedEndPercent == right.LowSpeedEndPercent &&
        left.LowSpeedGainPercent == right.LowSpeedGainPercent &&
        left.MiddleGainPercent == right.MiddleGainPercent &&
        left.HighSpeedStartPercent == right.HighSpeedStartPercent &&
        left.HighSpeedGainStepPerPercent == right.HighSpeedGainStepPerPercent &&
        left.InvertX == right.InvertX &&
        left.InvertY == right.InvertY;

    private void UpdateAnalogMouseBindingsCore()
    {
        _analogMouseOutput.UpdateBinding(
            _analogBindings[(int)AnalogInputSource.LeftStick],
            _analogBindings[(int)AnalogInputSource.RightStick]);
    }

    private static (
        InputBindingDefinition[] Bindings,
        AnalogBindingDefinition[] AnalogBindings,
        Dictionary<Guid, MacroDefinition> Macros)
        Compile(InputMappingProfile profile)
    {
        var bindings = new InputBindingDefinition[Sources.Length];
        foreach (InputBindingDefinition binding in profile.Bindings)
        {
            bindings[(int)binding.Source] = binding.Clone();
        }

        var analogBindings = new AnalogBindingDefinition[Enum.GetValues<AnalogInputSource>().Length];
        foreach (AnalogBindingDefinition binding in profile.AnalogBindings)
        {
            analogBindings[(int)binding.Source] = binding.Clone();
        }

        var macros = profile.Macros.ToDictionary(macro => macro.Id, macro => macro.Clone());
        return (bindings, analogBindings, macros);
    }

    private static ulong BuildSourceMask(ushort buttons, D10SpecialButtons special)
    {
        ulong result = 0;
        foreach (D10InputSource source in Sources)
        {
            if (IsSourcePressed(source, buttons, special))
            {
                result |= SourceBit(source);
            }
        }

        return result;
    }

    internal static bool IsSourcePressed(D10InputSource source, ushort buttons, D10SpecialButtons special) => source switch
    {
        D10InputSource.DpadUp => (buttons & 0x0001) != 0,
        D10InputSource.DpadDown => (buttons & 0x0002) != 0,
        D10InputSource.DpadLeft => (buttons & 0x0004) != 0,
        D10InputSource.DpadRight => (buttons & 0x0008) != 0,
        D10InputSource.Start => (buttons & 0x0010) != 0,
        D10InputSource.Back => (buttons & 0x0020) != 0,
        D10InputSource.LeftThumb => (buttons & 0x0040) != 0,
        D10InputSource.RightThumb => (buttons & 0x0080) != 0,
        D10InputSource.LeftShoulder => (buttons & 0x0100) != 0,
        D10InputSource.RightShoulder => (buttons & 0x0200) != 0,
        D10InputSource.A => (buttons & 0x1000) != 0,
        D10InputSource.B => (buttons & 0x2000) != 0,
        D10InputSource.X => (buttons & 0x4000) != 0,
        D10InputSource.Y => (buttons & 0x8000) != 0,
        D10InputSource.M1 => special.M1,
        D10InputSource.M2 => special.M2,
        _ => false
    };

    private const ushort ProgrammableXInputMask = 0xF3FF;

    private static ulong SourceBit(D10InputSource source) => 1UL << (int)source;

    private static long MillisecondsToQpc(int milliseconds) =>
        checked((long)Math.Ceiling(milliseconds * (double)Stopwatch.Frequency / 1000.0));

    internal static ushort ToXInputMask(VirtualGamepadButton button) => button switch
    {
        VirtualGamepadButton.DpadUp => 0x0001,
        VirtualGamepadButton.DpadDown => 0x0002,
        VirtualGamepadButton.DpadLeft => 0x0004,
        VirtualGamepadButton.DpadRight => 0x0008,
        VirtualGamepadButton.Start => 0x0010,
        VirtualGamepadButton.Back => 0x0020,
        VirtualGamepadButton.LeftThumb => 0x0040,
        VirtualGamepadButton.RightThumb => 0x0080,
        VirtualGamepadButton.LeftShoulder => 0x0100,
        VirtualGamepadButton.RightShoulder => 0x0200,
        VirtualGamepadButton.A => 0x1000,
        VirtualGamepadButton.B => 0x2000,
        VirtualGamepadButton.X => 0x4000,
        VirtualGamepadButton.Y => 0x8000,
        _ => throw new ArgumentOutOfRangeException(nameof(button), button, null)
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_gate)
        {
            ResetStateCore();
        }
        _analogMouseOutput.Dispose();
    }

    private sealed class MacroAggregate
    {
        internal ushort PressedButtons { get; private set; }
        internal bool LeftTriggerPressed { get; private set; }
        internal bool RightTriggerPressed { get; private set; }
        internal HashSet<VirtualKeyboardKey> KeyboardKeys { get; } = new();
        internal HashSet<VirtualMouseAction> MouseButtons { get; } = new();
        internal HashSet<VirtualMouseAction> MouseFunctions { get; } = new();


        internal void Include(ActiveMacro active)
        {
            PressedButtons |= active.PressedButtons;
            LeftTriggerPressed |= active.LeftTriggerPressed;
            RightTriggerPressed |= active.RightTriggerPressed;
            KeyboardKeys.UnionWith(active.KeyboardKeys);
            MouseButtons.UnionWith(active.MouseButtons);
            MouseFunctions.UnionWith(active.MouseFunctions);
        }

        internal void Clear()
        {
            PressedButtons = 0;
            LeftTriggerPressed = false;
            RightTriggerPressed = false;
            KeyboardKeys.Clear();
            MouseButtons.Clear();
            MouseFunctions.Clear();
        }
    }

    private enum MacroBoundaryAction
    {
        None,
        RestartCurrentPhase,
        SwitchToHold,
        SwitchToRelease
    }

    private sealed class ActiveMacro
    {
        private ActiveMacro(MacroDefinition definition, MacroPhase phase)
        {
            Definition = definition.Clone();
            Phase = phase;
            RefreshCurrentSteps();
        }

        internal MacroDefinition Definition { get; }
        internal MacroPhase Phase { get; private set; }
        internal IReadOnlyList<MacroStepDefinition> CurrentSteps { get; private set; } = Array.Empty<MacroStepDefinition>();
        internal int StepIndex { get; set; }
        internal long ResumeQpc { get; set; }
        internal long TimelineQpc { get; private set; }
        internal MacroBoundaryAction PendingBoundary { get; private set; }
        internal ushort PressedButtons { get; set; }
        internal bool LeftTriggerPressed { get; set; }
        internal bool RightTriggerPressed { get; set; }
        internal bool WaitingForRelease { get; set; }
        internal bool ReleaseRequested { get; set; }
        internal bool StopRequested { get; set; }
        internal HashSet<VirtualKeyboardKey> KeyboardKeys { get; } = new();
        internal HashSet<VirtualMouseAction> MouseButtons { get; } = new();
        internal HashSet<VirtualMouseAction> MouseFunctions { get; } = new();

        // KeyboardModifier.Shift is an implicit dependency of the primary key, not another
        // execution-counted key press. Track the distinct shifted primary keys that currently
        // require LeftShift so Shift+A / Shift+B can release independently without allowing
        // repeated Hold/loop execution of the same Press step to accumulate phantom owners.
        private readonly HashSet<VirtualKeyboardKey> _shiftModifierOwners = new();
        private bool _explicitLeftShiftPressed;

        internal bool HasPhase(MacroPhase phase) =>
            Definition.Steps.Any(step => step.Phase == phase);

        internal void SwitchPhase(MacroPhase phase, bool preserveHeldOutputs = false)
        {
            Phase = phase;
            StepIndex = 0;
            ResumeQpc = 0;
            TimelineQpc = 0;
            PendingBoundary = MacroBoundaryAction.None;
            WaitingForRelease = false;
            if (!preserveHeldOutputs)
            {
                ClearHeldOutputs();
            }
            RefreshCurrentSteps();
        }

        internal void ScheduleBoundary(MacroBoundaryAction action, long nowQpc)
        {
            PendingBoundary = action;
            TimelineQpc = 0;
            ResumeQpc = nowQpc + ButtonRemapEngine.MillisecondsToQpc(Definition.RepeatIntervalMilliseconds);
        }

        internal void MarkActionBoundary(long nowQpc)
        {
            TimelineQpc = nowQpc;
        }

        internal void ResetTimeline()
        {
            TimelineQpc = 0;
        }

        internal bool ScheduleTimelineDelay(long nowQpc, int delayMilliseconds)
        {
            long basisQpc = TimelineQpc > 0 ? TimelineQpc : nowQpc;
            long dueQpc = basisQpc + ButtonRemapEngine.MillisecondsToQpc(delayMilliseconds);
            TimelineQpc = dueQpc;

            if (nowQpc < dueQpc)
            {
                ResumeQpc = dueQpc;
                return true;
            }

            ResumeQpc = 0;
            return false;
        }

        internal MacroBoundaryAction ConsumePendingBoundary()
        {
            MacroBoundaryAction action = PendingBoundary;
            PendingBoundary = MacroBoundaryAction.None;
            return action;
        }

        internal void PressKeyboardStep(VirtualKeyboardKey key, KeyboardModifier modifiers)
        {
            if (key == VirtualKeyboardKey.None)
            {
                return;
            }

            KeyboardKeys.Add(key);
            if (key == VirtualKeyboardKey.LeftShift)
            {
                _explicitLeftShiftPressed = true;
            }

            if ((modifiers & KeyboardModifier.Shift) != 0)
            {
                _shiftModifierOwners.Add(key);
                KeyboardKeys.Add(VirtualKeyboardKey.LeftShift);
            }
        }

        internal void ReleaseKeyboardStep(VirtualKeyboardKey key)
        {
            if (key == VirtualKeyboardKey.None)
            {
                return;
            }

            if (key == VirtualKeyboardKey.LeftShift)
            {
                _explicitLeftShiftPressed = false;
                if (_shiftModifierOwners.Count == 0)
                {
                    KeyboardKeys.Remove(VirtualKeyboardKey.LeftShift);
                }
            }
            else
            {
                KeyboardKeys.Remove(key);
            }

            if (_shiftModifierOwners.Remove(key) && _shiftModifierOwners.Count == 0 && !_explicitLeftShiftPressed)
            {
                KeyboardKeys.Remove(VirtualKeyboardKey.LeftShift);
            }
        }

        internal void ClearHeldOutputs()
        {
            PressedButtons = 0;
            LeftTriggerPressed = false;
            RightTriggerPressed = false;
            _shiftModifierOwners.Clear();
            _explicitLeftShiftPressed = false;
            KeyboardKeys.Clear();
            MouseButtons.Clear();
            MouseFunctions.Clear();
        }

        private void RefreshCurrentSteps()
        {
            MacroStepDefinition[] phaseSteps = Definition.Steps
                .Where(step => step.Phase == Phase)
                .ToArray();
            CurrentSteps = BuildEffectiveSteps(Definition, Phase, phaseSteps);
        }

        private static IReadOnlyList<MacroStepDefinition> BuildEffectiveSteps(
            MacroDefinition definition,
            MacroPhase phase,
            IReadOnlyList<MacroStepDefinition> phaseSteps)
        {
            if (phaseSteps.Count == 0)
            {
                return Array.Empty<MacroStepDefinition>();
            }

            var effective = new List<MacroStepDefinition>(phaseSteps.Count + 8);
            var pendingDelays = new List<MacroStepDefinition>();
            bool hasPreviousAction = false;

            void FlushPendingDelays(bool beforeAction)
            {
                if (pendingDelays.Count == 0)
                {
                    if (beforeAction && hasPreviousAction && !definition.UseRecordedDelays)
                    {
                        effective.Add(new MacroStepDefinition
                        {
                            Kind = MacroStepKind.Delay,
                            Phase = phase,
                            DelayMilliseconds = definition.StandardDelayMilliseconds,
                            RecordedDelayMilliseconds = definition.StandardDelayMilliseconds,
                            IsTimingBoundary = true
                        });
                    }
                    return;
                }

                foreach (MacroStepDefinition delay in pendingDelays)
                {
                    MacroStepDefinition resolved = delay.Clone();
                    resolved.DelayMilliseconds = MacroStepDefinition.ResolveDelay(resolved.IsTimingBoundary,
                        resolved.UseStandardDelayOverride, definition.UseRecordedDelays,
                        resolved.RecordedDelayMilliseconds, definition.StandardDelayMilliseconds);
                    effective.Add(resolved);
                }
                pendingDelays.Clear();
            }

            foreach (MacroStepDefinition step in phaseSteps)
            {
                if (step.Kind == MacroStepKind.Delay)
                {
                    pendingDelays.Add(step);
                    continue;
                }

                FlushPendingDelays(beforeAction: true);
                effective.Add(step.Clone());
                hasPreviousAction = true;
            }

            FlushPendingDelays(beforeAction: false);
            return effective;
        }

        internal static ActiveMacro Start(MacroDefinition definition, MacroPhase phase) =>
            new(definition, phase);
    }

}
