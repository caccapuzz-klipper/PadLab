// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public enum MotionOutputMode { Tilt = 0, Mouse = 1, GyroStick = 2 }

public readonly record struct MotionAngleBinding(InputBindingKind Kind, int Target, int Degrees, Guid? MacroId = null)
{
    public static MotionAngleBinding Unbound => new(InputBindingKind.Disabled, 0, 15);
    public void Validate()
    {
        if (Degrees is < 5 or > 60 || (Kind != InputBindingKind.Macro && MacroId.HasValue) || !(Kind switch
        {
            InputBindingKind.Disabled => Target == 0,
            InputBindingKind.Macro => Target == 0 && MacroId is Guid id && id != Guid.Empty,
            InputBindingKind.Keyboard => Target != 0 && Enum.IsDefined((VirtualKeyboardKey)Target),
            InputBindingKind.Mouse => InputMappingProfile.IsStatefulMouseButton((VirtualMouseAction)Target),
            InputBindingKind.VirtualButton => Enum.IsDefined((VirtualGamepadButton)Target),
            _ => false
        })) throw new InvalidOperationException("体感按键目标或角度无效。");
    }
}

public sealed record MotionAngleSettings
{
    public bool Enabled { get; init; }
    public bool Hold { get; init; }
    public int ActivationInput { get; init; } = 16;
    public int TriggerThresholdPercent { get; init; } = 15;
    public MotionAngleBinding Left { get; init; } = MotionAngleBinding.Unbound;
    public MotionAngleBinding Right { get; init; } = MotionAngleBinding.Unbound;
    public MotionAngleBinding Forward { get; init; } = MotionAngleBinding.Unbound;
    public MotionAngleBinding Back { get; init; } = MotionAngleBinding.Unbound;
    public MotionAngleBinding Get(int direction) => direction switch { 0 => Left, 1 => Right, 2 => Forward, _ => Back };
    public MotionAngleSettings WithDirection(int direction, MotionAngleBinding value) => direction switch
    { 0 => this with { Left = value }, 1 => this with { Right = value }, 2 => this with { Forward = value }, _ => this with { Back = value } };
    public MotionAngleSettings WithoutMissingMacros(InputMappingProfile mapping)
    {
        MotionAngleSettings result = this;
        for (int i = 0; i < 4; i++)
        {
            MotionAngleBinding binding = result.Get(i);
            if (binding.Kind == InputBindingKind.Macro && !mapping.Macros.Any(m => m.Id == binding.MacroId))
                result = result.WithDirection(i, new MotionAngleBinding(InputBindingKind.Disabled, 0, binding.Degrees));
        }
        return result;
    }
    public bool HasOutput() => Enabled && (Left.Kind != InputBindingKind.Disabled || Right.Kind != InputBindingKind.Disabled || Forward.Kind != InputBindingKind.Disabled || Back.Kind != InputBindingKind.Disabled);
    public void Validate()
    {
        if (ActivationInput is < 0 or > 17 || TriggerThresholdPercent is < 1 or > 100)
            throw new InvalidOperationException("体感按键激活参数无效。");
        Left.Validate(); Right.Validate(); Forward.Validate(); Back.Validate();
    }
}

