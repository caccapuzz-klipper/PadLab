// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using D10Motion.Core.Profiles;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

internal static class AccelObservationInterpreter
{
    internal static AccelObservation GetAccelObservation(
        MotionAxes axes,
        MotionProfile profile,
        D10DeviceKind deviceKind,
        WirelessAccelCalibration? wirelessCalibration = null,
        WiredAccelCalibration? wiredCalibration = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        double axG;
        double ayG;
        double azG;
        if (deviceKind == D10DeviceKind.WirelessV05ae && wirelessCalibration is not null)
        {
            axG = (axes.Ax - wirelessCalibration.OffsetX) / wirelessCalibration.CountsPerG;
            ayG = (axes.Ay - wirelessCalibration.OffsetY) / wirelessCalibration.CountsPerG;
            azG = (axes.Az - wirelessCalibration.OffsetZ) / wirelessCalibration.CountsPerG;
        }
        else if (deviceKind == D10DeviceKind.WiredUsb && wiredCalibration is not null)
        {
            axG = (axes.Ax - wiredCalibration.OffsetX) / wiredCalibration.ScaleX;
            ayG = (axes.Ay - wiredCalibration.OffsetY) / wiredCalibration.ScaleY;
            azG = (axes.Az - wiredCalibration.OffsetZ) / wiredCalibration.ScaleZ;
        }
        else
        {
            return D10Ep83Parser.GetAccelObservation(axes, profile, deviceKind);
        }
        double denominator = Math.Sqrt((ayG * ayG) + (azG * azG));
        double angle = Math.Atan2(axG, denominator) * 180.0 / Math.PI;
        double magnitude = Math.Sqrt((axG * axG) + (ayG * ayG) + (azG * azG));
        return new AccelObservation(angle, magnitude, axG, ayG, azG);
    }

    internal static AccelDiagnosticObservation GetAccelDiagnosticObservation(
        MotionAxes axes,
        MotionProfile profile,
        D10DeviceKind deviceKind,
        WirelessAccelCalibration? wirelessCalibration = null,
        WiredAccelCalibration? wiredCalibration = null)
    {
        if ((deviceKind == D10DeviceKind.WirelessV05ae && wirelessCalibration is null) ||
            (deviceKind == D10DeviceKind.WiredUsb && wiredCalibration is null))
        {
            return D10Ep83Parser.GetAccelDiagnosticObservation(axes, profile, deviceKind);
        }

        AccelObservation current = GetAccelObservation(axes, profile, deviceKind, wirelessCalibration, wiredCalibration);
        double planarAxAzAngle = Math.Atan2(current.AxG, current.AzG) * 180.0 / Math.PI;
        double pitchDenominator = Math.Sqrt((current.AxG * current.AxG) + (current.AzG * current.AzG));
        double pitchAngle = Math.Atan2(-current.AyG, pitchDenominator) * 180.0 / Math.PI;
        return new AccelDiagnosticObservation(current, planarAxAzAngle, pitchAngle);
    }
}
