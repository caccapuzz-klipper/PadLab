// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public enum MacroRecordedControlKind
{
    GamepadButton,
    GamepadTrigger
}

public sealed record MacroRecordedControllerEvent(
    long QpcTicks,
    MacroRecordedControlKind ControlKind,
    VirtualGamepadButton Button,
    VirtualGamepadTrigger Trigger,
    bool IsDown);

public sealed record MacroRecordingSnapshot(
    bool Active,
    long StartedQpc,
    IReadOnlyList<MacroRecordedControllerEvent> Events);
