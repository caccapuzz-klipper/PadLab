// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.


using D10Motion.Protocol.Contracts;
namespace D10Motion.Core.P0U;

/// <summary>
/// Causal one-frame trajectory confirmation gate.
/// A suspicious first frame is reconstructed from the recent accepted trend. If the
/// following frame sustains the motion, it is released immediately; if it returns to
/// the prior trajectory, the candidate is confirmed as an isolated impulse.
/// </summary>
public sealed class GyroTrajectoryGate
{
    private readonly MotionProfile _profile;
    private double _acceptedPrevious;
    private double _acceptedLatest;
    private int _acceptedHistoryCount;
    private bool _pending;
    private double _pendingRaw;
    private double _pendingPrediction;
    private double _pendingResidual;
    private ulong _heldCount;
    private ulong _isolatedRejectCount;
    private ulong _confirmedCount;
    private ulong _hardRejectCount;
    private double _pendingAgeSeconds;

    // FreshnessGuard1 is intentionally narrow: an identical raw Gyro XYZ tuple
    // arriving again shortly after a held candidate cannot be used as the
    // independent "second frame" that confirms that candidate. 5A transport
    // frames can repeat the same IMU register snapshot. We only defer for a
    // bounded interval so a genuinely steady-rate motion can never be held
    // indefinitely when quantization produces equal consecutive tuples.
    private const double DuplicateEvidenceMaximumDeferralSeconds = 0.012;

    public GyroTrajectoryGate(MotionProfile profile)
    {
        _profile = profile.CloneValidated();
    }

    public void Reset()
    {
        _acceptedPrevious = 0.0;
        _acceptedLatest = 0.0;
        _acceptedHistoryCount = 0;
        _pending = false;
        _pendingRaw = 0.0;
        _pendingPrediction = 0.0;
        _pendingResidual = 0.0;
        _heldCount = 0;
        _isolatedRejectCount = 0;
        _confirmedCount = 0;
        _hardRejectCount = 0;
        _pendingAgeSeconds = 0.0;
    }

    public GyroTrajectoryResult Update(
        double rawRateDps,
        bool independentGyroEvidence,
        double rawDeltaTimeSeconds,
        bool freshnessGuardEnabled)
    {
        if (_pending && double.IsFinite(rawDeltaTimeSeconds) && rawDeltaTimeSeconds > 0.0)
        {
            _pendingAgeSeconds += rawDeltaTimeSeconds;
        }

        var predicted = Predict(rawRateDps);
        var finite = double.IsFinite(rawRateDps);
        var withinHardLimit = finite && Math.Abs(rawRateDps) <= _profile.MaximumGyroRateDps;

        if (!withinHardLimit)
        {
            var rejectedPrevious = RejectPendingIfAny();
            _hardRejectCount++;
            return Build(
                rawRateDps,
                predicted,
                predicted,
                finite ? rawRateDps - predicted : double.PositiveInfinity,
                state: rejectedPrevious ? "PreviousRejected+HardReject" : "HardReject",
                held: false,
                confirmed: false,
                rejectedPrevious: rejectedPrevious,
                hardRejected: true);
        }

        var rejectedPending = false;
        if (_pending)
        {
            if (freshnessGuardEnabled &&
                !independentGyroEvidence &&
                _pendingAgeSeconds < DuplicateEvidenceMaximumDeferralSeconds)
            {
                return Build(
                    rawRateDps,
                    _pendingPrediction,
                    _pendingPrediction,
                    rawRateDps - _pendingPrediction,
                    state: "HoldDuplicateForFreshEvidence",
                    held: true,
                    confirmed: false,
                    rejectedPrevious: false,
                    hardRejected: false);
            }

            if (ContinuesPending(rawRateDps))
            {
                _pending = false;
                _pendingAgeSeconds = 0.0;
                _confirmedCount++;
                Accept(rawRateDps);
                return Build(
                    rawRateDps,
                    _pendingPrediction,
                    rawRateDps,
                    rawRateDps - _pendingPrediction,
                    state: "ConfirmedFromSecondFrame",
                    held: false,
                    confirmed: true,
                    rejectedPrevious: false,
                    hardRejected: false);
            }

            _pending = false;
            _pendingAgeSeconds = 0.0;
            _isolatedRejectCount++;
            rejectedPending = true;
            predicted = Predict(rawRateDps);
        }

        if (!_profile.TrajectoryGateEnabled || _acceptedHistoryCount < 2)
        {
            Accept(rawRateDps);
            return Build(
                rawRateDps,
                predicted,
                rawRateDps,
                rawRateDps - predicted,
                state: rejectedPending ? "PreviousRejected+Accepted" : "Accepted",
                held: false,
                confirmed: false,
                rejectedPrevious: rejectedPending,
                hardRejected: false);
        }

        var residual = rawRateDps - predicted;
        if (Math.Abs(residual) >= _profile.TrajectoryResidualThresholdDps)
        {
            _pending = true;
            _pendingAgeSeconds = 0.0;
            _pendingRaw = rawRateDps;
            _pendingPrediction = predicted;
            _pendingResidual = residual;
            _heldCount++;
            return Build(
                rawRateDps,
                predicted,
                predicted,
                residual,
                state: rejectedPending ? "PreviousRejected+Hold" : "HoldForNextFrame",
                held: true,
                confirmed: false,
                rejectedPrevious: rejectedPending,
                hardRejected: false);
        }

        Accept(rawRateDps);
        return Build(
            rawRateDps,
            predicted,
            rawRateDps,
            residual,
            state: rejectedPending ? "PreviousRejected+Accepted" : "Accepted",
            held: false,
            confirmed: false,
            rejectedPrevious: rejectedPending,
            hardRejected: false);
    }

