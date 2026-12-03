// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

/// <summary>
/// Mouse2 continuous analog-output loop. EP81 only publishes the latest stick state;
/// this controller emits cursor/wheel output on its own fixed 1 kHz clock using real QPC dt.
/// No synthetic gamepad samples are created.
/// </summary>
internal sealed class AnalogMouseOutputController : IDisposable
{
    private const int OutputRateHz = 1000;
    private const double DefaultCursorCountsPerSecond = 1600.0;
    private const double DefaultWheelUnitsPerSecond = 1440.0; // 12 conventional 120-unit notches/s.
    private const double MaximumDtSeconds = 0.020;
    private const double InputStaleSeconds = 0.100;

    private readonly object _gate = new();
    private readonly MouseOutput _mouseOutput;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _configurationChanged = new(false);
    private readonly Task _worker;

    private readonly StickState _left = new();
    private readonly StickState _right = new();
    private double _moveRemainderX;
    private double _moveRemainderY;
    private int _previousMoveSignX;
    private int _previousMoveSignY;
    private double _wheelRemainderX;
    private double _wheelRemainderY;
    private long _configurationGeneration;
    private bool _disposed;

    internal AnalogMouseOutputController(MouseOutput mouseOutput)
    {
        _mouseOutput = mouseOutput;
        _worker = Task.Factory.StartNew(
            RunSupervised,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    internal void UpdateBinding(AnalogBindingDefinition left, AnalogBindingDefinition right)
    {
        bool changed;
        lock (_gate)
        {
            changed = !BindingsEquivalent(_left.Binding, left) || !BindingsEquivalent(_right.Binding, right);
            if (!changed)
            {
                return;
            }

            _configurationGeneration++;
            _left.Binding = left.Clone();
            _right.Binding = right.Clone();
            ClearRemaindersCore();
        }
        _configurationChanged.Set();
    }

    internal void PublishSticks(D10GamepadState physical, long qpcTicks)
    {
        lock (_gate)
        {
            _left.X = physical.LeftThumbX;
            _left.Y = physical.LeftThumbY;
            _left.QpcTicks = qpcTicks;
            _right.X = physical.RightThumbX;
            _right.Y = physical.RightThumbY;
            _right.QpcTicks = qpcTicks;
        }
    }

    internal void Reset()
    {
        lock (_gate)
        {
            _configurationGeneration++;
            _left.X = 0;
            _left.Y = 0;
            _left.QpcTicks = 0;
            _right.X = 0;
            _right.Y = 0;
            _right.QpcTicks = 0;
            ClearRemaindersCore();
        }
        _configurationChanged.Set();
    }

    private void RunSupervised()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                RunUntilStoppedOrFaulted();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Mouse2 is optional, but the 1 kHz worker is still lifecycle-owned. A timer or
                // SendInput-path fault degrades only this output plane and is retried instead of
                // leaving a permanently completed worker behind a live mapping engine.
                lock (_gate)
                {
                    ClearRemaindersCore();
                }
                _configurationChanged.WaitOne(1000);
            }
        }
    }

    private void RunUntilStoppedOrFaulted()
    {
        HighResolutionSlotTimer? timer = null;
        try
        {
            timer = HighResolutionSlotTimer.Create();
            long epochQpc = Stopwatch.GetTimestamp();
            long slotIndex = 1;
            long previousTickQpc = epochQpc;

            while (!_stop.IsCancellationRequested)
            {
                if (!HasActiveBinding())
                {
                    _configurationChanged.WaitOne(100);
                    epochQpc = Stopwatch.GetTimestamp();
                    previousTickQpc = epochQpc;
                    slotIndex = 1;
                    continue;
                }

                long scheduledQpc = epochQpc + (long)(((Int128)slotIndex * Stopwatch.Frequency) / OutputRateHz);
                long nowQpc = Stopwatch.GetTimestamp();
                while (scheduledQpc <= nowQpc && !_stop.IsCancellationRequested)
                {
                    slotIndex++;
                    scheduledQpc = epochQpc + (long)(((Int128)slotIndex * Stopwatch.Frequency) / OutputRateHz);
                    nowQpc = Stopwatch.GetTimestamp();
                }

                timer.WaitUntilQpc(scheduledQpc, _stop.Token);
                long tickQpc = Stopwatch.GetTimestamp();
                double dt = (tickQpc - previousTickQpc) / (double)Stopwatch.Frequency;
                previousTickQpc = tickQpc;
                slotIndex++;

                if (dt <= 0)
                {
                    dt = 1.0 / OutputRateHz;
                }
                dt = Math.Min(dt, MaximumDtSeconds);
                EmitTick(tickQpc, dt);
            }
        }
        finally
        {
            timer?.Dispose();
        }
    }

    private bool HasActiveBinding()
    {
        lock (_gate)
        {
            return IsMouseAxis(_left.Binding) || IsMouseAxis(_right.Binding);
        }
    }

    private void EmitTick(long nowQpc, double dt)
    {
        AnalogBindingDefinition leftBinding;
        AnalogBindingDefinition rightBinding;
        short lx;
        short ly;
        short rx;
        short ry;
        long leftQpc;
        long rightQpc;
        long configurationGeneration;

        lock (_gate)
        {
            leftBinding = _left.Binding.Clone();
            rightBinding = _right.Binding.Clone();
            lx = _left.X;
            ly = _left.Y;
            rx = _right.X;
            ry = _right.Y;
            leftQpc = _left.QpcTicks;
            rightQpc = _right.QpcTicks;
            configurationGeneration = _configurationGeneration;
        }

        double moveX = 0;
        double moveY = 0;
        double wheelX = 0;
        double wheelY = 0;
        bool anyMove = false;
        bool anyWheel = false;

        AccumulateBinding(leftBinding, lx, ly, leftQpc, nowQpc, ref moveX, ref moveY, ref wheelX, ref wheelY, ref anyMove, ref anyWheel);
        AccumulateBinding(rightBinding, rx, ry, rightQpc, nowQpc, ref moveX, ref moveY, ref wheelX, ref wheelY, ref anyMove, ref anyWheel);

        int dx = 0;
        int dy = 0;
        int wheelHorizontal = 0;
        int wheelVertical = 0;

        lock (_gate)
        {
            // The snapshot was computed outside the lock, but old-generation output must never
            // cross a completed UpdateBinding()/Reset().  Re-check while holding the same gate
            // that serializes configuration changes, then keep the gate through SendInput.
            if (configurationGeneration != _configurationGeneration)
            {
                return;
            }

            // MouseControl retained integrator C: symmetric round-to-nearest plus per-axis
            // remainder clear on zero velocity or a real direction reversal. This removes the
            // first-count/reversal carry that the Mouse2 latency probes isolated.
            dx = IntegrateMoveAxisC(ref _moveRemainderX, ref _previousMoveSignX, moveX, dt);
            dy = IntegrateMoveAxisC(ref _moveRemainderY, ref _previousMoveSignY, moveY, dt);

            if (anyWheel)
            {
                // RawWheelTest1: preserve the tested high-resolution analog-wheel behavior.
                // Stick magnitude remains a continuous velocity; only the unsent sub-1-unit
                // local fraction stays private. Integer wheel units are exposed immediately
                // through SendInput. There is deliberately no 60/120 target-side quantization,
                // no release settle, and no correction of already-sent units because real
                // Windows controls use incompatible wheel-consumption models.
                wheelHorizontal = IntegrateWheelHighResolutionAxis(ref _wheelRemainderX, wheelX, dt);
                wheelVertical = IntegrateWheelHighResolutionAxis(ref _wheelRemainderY, wheelY, dt);
            }
            else
            {
                _wheelRemainderX = 0;
                _wheelRemainderY = 0;
            }

            if (dx != 0 || dy != 0)
            {
                _mouseOutput.MoveRelative(dx, dy);
            }
            if (wheelVertical != 0)
            {
                _mouseOutput.ScrollDelta(wheelVertical, horizontal: false);
            }
            if (wheelHorizontal != 0)
            {
                _mouseOutput.ScrollDelta(wheelHorizontal, horizontal: true);
            }
        }
    }

    private static void AccumulateBinding(
        AnalogBindingDefinition binding,
        short rawX,
        short rawY,
        long sampleQpc,
        long nowQpc,
        ref double moveX,
        ref double moveY,
        ref double wheelX,
        ref double wheelY,
        ref bool anyMove,
        ref bool anyWheel)
    {
        if (!IsMouseAxis(binding) || sampleQpc <= 0)
        {
            return;
        }

        double ageSeconds = (nowQpc - sampleQpc) / (double)Stopwatch.Frequency;
        if (ageSeconds > InputStaleSeconds)
        {
            return;
        }

        (double x, double y) = ApplyRadialDeadzone(rawX, rawY, binding.DeadzonePercent / 100.0);
        if (binding.InvertX)
        {
            x = -x;
        }
        if (binding.InvertY)
        {
            y = -y;
        }

        if (binding.TargetMouseAxis == AnalogMouseAxisAction.MouseControl)
        {
            (x, y) = ApplyMouseResponseCurve(x, y, binding);
        }

        // CurveGUI sensitivity scale: new 100% intentionally equals the previous 150%.
        // Curve shape remains normalized and independent; this is only the final global speed scale.
        double mouseScale = 1.5 * Math.Clamp(binding.SensitivityPercent, 10, 300) / 100.0;
        double scrollScale = Math.Clamp(binding.ScrollSensitivityPercent, 10, 300) / 100.0;
        switch (binding.TargetMouseAxis)
        {
            case AnalogMouseAxisAction.MouseControl:
                moveX += x * DefaultCursorCountsPerSecond * mouseScale;
                moveY += -y * DefaultCursorCountsPerSecond * mouseScale;
                anyMove |= x != 0 || y != 0;
                break;

            case AnalogMouseAxisAction.VerticalScroll:
                wheelY += y * DefaultWheelUnitsPerSecond * scrollScale;
                anyWheel |= y != 0;
                break;

            case AnalogMouseAxisAction.HorizontalScroll:
                wheelX += x * DefaultWheelUnitsPerSecond * scrollScale;
                anyWheel |= x != 0;
                break;

            case AnalogMouseAxisAction.FourWayScroll:
                (double fourWayX, double fourWayY) = MapFourWayScroll(x, y);
                wheelX += fourWayX * DefaultWheelUnitsPerSecond * scrollScale;
                wheelY += fourWayY * DefaultWheelUnitsPerSecond * scrollScale;
                bool fourWayActive = fourWayX != 0 || fourWayY != 0;
                anyWheel |= fourWayActive;
                break;
        }
    }

    private static (double X, double Y) ApplyMouseResponseCurve(
        double x,
        double y,
        AnalogBindingDefinition binding)
    {
        double radius = Math.Sqrt((x * x) + (y * y));
        if (radius <= double.Epsilon)
        {
            return (0, 0);
        }

        double shapedRadius = ApplyThreeStageCurve(Math.Min(1.0, radius), binding);
        double scale = shapedRadius / radius;
        return (x * scale, y * scale);
    }

    // Final MouseControl structure from the V0.10-V0.16 probe line:
    //   low-speed linear precision zone
    //   -> fixed 2% transfer-rate establishment
    //   -> long constant middle transfer zone
    //   -> tail whose transfer gain increases linearly with physical stick travel.
    // The curve may intentionally exceed 1.0 because it scales cursor velocity, not a virtual axis.
    private static double ApplyThreeStageCurve(double radius, AnalogBindingDefinition binding)
    {
        if (radius <= 0.0)
        {
            return 0.0;
        }

        double lowEnd = Math.Clamp(binding.LowSpeedEndPercent, 0, 70) / 100.0;
        double lowGain = Math.Clamp(binding.LowSpeedGainPercent, 20, 120) / 100.0;
        double middleGain = Math.Clamp(
            binding.MiddleGainPercent,
            Math.Max(50.0, binding.LowSpeedGainPercent),
            200.0) / 100.0;
        double tailStart = Math.Clamp(
            binding.HighSpeedStartPercent,
            Math.Max(50, binding.LowSpeedEndPercent + 10),
            100) / 100.0;
        double tailGainStep = Math.Clamp(binding.HighSpeedGainStepPerPercent, 0.0, 0.100);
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

        double afterEntry = startValue +
                            (usableEntryWidth * (lowGain + middleGain) * 0.5);
        double entryEnd = lowEnd + usableEntryWidth;
        if (radius <= tailStart)
        {
            return afterEntry + (middleGain * Math.Max(0.0, radius - entryEnd));
        }

        double tailStartValue = afterEntry +
                                (middleGain * Math.Max(0.0, tailStart - entryEnd));
        double tailX = radius - tailStart;
        double gainSlopePerRadius = tailGainStep * 100.0;
        return tailStartValue +
               (middleGain * tailX) +
               (0.5 * gainSlopePerRadius * tailX * tailX);
    }

    private static int IntegrateMoveAxisC(
        ref double remainder,
        ref int previousSign,
        double velocity,
        double dt)
    {
        if (Math.Abs(velocity) <= double.Epsilon)
        {
            remainder = 0;
            previousSign = 0;
            return 0;
        }

        int currentSign = Math.Sign(velocity);
        if (previousSign != 0 && previousSign != currentSign)
        {
            remainder = 0;
        }
        previousSign = currentSign;

        remainder += velocity * dt;
        int emitted = (int)Math.Round(remainder, MidpointRounding.AwayFromZero);
        remainder -= emitted;
        return emitted;
    }

    private static int IntegrateWheelHighResolutionAxis(ref double remainder, double velocity, double dt)
    {
        // Matches the user-validated ContinuousRaw probe behavior exactly:
        // - zero velocity discards only the unsent sub-1-unit local fraction;
        // - a true direction reversal discards only an opposite-signed local fraction;
        // - every complete integer wheel unit is emitted immediately;
        // - already-sent wheel units are never settled, retracted, or forced to 60/120.
        if (Math.Abs(velocity) <= double.Epsilon)
        {
            remainder = 0;
            return 0;
        }

        int currentSign = Math.Sign(velocity);
        if (remainder != 0.0 && Math.Sign(remainder) != currentSign)
        {
            remainder = 0;
        }

        remainder += velocity * dt;
        int emitted = (int)Math.Truncate(remainder);
        remainder -= emitted;
        return emitted;
    }

    private static (double X, double Y) MapFourWayScroll(double x, double y)
    {
        double radius = Math.Sqrt((x * x) + (y * y));
        if (radius <= double.Epsilon)
        {
            return (0, 0);
        }

        // Four mutually-exclusive 90-degree sectors. Angle chooses exactly one wheel axis;
        // radial magnitude alone controls speed. Exact 45/135/225/315-degree boundaries
        // belong to the vertical sectors by the >= rule, so a single tick can never emit
        // both WHEEL and HWHEEL from one FourWayScroll binding.
        if (Math.Abs(y) >= Math.Abs(x))
        {
            return (0, Math.CopySign(radius, y));
        }

        return (Math.CopySign(radius, x), 0);
    }

    private static (double X, double Y) ApplyRadialDeadzone(short rawX, short rawY, double deadzone)
    {
        double x = rawX < 0 ? rawX / 32768.0 : rawX / 32767.0;
        double y = rawY < 0 ? rawY / 32768.0 : rawY / 32767.0;
        double radius = Math.Sqrt((x * x) + (y * y));
        if (radius <= deadzone || radius <= double.Epsilon)
        {
            return (0, 0);
        }

        double clampedRadius = Math.Min(1.0, radius);
        double remappedRadius = (clampedRadius - deadzone) / Math.Max(0.0001, 1.0 - deadzone);
        double directionX = x / radius;
        double directionY = y / radius;
        return (directionX * remappedRadius, directionY * remappedRadius);
    }

    private static bool BindingsEquivalent(AnalogBindingDefinition left, AnalogBindingDefinition right) =>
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

    private static bool IsMouseAxis(AnalogBindingDefinition binding) =>
        binding.Kind == AnalogBindingKind.MouseAxis &&
        binding.TargetMouseAxis != AnalogMouseAxisAction.None;

    private void ClearRemaindersCore()
    {
        _moveRemainderX = 0;
        _moveRemainderY = 0;
        _previousMoveSignX = 0;
        _previousMoveSignY = 0;
        _wheelRemainderX = 0;
        _wheelRemainderY = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        _configurationChanged.Set();
        try { _worker.GetAwaiter().GetResult(); } catch { }
        _configurationChanged.Dispose();
        _stop.Dispose();
    }

    private sealed class StickState
    {
        internal AnalogBindingDefinition Binding { get; set; } = new();
        internal short X { get; set; }
        internal short Y { get; set; }
        internal long QpcTicks { get; set; }
    }
}
