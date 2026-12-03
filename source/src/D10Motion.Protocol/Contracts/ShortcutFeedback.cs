// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

/// <summary>
/// Physical confirmation pattern requested only after a shortcut action has
/// actually succeeded in the GUI/runtime orchestration layer.
/// </summary>
public enum D10ShortcutFeedbackPattern
{
    Short = 1,
    Long = 2,
    MotionToggle = 3
}