public sealed class MotionProfile
{
    public int SchemaVersion { get; set; } = 9;
    public MotionAngleSettings AngleBindings { get; set; } = new();
    // Legacy JSON flag, projected from the single mode; write before the canonical mode.
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)]
    public bool MouseMotionMode
    {
        get => MotionMode == MotionOutputMode.Mouse;
        set { if (value) MotionMode = MotionOutputMode.Mouse; else if (MouseMotionMode) MotionMode = MotionOutputMode.Tilt; }
    }
    public MotionOutputMode MotionMode { get; set; }
    public int TiltActivationMode { get; set; }
    public int TiltActivationInput { get; set; } = 16;
    public int TiltTriggerThresholdPercent { get; set; } = 15;
    public int TiltSecondaryActivationInput { get; set; } = -1;
    public int TiltSecondaryTriggerThresholdPercent { get; set; } = 15;
    public bool TiltKeepMappedStick { get; set; } = false;
    public int MouseStickMask { get; set; } = 0; // 0 none, 1 left, 2 right, 3 both
    public int MouseMotionSpace { get; set; } = 2; // 0 local, 1 world, 2 player
    public double MouseMotionSensitivityX { get; set; } = 10.0;
    public double MouseMotionSensitivityY { get; set; } = 10.0;
    public bool MouseMotionInvertX { get; set; } = false;
    public bool MouseMotionInvertY { get; set; } = false;
    public int MouseActivationMode { get; set; } // 0 global, 1 hold enable, 2 hold pause, 3 toggle
    public int MouseActivationInput { get; set; } = 16; // D10InputSource 0..15, LT=16, RT=17
    public int MouseTriggerThresholdPercent { get; set; } = 15;
    public int MouseSecondaryActivationInput { get; set; } = -1;
    public int MouseSecondaryTriggerThresholdPercent { get; set; } = 15;
    public bool MouseHorizontalEnabled { get; set; } = true;
    public bool MouseVerticalEnabled { get; set; } = true;
    public double MouseLowSpeedCutoff { get; set; } = 0.5;
    public bool MouseAccelerationEnabled { get; set; } = false;
    public double MouseAccelerationStartDps { get; set; } = 30;
    public double MouseAccelerationEndDps { get; set; } = 180;
    public double MouseAccelerationMultiplier { get; set; } = 2;
    public bool MouseTemporaryMultiplierEnabled { get; set; } = false;
    public int MouseTemporaryMultiplierInput { get; set; } = 16;
    public double MouseTemporaryMultiplier { get; set; } = 0.5;
    public int MouseTemporaryTriggerThresholdPercent { get; set; } = 15;
    public int GyroStickSpace { get; set; } = 2; // 0 local, 1 world, 2 player
    public double GyroStickFullScaleX { get; set; } = 180.0;
    public double GyroStickFullScaleY { get; set; } = 180.0;
    public bool GyroStickInvertX { get; set; } = false;
    public bool GyroStickInvertY { get; set; } = false;
    public int GyroStickActivationMode { get; set; } // 0 global, 1 hold enable, 2 hold pause, 3 toggle
    public int GyroStickActivationInput { get; set; } = 16; // D10InputSource 0..15, LT=16, RT=17
    public int GyroStickTriggerThresholdPercent { get; set; } = 15;
    public int GyroStickSecondaryActivationInput { get; set; } = -1;
    public int GyroStickSecondaryTriggerThresholdPercent { get; set; } = 15;
    public bool GyroStickHorizontalEnabled { get; set; } = true;
    public bool GyroStickVerticalEnabled { get; set; } = true;
    public double GyroStickLowSpeedCutoff { get; set; } = 0.5;
    public bool GyroStickAccelerationEnabled { get; set; } = false;
    public double GyroStickAccelerationStartDps { get; set; } = 30;
    public double GyroStickAccelerationEndDps { get; set; } = 180;
    public double GyroStickAccelerationMultiplier { get; set; } = 2;
    public bool GyroStickTemporaryMultiplierEnabled { get; set; } = false;
    public int GyroStickTemporaryMultiplierInput { get; set; } = 16;
    public double GyroStickTemporaryMultiplier { get; set; } = 0.5;
    public int GyroStickTemporaryTriggerThresholdPercent { get; set; } = 15;
    public bool GyroStickRightStick { get; set; } = true;
    public bool GyroStickKeepMappedStick { get; set; } = true;
    public double GyroStickZeroDps { get; set; } = 0;
    public double GyroStickInnerPercent { get; set; } = 0;
    public double GyroStickOuterPercent { get; set; } = 0;
    public double GyroStickPower { get; set; } = 1;
    public bool TiltRightStick { get; set; } = false;
    public bool TiltHorizontalEnabled { get; set; } = true;
    public bool TiltVerticalEnabled { get; set; } = false;
    public bool TiltHorizontalInverted { get; set; } = false;
    public bool TiltVerticalInverted { get; set; } = false;
    public double VerticalFullScaleDegrees { get; set; } = 35.0;
    public double VerticalDeadzoneDegrees { get; set; } = 0.0;
    public bool VerticalMidRangeBoostEnabled { get; set; } = false;
    public double VerticalMidRangeBoostStartDegrees { get; set; } = 0.0;
    public double VerticalMidRangeBoostStrength { get; set; } = 0.08;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Steering Baseline V1";
    public bool Enabled { get; set; } = true;

    // Current accepted steering baseline.
    public double FullScaleDegrees { get; set; } = 35.0;
    public double DeadzoneDegrees { get; set; } = 0.0;
    public double FilterTauSeconds { get; set; } = 0.20;
    public double GyroCountsPerDps { get; set; } = 16.0;

    // VelocityLead remains the successful motion-intent layer from P0.3.
    public bool VelocityLeadEnabled { get; set; } = true;
    public double VelocityLeadTimeSeconds { get; set; } = 0.08;
    public double VelocityLeadMaximumDegrees { get; set; } = 4.0;
    public double VelocityLeadSmoothingSeconds { get; set; } = 0.04;
    public double VelocityLeadDeadbandDps { get; set; } = 2.0;
    public double VelocityLeadEnterThresholdDps { get; set; } = 4.0;
    public double VelocityLeadExitThresholdDps { get; set; } = 2.0;

    // P0.6 TrajectoryGate: evaluate continuity rather than relying on a fixed absolute rate.
    public bool TrajectoryGateEnabled { get; set; } = true;
    public double TrajectoryResidualThresholdDps { get; set; } = 85.0;
    public double TrajectoryContinuationRatio { get; set; } = 0.30;

    // P0.6 VibrationGuard: preserve the low-frequency hand motion and reduce only the
    // high-frequency residual, with stronger attenuation in the VelocityLead path.
    public bool VibrationGuardEnabled { get; set; } = true;
    public double VibrationReferenceTauSeconds { get; set; } = 0.025;
    public double VibrationRmsTauSeconds { get; set; } = 0.120;
    public double VibrationStartRmsDps { get; set; } = 6.0;
    public double VibrationFullRmsDps { get; set; } = 18.0;
    public double VibrationBaseMinimumGain { get; set; } = 0.75;
    public double VibrationLeadMinimumGain { get; set; } = 0.45;

    // P0U user-mode safety thresholds. These values now drive the actual runtime.
    public int Ep81NeutralTimeoutMs { get; set; } = 100;
    public int Ep83MotionFallbackTimeoutMs { get; set; } = 200;

    // Per-profile accelerometer calibration. The defaults preserve Steering Baseline V1,
    // while allowing another physical D10 to carry its own six-face calibration in JSON.
    public double AccelOffsetX { get; set; } = 466.0;
    public double AccelOffsetY { get; set; } = 1371.0;
    public double AccelOffsetZ { get; set; } = -408.0;
    public double AccelScaleX { get; set; } = 4165.0;
    public double AccelScaleY { get; set; } = 4217.0;
    public double AccelScaleZ { get; set; } = 4356.0;

    // P0.7 MidRangeBoost: preserve the accepted center response and add a smooth,
    // monotonic shoulder in the middle of the physical steering range.
    public string OutputCurve { get; set; } = "MidRangeBoost";
    public bool MidRangeBoostEnabled { get; set; } = true;
    public double MidRangeBoostStartDegrees { get; set; } = 7.0;
    public double MidRangeBoostStrength { get; set; } = 0.08;
    public double OutputLimit { get; set; } = 1.0;
    public int? QuickSlot { get; set; }
    public List<string> AssociatedProcesses { get; set; } = new();
    public double CenterCalibrationSeconds { get; set; } = 3.0;

    // P0.8 wireless EP0 budget. The formal GUI freezes the validated 198/132 (3:2) allocation.
    // These fields remain in the profile/IPC contract for backward compatibility and hidden
    // developer diagnostics; normal profiles are normalized back to the formal allocation.
    // When motion input is disabled, C0/5C automatically consumes the full 330 Hz budget.
    public bool MotionInputEnabled { get; set; } = false;
    public int WirelessEp0BudgetHz { get; set; } = WirelessReportRatePolicy.TotalBudgetHz;
    public int WirelessMotionRateHz { get; set; } = WirelessReportRatePolicy.FormalMotionRateHz;
    public int WirelessSpecialRateHz { get; set; } = WirelessReportRatePolicy.FormalSpecialRateHz;

    // Existing acceleration and hard-safety guards remain active.
    public double AccelMagnitudeMinG { get; set; } = 0.55;
    public double AccelMagnitudeMaxG { get; set; } = 1.60;
    public double AccelSingleFrameJumpDegrees { get; set; } = 20.0;
    public double AccelInnovationGateDegrees { get; set; } = 15.0;
    public double MaximumGyroRateDps { get; set; } = 600.0;
    public double MaximumSampleDeltaSeconds { get; set; } = 0.025;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset ModifiedAt { get; set; } = DateTimeOffset.Now;

    // Keep the property initializer for legacy JSON without tilt fields.
    public static MotionProfile CreateDefault() => new()
    {
        TiltHorizontalEnabled = false,
        MidRangeBoostEnabled = false,
        MidRangeBoostStartDegrees = 0.0,
        OutputCurve = "Linear"
    };

    public MotionProfile CloneValidated()
    {
        Validate();
        return new MotionProfile
        {
            SchemaVersion = 9,
            AngleBindings = AngleBindings,
            MotionMode = MotionMode,
            TiltActivationMode = TiltActivationMode,
            TiltActivationInput = TiltActivationInput,
            TiltTriggerThresholdPercent = TiltTriggerThresholdPercent,
            TiltSecondaryActivationInput = TiltSecondaryActivationInput,
            TiltSecondaryTriggerThresholdPercent = TiltSecondaryTriggerThresholdPercent,
            GyroStickSpace = GyroStickSpace,
            GyroStickFullScaleX = GyroStickFullScaleX,
            GyroStickFullScaleY = GyroStickFullScaleY,
            GyroStickInvertX = GyroStickInvertX,
            GyroStickInvertY = GyroStickInvertY,
            GyroStickActivationMode = GyroStickActivationMode,
            GyroStickActivationInput = GyroStickActivationInput,
            GyroStickTriggerThresholdPercent = GyroStickTriggerThresholdPercent,
            GyroStickSecondaryActivationInput = GyroStickSecondaryActivationInput,
            GyroStickSecondaryTriggerThresholdPercent = GyroStickSecondaryTriggerThresholdPercent,
            GyroStickHorizontalEnabled = GyroStickHorizontalEnabled,
            GyroStickVerticalEnabled = GyroStickVerticalEnabled,
            GyroStickLowSpeedCutoff = GyroStickLowSpeedCutoff,
            GyroStickAccelerationEnabled = GyroStickAccelerationEnabled,
            GyroStickAccelerationStartDps = GyroStickAccelerationStartDps,
            GyroStickAccelerationEndDps = GyroStickAccelerationEndDps,
            GyroStickAccelerationMultiplier = GyroStickAccelerationMultiplier,
            GyroStickTemporaryMultiplierEnabled = GyroStickTemporaryMultiplierEnabled,
            GyroStickTemporaryMultiplierInput = GyroStickTemporaryMultiplierInput,
            GyroStickTemporaryMultiplier = GyroStickTemporaryMultiplier,
            GyroStickTemporaryTriggerThresholdPercent = GyroStickTemporaryTriggerThresholdPercent,
            GyroStickRightStick = GyroStickRightStick,
            GyroStickKeepMappedStick = GyroStickKeepMappedStick,
            GyroStickZeroDps = GyroStickZeroDps,
            GyroStickInnerPercent = GyroStickInnerPercent,
            GyroStickOuterPercent = GyroStickOuterPercent,
            GyroStickPower = GyroStickPower,
            TiltKeepMappedStick = TiltKeepMappedStick,
            MouseStickMask = MouseStickMask,
            MouseMotionSpace = MouseMotionSpace,
            MouseMotionSensitivityX = MouseMotionSensitivityX,
            MouseMotionSensitivityY = MouseMotionSensitivityY,
            MouseMotionInvertX = MouseMotionInvertX,
            MouseMotionInvertY = MouseMotionInvertY,
            MouseActivationMode = MouseActivationMode,
            MouseActivationInput = MouseActivationInput,
            MouseTriggerThresholdPercent = MouseTriggerThresholdPercent,
            MouseSecondaryActivationInput = MouseSecondaryActivationInput,
            MouseSecondaryTriggerThresholdPercent = MouseSecondaryTriggerThresholdPercent,
            MouseHorizontalEnabled = MouseHorizontalEnabled,
            MouseVerticalEnabled = MouseVerticalEnabled,
            MouseLowSpeedCutoff = MouseLowSpeedCutoff,
            MouseAccelerationEnabled = MouseAccelerationEnabled,
            MouseAccelerationStartDps = MouseAccelerationStartDps,
            MouseAccelerationEndDps = MouseAccelerationEndDps,
            MouseAccelerationMultiplier = MouseAccelerationMultiplier,
            MouseTemporaryMultiplierEnabled = MouseTemporaryMultiplierEnabled,
            MouseTemporaryMultiplierInput = MouseTemporaryMultiplierInput,
            MouseTemporaryMultiplier = MouseTemporaryMultiplier,
            MouseTemporaryTriggerThresholdPercent = MouseTemporaryTriggerThresholdPercent,
            TiltRightStick = TiltRightStick,
            TiltHorizontalEnabled = TiltHorizontalEnabled,
            TiltVerticalEnabled = TiltVerticalEnabled,
            TiltHorizontalInverted = TiltHorizontalInverted,
            TiltVerticalInverted = TiltVerticalInverted,
            VerticalFullScaleDegrees = VerticalFullScaleDegrees,
            VerticalDeadzoneDegrees = VerticalDeadzoneDegrees,
            VerticalMidRangeBoostEnabled = VerticalMidRangeBoostEnabled,
            VerticalMidRangeBoostStartDegrees = VerticalMidRangeBoostStartDegrees,
            VerticalMidRangeBoostStrength = VerticalMidRangeBoostStrength,

            Id = Id,
            Name = Name,
            Enabled = Enabled,
            FullScaleDegrees = FullScaleDegrees,
            DeadzoneDegrees = DeadzoneDegrees,
            FilterTauSeconds = FilterTauSeconds,
            GyroCountsPerDps = GyroCountsPerDps,
            VelocityLeadEnabled = VelocityLeadEnabled,
            VelocityLeadTimeSeconds = VelocityLeadTimeSeconds,
            VelocityLeadMaximumDegrees = VelocityLeadMaximumDegrees,
            VelocityLeadSmoothingSeconds = VelocityLeadSmoothingSeconds,
            VelocityLeadDeadbandDps = VelocityLeadDeadbandDps,
            VelocityLeadEnterThresholdDps = VelocityLeadEnterThresholdDps,
            VelocityLeadExitThresholdDps = VelocityLeadExitThresholdDps,
            TrajectoryGateEnabled = TrajectoryGateEnabled,
            TrajectoryResidualThresholdDps = TrajectoryResidualThresholdDps,
            TrajectoryContinuationRatio = TrajectoryContinuationRatio,
            VibrationGuardEnabled = VibrationGuardEnabled,
            VibrationReferenceTauSeconds = VibrationReferenceTauSeconds,
            VibrationRmsTauSeconds = VibrationRmsTauSeconds,
            VibrationStartRmsDps = VibrationStartRmsDps,
            VibrationFullRmsDps = VibrationFullRmsDps,
            VibrationBaseMinimumGain = VibrationBaseMinimumGain,
            VibrationLeadMinimumGain = VibrationLeadMinimumGain,
            Ep81NeutralTimeoutMs = Ep81NeutralTimeoutMs,
            Ep83MotionFallbackTimeoutMs = Ep83MotionFallbackTimeoutMs,
            AccelOffsetX = AccelOffsetX,
            AccelOffsetY = AccelOffsetY,
            AccelOffsetZ = AccelOffsetZ,
            AccelScaleX = AccelScaleX,
            AccelScaleY = AccelScaleY,
            AccelScaleZ = AccelScaleZ,
            OutputCurve = OutputCurve,
            MidRangeBoostEnabled = MidRangeBoostEnabled,
            MidRangeBoostStartDegrees = MidRangeBoostStartDegrees,
            MidRangeBoostStrength = MidRangeBoostStrength,
            OutputLimit = OutputLimit,
            QuickSlot = QuickSlot,
            AssociatedProcesses = new List<string>(AssociatedProcesses),
            CenterCalibrationSeconds = CenterCalibrationSeconds,
            MotionInputEnabled = MotionInputEnabled,
            WirelessEp0BudgetHz = WirelessEp0BudgetHz,
            WirelessMotionRateHz = WirelessMotionRateHz,
            WirelessSpecialRateHz = WirelessSpecialRateHz,
            AccelMagnitudeMinG = AccelMagnitudeMinG,
            AccelMagnitudeMaxG = AccelMagnitudeMaxG,
            AccelSingleFrameJumpDegrees = AccelSingleFrameJumpDegrees,
            AccelInnovationGateDegrees = AccelInnovationGateDegrees,
            MaximumGyroRateDps = MaximumGyroRateDps,
            MaximumSampleDeltaSeconds = MaximumSampleDeltaSeconds,
            CreatedAt = CreatedAt,
            ModifiedAt = ModifiedAt
        };
    }

    public void Validate()
    {
        (AngleBindings ?? throw new InvalidOperationException("体感按键配置缺失。")).Validate();
        if (!double.IsFinite(MouseLowSpeedCutoff) || MouseLowSpeedCutoff < 0 || MouseLowSpeedCutoff > 2)
            throw new MotionNumericValidationException(nameof(MouseLowSpeedCutoff), "低速稳定度须在0至2之间。");
        if (!double.IsFinite(MouseAccelerationStartDps) || MouseAccelerationStartDps < 0 || MouseAccelerationStartDps >= MouseAccelerationEndDps)
            throw new MotionNumericValidationException(nameof(MouseAccelerationStartDps), "加速起点须小于终点且不小于0。");
        if (!double.IsFinite(MouseAccelerationEndDps) || MouseAccelerationEndDps <= MouseAccelerationStartDps || MouseAccelerationEndDps > 300)
            throw new MotionNumericValidationException(nameof(MouseAccelerationEndDps), "加速终点须大于起点且不超过300。");
        if (!double.IsFinite(MouseAccelerationMultiplier) || MouseAccelerationMultiplier < 1 || MouseAccelerationMultiplier > 4)
            throw new MotionNumericValidationException(nameof(MouseAccelerationMultiplier), "加速倍率须在1至4之间。");
        if (!double.IsFinite(MouseTemporaryMultiplier) || MouseTemporaryMultiplier < 0.1 || MouseTemporaryMultiplier > 3)
            throw new MotionNumericValidationException(nameof(MouseTemporaryMultiplier), "临时倍率须在0.1至3之间。");
        if (MouseTemporaryMultiplierInput is < 0 or > 17 || MouseTemporaryTriggerThresholdPercent is < 1 or > 100)
            throw new InvalidOperationException("临时灵敏度按键或触发点无效。");
        if (TiltActivationMode is < 0 or > 3 || TiltActivationInput is < 0 or > 17 || TiltTriggerThresholdPercent is < 1 or > 100 ||
            TiltSecondaryActivationInput is < -1 or > 17 || TiltSecondaryActivationInput == TiltActivationInput || TiltSecondaryTriggerThresholdPercent is < 1 or > 100)
            throw new InvalidOperationException("倾斜摇杆激活参数无效。");
        if (MouseActivationMode is < 0 or > 3 || MouseActivationInput is < 0 or > 17 || MouseTriggerThresholdPercent is < 1 or > 100 ||
            MouseSecondaryActivationInput is < -1 or > 17 || MouseSecondaryActivationInput == MouseActivationInput || MouseSecondaryTriggerThresholdPercent is < 1 or > 100)
            throw new InvalidOperationException("鼠标体感激活参数无效。");
        if (MouseStickMask is < 0 or > 3 || MouseMotionSpace is < 0 or > 2)
            throw new InvalidOperationException("鼠标体感模式参数无效。");
        if (!double.IsFinite(MouseMotionSensitivityX) || MouseMotionSensitivityX <= 0 || MouseMotionSensitivityX > 100)
            throw new MotionNumericValidationException(nameof(MouseMotionSensitivityX), "水平鼠标灵敏度必须大于 0 且不超过 100。");
        if (!double.IsFinite(MouseMotionSensitivityY) || MouseMotionSensitivityY <= 0 || MouseMotionSensitivityY > 100)
            throw new MotionNumericValidationException(nameof(MouseMotionSensitivityY), "垂直鼠标灵敏度必须大于 0 且不超过 100。");
        if (!Enum.IsDefined(MotionMode)) throw new InvalidOperationException("运动模式无效。");
        if (!double.IsFinite(GyroStickLowSpeedCutoff) || GyroStickLowSpeedCutoff < 0 || GyroStickLowSpeedCutoff > 2)
            throw new MotionNumericValidationException(nameof(GyroStickLowSpeedCutoff), "低速稳定度须在0至2之间。");
        if (!double.IsFinite(GyroStickAccelerationStartDps) || GyroStickAccelerationStartDps < 0 || GyroStickAccelerationStartDps >= GyroStickAccelerationEndDps)
            throw new MotionNumericValidationException(nameof(GyroStickAccelerationStartDps), "加速起点须小于终点且不小于0。");
        if (!double.IsFinite(GyroStickAccelerationEndDps) || GyroStickAccelerationEndDps <= GyroStickAccelerationStartDps || GyroStickAccelerationEndDps > 300)
            throw new MotionNumericValidationException(nameof(GyroStickAccelerationEndDps), "加速终点须大于起点且不超过300。");
        if (!double.IsFinite(GyroStickAccelerationMultiplier) || GyroStickAccelerationMultiplier < 1 || GyroStickAccelerationMultiplier > 4)
            throw new MotionNumericValidationException(nameof(GyroStickAccelerationMultiplier), "加速倍率须在1至4之间。");
        if (!double.IsFinite(GyroStickTemporaryMultiplier) || GyroStickTemporaryMultiplier < 0.1 || GyroStickTemporaryMultiplier > 3)
            throw new MotionNumericValidationException(nameof(GyroStickTemporaryMultiplier), "临时倍率须在0.1至3之间。");
        if (GyroStickTemporaryMultiplierInput is < 0 or > 17 || GyroStickTemporaryTriggerThresholdPercent is < 1 or > 100)
            throw new InvalidOperationException("临时灵敏度按键或触发点无效。");
        if (GyroStickActivationMode is < 0 or > 3 || GyroStickActivationInput is < 0 or > 17 || GyroStickTriggerThresholdPercent is < 1 or > 100 ||
            GyroStickSecondaryActivationInput is < -1 or > 17 || GyroStickSecondaryActivationInput == GyroStickActivationInput || GyroStickSecondaryTriggerThresholdPercent is < 1 or > 100)
            throw new InvalidOperationException("角速度摇杆激活参数无效。");
        if (GyroStickSpace is < 0 or > 2) throw new InvalidOperationException("角速度摇杆坐标空间无效。");
        if (!double.IsFinite(GyroStickFullScaleX) || GyroStickFullScaleX < 30 || GyroStickFullScaleX > 300)
            throw new MotionNumericValidationException(nameof(GyroStickFullScaleX), "参数须在 30 至 300 之间。");
        if (!double.IsFinite(GyroStickFullScaleY) || GyroStickFullScaleY < 30 || GyroStickFullScaleY > 300)
            throw new MotionNumericValidationException(nameof(GyroStickFullScaleY), "参数须在 30 至 300 之间。");
        if (!double.IsFinite(GyroStickZeroDps) || GyroStickZeroDps < 0 || GyroStickZeroDps > 5)
            throw new MotionNumericValidationException(nameof(GyroStickZeroDps), "参数须在 0 至 5 之间。");
        if (!double.IsFinite(GyroStickInnerPercent) || GyroStickInnerPercent < 0 || GyroStickInnerPercent > 30)
            throw new MotionNumericValidationException(nameof(GyroStickInnerPercent), "参数须在 0 至 30 之间。");
        if (!double.IsFinite(GyroStickOuterPercent) || GyroStickOuterPercent < 0 || GyroStickOuterPercent > 20)
            throw new MotionNumericValidationException(nameof(GyroStickOuterPercent), "参数须在 0 至 20 之间。");
        if (!double.IsFinite(GyroStickPower) || GyroStickPower < 0.5 || GyroStickPower > 4)
            throw new MotionNumericValidationException(nameof(GyroStickPower), "参数须在 0.5 至 4 之间。");
        AssociatedProcesses ??= new List<string>();

        if (SchemaVersion is < 1 or > 9)
            throw new InvalidOperationException($"不支持的配置版本：{SchemaVersion}。");
        if (!double.IsFinite(VerticalFullScaleDegrees) || VerticalFullScaleDegrees < 5.0 || VerticalFullScaleDegrees > 90.0)
            throw new MotionNumericValidationException(nameof(VerticalFullScaleDegrees), "纵向满输出角必须在 5° 到 90° 之间。");
        if (!double.IsFinite(VerticalDeadzoneDegrees) || VerticalDeadzoneDegrees < 0 || VerticalDeadzoneDegrees >= VerticalFullScaleDegrees)
            throw new MotionNumericValidationException(nameof(VerticalDeadzoneDegrees), "纵向死区必须小于满输出角且不小于 0°。");
        if (!double.IsFinite(VerticalMidRangeBoostStartDegrees) || VerticalMidRangeBoostStartDegrees < 0 || VerticalMidRangeBoostStartDegrees >= VerticalFullScaleDegrees)
            throw new MotionNumericValidationException(nameof(VerticalMidRangeBoostStartDegrees), "纵向增强起点必须小于满输出角且不小于 0°。");
        if (!double.IsFinite(VerticalMidRangeBoostStrength) || VerticalMidRangeBoostStrength < 0 || VerticalMidRangeBoostStrength > 0.30)
            throw new MotionNumericValidationException(nameof(VerticalMidRangeBoostStrength), "纵向增强强度必须在 0 到 0.30 之间。");
        if (string.IsNullOrWhiteSpace(Name))
            throw new InvalidOperationException("配置名称不能为空。");
        if (!double.IsFinite(FullScaleDegrees) || FullScaleDegrees < 5.0 || FullScaleDegrees > 180.0)
            throw new MotionNumericValidationException(nameof(FullScaleDegrees), "单侧满舵角必须在 5° 到 180° 之间。");
        if (!double.IsFinite(DeadzoneDegrees) || DeadzoneDegrees < 0.0 || DeadzoneDegrees >= FullScaleDegrees)
            throw new MotionNumericValidationException(nameof(DeadzoneDegrees), "中心死区必须大于等于 0°，且小于单侧满舵角。");
        if (!double.IsFinite(FilterTauSeconds) || FilterTauSeconds < 0.02 || FilterTauSeconds > 5.0)
            throw new MotionNumericValidationException(nameof(FilterTauSeconds), "融合时间常数必须在 0.02 到 5.0 秒之间。");
        if (!double.IsFinite(GyroCountsPerDps) || GyroCountsPerDps <= 0.0 || GyroCountsPerDps > 1000.0)
            throw new MotionNumericValidationException(nameof(GyroCountsPerDps), "GZ 比例必须大于 0 且不超过 1000。");

        if (!double.IsFinite(VelocityLeadTimeSeconds) || VelocityLeadTimeSeconds < 0.0 || VelocityLeadTimeSeconds > 0.25)
            throw new MotionNumericValidationException(nameof(VelocityLeadTimeSeconds), "角速度前馈时间必须在 0 到 0.25 秒之间。");
        if (!double.IsFinite(VelocityLeadMaximumDegrees) || VelocityLeadMaximumDegrees < 0.0 || VelocityLeadMaximumDegrees > 15.0)
            throw new MotionNumericValidationException(nameof(VelocityLeadMaximumDegrees), "角速度前馈上限必须在 0° 到 15° 之间。");
        if (!double.IsFinite(VelocityLeadSmoothingSeconds) || VelocityLeadSmoothingSeconds < 0.005 || VelocityLeadSmoothingSeconds > 0.25)
            throw new InvalidOperationException("角速度前馈平滑时间必须在 0.005 到 0.25 秒之间。");
        if (!double.IsFinite(VelocityLeadDeadbandDps) || VelocityLeadDeadbandDps < 0.0 || VelocityLeadDeadbandDps > 50.0)
            throw new InvalidOperationException("角速度前馈死区必须在 0 到 50°/s 之间。");
        if (!double.IsFinite(VelocityLeadEnterThresholdDps) || !double.IsFinite(VelocityLeadExitThresholdDps) ||
            VelocityLeadExitThresholdDps < 0.0 || VelocityLeadEnterThresholdDps <= VelocityLeadExitThresholdDps ||
            VelocityLeadEnterThresholdDps > 100.0)
            throw new InvalidOperationException("角速度前馈迟滞阈值无效：进入阈值必须高于退出阈值。");

        if (!double.IsFinite(TrajectoryResidualThresholdDps) || TrajectoryResidualThresholdDps < 30.0 || TrajectoryResidualThresholdDps > 300.0)
            throw new InvalidOperationException("轨迹连续性残差阈值必须在 30 到 300°/s 之间。");
        if (!double.IsFinite(TrajectoryContinuationRatio) || TrajectoryContinuationRatio < 0.10 || TrajectoryContinuationRatio > 0.90)
            throw new InvalidOperationException("轨迹延续确认比例必须在 0.10 到 0.90 之间。");

        if (!double.IsFinite(VibrationReferenceTauSeconds) || VibrationReferenceTauSeconds < 0.005 || VibrationReferenceTauSeconds > 0.20)
            throw new InvalidOperationException("震动参考低通时间常数无效。");
        if (!double.IsFinite(VibrationRmsTauSeconds) || VibrationRmsTauSeconds < 0.03 || VibrationRmsTauSeconds > 1.0)
            throw new InvalidOperationException("震动 RMS 时间常数无效。");
        if (!double.IsFinite(VibrationStartRmsDps) || !double.IsFinite(VibrationFullRmsDps) ||
            VibrationStartRmsDps < 0.0 || VibrationFullRmsDps <= VibrationStartRmsDps || VibrationFullRmsDps > 200.0)
            throw new InvalidOperationException("震动 RMS 衰减范围无效。");
        if (!double.IsFinite(VibrationBaseMinimumGain) || VibrationBaseMinimumGain < 0.5 || VibrationBaseMinimumGain > 1.0)
            throw new InvalidOperationException("基础姿态震动最小增益必须在 0.5 到 1.0 之间。");
        if (!double.IsFinite(VibrationLeadMinimumGain) || VibrationLeadMinimumGain < 0.1 || VibrationLeadMinimumGain > 1.0)
            throw new InvalidOperationException("VelocityLead 震动最小增益必须在 0.1 到 1.0 之间。");

        if (Ep81NeutralTimeoutMs is < 50 or > 1000)
            throw new InvalidOperationException("EP81 安全归零超时必须在 50 到 1000 ms 之间。");
        if (Ep83MotionFallbackTimeoutMs is < 50 or > 2000)
            throw new InvalidOperationException("EP83 体感回退超时必须在 50 到 2000 ms 之间。");

        ValidateFiniteCalibration(AccelOffsetX, nameof(AccelOffsetX), -32768.0, 32767.0);
        ValidateFiniteCalibration(AccelOffsetY, nameof(AccelOffsetY), -32768.0, 32767.0);
        ValidateFiniteCalibration(AccelOffsetZ, nameof(AccelOffsetZ), -32768.0, 32767.0);
        ValidateFiniteCalibration(AccelScaleX, nameof(AccelScaleX), 500.0, 20000.0);
        ValidateFiniteCalibration(AccelScaleY, nameof(AccelScaleY), 500.0, 20000.0);
        ValidateFiniteCalibration(AccelScaleZ, nameof(AccelScaleZ), 500.0, 20000.0);

        if (!string.Equals(OutputCurve, "Linear", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(OutputCurve, "MidRangeBoost", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("输出曲线只支持 Linear 或 MidRangeBoost。");
        if (!double.IsFinite(MidRangeBoostStartDegrees) ||
            MidRangeBoostStartDegrees < 0.0 ||
            MidRangeBoostStartDegrees >= FullScaleDegrees)
            throw new MotionNumericValidationException(nameof(MidRangeBoostStartDegrees), "中高段增强起点必须大于等于 0°，且小于单侧满舵角。");
        if (!double.IsFinite(MidRangeBoostStrength) ||
            MidRangeBoostStrength < 0.0 ||
            MidRangeBoostStrength > 0.30)
            throw new MotionNumericValidationException(nameof(MidRangeBoostStrength), "中高段增强强度必须在 0 到 0.30 之间。");
        if (!double.IsFinite(OutputLimit) || OutputLimit <= 0.0 || OutputLimit > 1.0)
            throw new InvalidOperationException("输出上限必须在 0 到 1 之间。");
        if (!double.IsFinite(CenterCalibrationSeconds) || CenterCalibrationSeconds < 1.0 || CenterCalibrationSeconds > 15.0)
            throw new InvalidOperationException("中立标定时间必须在 1 到 15 秒之间。");

        if (!double.IsFinite(AccelMagnitudeMinG) || !double.IsFinite(AccelMagnitudeMaxG) ||
            AccelMagnitudeMinG < 0.10 || AccelMagnitudeMaxG <= AccelMagnitudeMinG || AccelMagnitudeMaxG > 4.0)
            throw new InvalidOperationException("加速度可信模长范围无效。");
        if (!double.IsFinite(AccelSingleFrameJumpDegrees) || AccelSingleFrameJumpDegrees < 5.0 || AccelSingleFrameJumpDegrees > 90.0)
            throw new InvalidOperationException("加速度单帧跳变阈值无效。");
        if (!double.IsFinite(AccelInnovationGateDegrees) || AccelInnovationGateDegrees < 3.0 || AccelInnovationGateDegrees > 90.0)
            throw new InvalidOperationException("加速度预测差阈值无效。");
        if (!double.IsFinite(MaximumGyroRateDps) || MaximumGyroRateDps < 100.0 || MaximumGyroRateDps > 2000.0)
            throw new InvalidOperationException("陀螺仪最大可信角速度无效。");
        if (!double.IsFinite(MaximumSampleDeltaSeconds) || MaximumSampleDeltaSeconds < 0.005 || MaximumSampleDeltaSeconds > 0.100)
            throw new InvalidOperationException("单样本积分时间上限无效。");

        if (WirelessEp0BudgetHz != WirelessReportRatePolicy.TotalBudgetHz)
            throw new InvalidOperationException("无线 EP0 总预算固定为 330Hz。");
        if (WirelessMotionRateHz < 100 || WirelessMotionRateHz > 270)
            throw new InvalidOperationException("六轴回报率必须在 100 到 270Hz 之间。");
        if (WirelessSpecialRateHz < 60 || WirelessSpecialRateHz > 230)
            throw new InvalidOperationException("M/M1/M2 回报率必须在 60 到 230Hz 之间。");
        if (WirelessMotionRateHz + WirelessSpecialRateHz != WirelessEp0BudgetHz)
            throw new InvalidOperationException("六轴与 M 组件回报率之和必须等于 330Hz。");
        if (!WirelessReportRatePolicy.IsSupportedAllocation(WirelessMotionRateHz, WirelessSpecialRateHz))
            throw new InvalidOperationException("正式无线档固定为 198/132Hz；开发诊断仅保留历史 10Hz 整数档。");
    }

    private static void ValidateFiniteCalibration(double value, string name, double minimum, double maximum)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
            throw new InvalidOperationException($"加速度计标定参数 {name} 超出允许范围。");
    }
}

/// <summary>Identifies the existing failed numeric motion constraint for presentation.</summary>
public sealed class MotionNumericValidationException : InvalidOperationException
{
    public MotionNumericValidationException(string propertyName, string message) : base(message)
    {
        PropertyName = propertyName;
    }

    public string PropertyName { get; }
}

public static class TiltResponseMapping
{
    public static SteeringMapResult MapAngle(MotionProfile profile, double angleDegrees, bool vertical = false)
    {
        var deadzone = vertical ? profile.VerticalDeadzoneDegrees : profile.DeadzoneDegrees;
        var fullScale = vertical ? profile.VerticalFullScaleDegrees : profile.FullScaleDegrees;
        var boostEnabled = vertical ? profile.VerticalMidRangeBoostEnabled : profile.MidRangeBoostEnabled;
        var boostStart = vertical ? profile.VerticalMidRangeBoostStartDegrees : profile.MidRangeBoostStartDegrees;
        var boostStrength = vertical ? profile.VerticalMidRangeBoostStrength : profile.MidRangeBoostStrength;
        var magnitude = Math.Abs(angleDegrees);
        if (magnitude <= deadzone)
        {
            return new SteeringMapResult(0.0, 0.0, 0.0,
                boostEnabled ? "MidRangeBoost" : "Linear");
        }

        var availableRange = fullScale - deadzone;
        var linearMagnitude = Math.Clamp(
            (magnitude - deadzone) / availableRange,
            0.0,
            1.0);
        var curvedMagnitude = linearMagnitude;
        var boostMagnitude = 0.0;
        var curveName = "Linear";

        if (boostEnabled &&
            boostStrength > 0.0)
        {
            curveName = "MidRangeBoost";
            var startMagnitude = Math.Clamp(
                (boostStart - deadzone) /
                availableRange,
                0.0,
                0.95);

            if (linearMagnitude > startMagnitude && linearMagnitude < 1.0)
            {
                var t = (linearMagnitude - startMagnitude) / (1.0 - startMagnitude);

                // Smooth compact shoulder: zero boost and zero slope at the start and
                // full-scale endpoints. Strength <= 0.30 keeps the mapping monotonic.
                var shoulder = 16.0 * t * t * (1.0 - t) * (1.0 - t);
                boostMagnitude = boostStrength *
                                 (1.0 - startMagnitude) * shoulder;
                curvedMagnitude = Math.Clamp(linearMagnitude + boostMagnitude, 0.0, 1.0);
            }
        }

        var sign = angleDegrees < 0.0 ? -1.0 : 1.0;
        return new SteeringMapResult(
            LinearNormalized: sign * linearMagnitude,
            CurveBoost: sign * boostMagnitude,
            FinalNormalized: sign * curvedMagnitude * profile.OutputLimit,
            CurveName: curveName);
    }
}

public readonly record struct SteeringMapResult(
    double LinearNormalized,
    double CurveBoost,
    double FinalNormalized,
    string CurveName);


// Shared pure mouse response; projection and sensor fusion remain in Core.
public static class MouseResponseMapping
{
    public static double LowSpeedFactor(double speed, double cutoff) => cutoff > 0 ? Math.Min(1, speed / cutoff) : 1;
    public static (double X, double Y, double Gain) Map(MotionProfile p, double h, double v, double temporary = 1)
    {
        if (!p.MouseHorizontalEnabled) h = 0;
        if (!p.MouseVerticalEnabled) v = 0;
        double gain = p.MouseAccelerationEnabled ? 1 + (p.MouseAccelerationMultiplier - 1) *
            Math.Clamp((Math.Sqrt(h*h + v*v) - p.MouseAccelerationStartDps) / (p.MouseAccelerationEndDps - p.MouseAccelerationStartDps), 0, 1) : 1;
        return (h * (p.MouseMotionInvertX ? 1 : -1) * p.MouseMotionSensitivityX * gain * temporary,
                v * (p.MouseMotionInvertY ? 1 : -1) * p.MouseMotionSensitivityY * gain * temporary, gain);
    }
}

public static class GyroStickResponseMapping
{
    public static (double X, double Y, double Gain) Map(MotionProfile p, double h, double v, double temporary = 1)
    {
        var demand = VelocityDemand(p, h, v, temporary);
        var output = FromVelocity(p, demand.X, demand.Y);
        return (output.X, output.Y, demand.Gain);
    }

    public static (double X, double Y, double Gain) VelocityDemand(MotionProfile p, double h, double v, double temporary = 1)
    {
        if (!p.GyroStickHorizontalEnabled) h = 0;
        if (!p.GyroStickVerticalEnabled) v = 0;
        double speed = Math.Sqrt(h*h + v*v);
        if (speed <= p.GyroStickZeroDps) return (0, 0, 1);
        double gain = p.GyroStickAccelerationEnabled ? 1 + (p.GyroStickAccelerationMultiplier - 1) *
            Math.Clamp((speed - p.GyroStickAccelerationStartDps) / (p.GyroStickAccelerationEndDps - p.GyroStickAccelerationStartDps), 0, 1) : 1;
        double x = h * (p.GyroStickInvertX ? 1 : -1) / p.GyroStickFullScaleX * gain * temporary;
        double y = v * (p.GyroStickInvertY ? -1 : 1) / p.GyroStickFullScaleY * gain * temporary;
        return (x, y, gain);
    }

    // Inverse of the configured radial game response, with saturation only at output.
    public static (double X, double Y) FromVelocity(MotionProfile p, double x, double y)
    {
        double r = Math.Sqrt(x*x + y*y);
        if (r == 0) return (0, 0);
        double inner = p.GyroStickInnerPercent / 100, outer = p.GyroStickOuterPercent / 100;
        double magnitude = inner + (1-inner-outer) * Math.Pow(Math.Min(1,r), 1/p.GyroStickPower);
        return (x/r*magnitude, y/r*magnitude);
    }

    private static double FromAxis(short value) => value / (value < 0 ? 32768.0 : 32767.0);

    private static (double X, double Y) ToVelocity(MotionProfile p, short sx, short sy)
    {
        double x = FromAxis(sx), y = FromAxis(sy);
        double r = Math.Sqrt(x*x + y*y);
        double inner = p.GyroStickInnerPercent / 100, outer = p.GyroStickOuterPercent / 100;
        if (r <= inner) return (0, 0);
        double speed = Math.Pow(Math.Min(1, (r-inner)/(1-inner-outer)), p.GyroStickPower);
        return (x/r*speed, y/r*speed);
    }

    // Only the enabled axis may change. Its modeled speed is monotone in its
    // integer magnitude with the other axis fixed, including the deadzone.
    private static short SolveAxis(MotionProfile p, double target, short fixedAxis)
    {
        if (target == 0) return 0;
        int sign = target < 0 ? -1 : 1;
        double Speed(int magnitude) => Math.Abs(ToVelocity(p, (short)(sign*magnitude), fixedAxis).X);
        int lo = 0, hi = sign < 0 ? 32768 : 32767;
        double wanted = Math.Min(Math.Abs(target), Speed(hi));
        while (lo < hi)
        {
            int mid = lo + (hi-lo)/2;
            if (Speed(mid) < wanted) lo = mid+1;
            else hi = mid;
        }
        if (lo > 0)
        {
            double lower = Speed(lo-1);
            if (wanted-lower <= Speed(lo)-wanted)
                lo = lower == 0 ? 0 : lo-1;
        }
        return (short)(sign*lo);
    }

    public static (short X, short Y) Compose(MotionProfile p, short sx, short sy, double gx, double gy)
    {
        bool horizontal = p.GyroStickHorizontalEnabled, vertical = p.GyroStickVerticalEnabled;
        if (!horizontal) gx = 0;
        if (!vertical) gy = 0;
        if (p.GyroStickKeepMappedStick && gx == 0 && gy == 0) return (sx, sy);
        // Replacement and pure gyro retain the existing independent output mapping.
        if (!p.GyroStickKeepMappedStick || (sx == 0 && sy == 0))
        {
            var output = FromVelocity(p, gx, gy);
            return (horizontal ? ToAxis(output.X) : sx, vertical ? ToAxis(output.Y) : sy);
        }
        var stick = ToVelocity(p, sx, sy);
        if (horizontal && vertical)
        {
            var output = FromVelocity(p, stick.X+gx, stick.Y+gy);
            return (ToAxis(output.X), ToAxis(output.Y));
        }
        return horizontal ? (SolveAxis(p, stick.X+gx, sy), sy)
                          : (sx, SolveAxis(p, stick.Y+gy, sx));
    }

    public static short ToAxis(double value) => (short)Math.Round(value * (value < 0 ? 32768 : 32767));
}