    private double Predict(double currentRaw)
    {
        if (_acceptedHistoryCount == 0)
        {
            return double.IsFinite(currentRaw) ? currentRaw : 0.0;
        }

        // Use the most recent accepted rate as the causal prediction. This avoids
        // extrapolation overshoot during an intentional direction reversal while still
        // catching the observed 4.8 -> 106 -> -0.8 dps isolated impulse.
        return _acceptedLatest;
    }

    private bool ContinuesPending(double currentRaw)
    {
        var candidateDelta = _pendingRaw - _pendingPrediction;
        var currentDelta = currentRaw - _pendingPrediction;
        if (candidateDelta == 0.0 || currentDelta == 0.0 || Math.Sign(candidateDelta) != Math.Sign(currentDelta))
        {
            return false;
        }

        return Math.Abs(currentDelta) >=
               Math.Abs(candidateDelta) * _profile.TrajectoryContinuationRatio;
    }

    private bool RejectPendingIfAny()
    {
        if (!_pending)
        {
            return false;
        }

        _pending = false;
        _pendingAgeSeconds = 0.0;
        _isolatedRejectCount++;
        return true;
    }

    private void Accept(double value)
    {
        if (_acceptedHistoryCount == 0)
        {
            _acceptedLatest = value;
            _acceptedHistoryCount = 1;
            return;
        }

        _acceptedPrevious = _acceptedLatest;
        _acceptedLatest = value;
        if (_acceptedHistoryCount < 2)
        {
            _acceptedHistoryCount++;
        }
    }

    private GyroTrajectoryResult Build(
        double raw,
        double predicted,
        double effective,
        double residual,
        string state,
        bool held,
        bool confirmed,
        bool rejectedPrevious,
        bool hardRejected) =>
        new(
            RawRateDps: raw,
            PredictedRateDps: predicted,
            EffectiveRateDps: effective,
            ResidualDps: residual,
            State: state,
            HeldForConfirmation: held,
            ConfirmedFromSecondFrame: confirmed,
            RejectedPreviousCandidate: rejectedPrevious,
            HardRejected: hardRejected,
            PendingCandidate: _pending,
            PendingRawRateDps: _pending ? _pendingRaw : 0.0,
            PendingPredictionRateDps: _pending ? _pendingPrediction : 0.0,
            PendingResidualDps: _pending ? _pendingResidual : 0.0,
            HeldCount: _heldCount,
            IsolatedRejectCount: _isolatedRejectCount,
            ConfirmedCount: _confirmedCount,
            HardRejectCount: _hardRejectCount);
}

public readonly record struct GyroTrajectoryResult(
    double RawRateDps,
    double PredictedRateDps,
    double EffectiveRateDps,
    double ResidualDps,
    string State,
    bool HeldForConfirmation,
    bool ConfirmedFromSecondFrame,
    bool RejectedPreviousCandidate,
    bool HardRejected,
    bool PendingCandidate,
    double PendingRawRateDps,
    double PendingPredictionRateDps,
    double PendingResidualDps,
    ulong HeldCount,
    ulong IsolatedRejectCount,
    ulong ConfirmedCount,
    ulong HardRejectCount);
