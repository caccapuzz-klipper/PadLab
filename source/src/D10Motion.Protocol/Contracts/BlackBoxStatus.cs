// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public readonly record struct BlackBoxStatus(
    bool Armed,
    bool CaptureActive,
    bool EngineeringFullCaptureEnabled,
    bool EngineeringFullCapturePendingExport,
    int BufferedFrames,
    double BufferedSeconds,
    ulong CaptureCount,
    string? LastTriggerReason,
    string? LastExportPath,
    string? LastExportError,
    string DirectoryPath);
