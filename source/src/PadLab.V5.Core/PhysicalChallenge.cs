// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace PadLab.V5.Core;

public static class PhysicalChallenge
{
    public static ChallengeUnplugResult ObserveUnplug(
        IEnumerable<string> baselineInstanceIds,
        IEnumerable<string> currentInstanceIds)
    {
        HashSet<string> baseline = Normalize(baselineInstanceIds);
        HashSet<string> current = Normalize(currentInstanceIds);
        string[] removed = baseline.Except(current, StringComparer.OrdinalIgnoreCase).ToArray();
        string[] added = current.Except(baseline, StringComparer.OrdinalIgnoreCase).ToArray();

        if (removed.Length == 1 && added.Length == 0)
        {
            return new ChallengeUnplugResult(true, removed[0], current.ToArray(), string.Empty);
        }

        return new ChallengeUnplugResult(
            false,
            string.Empty,
            current.ToArray(),
            $"Unplug must remove exactly one candidate and add none. Removed={removed.Length}; Added={added.Length}.");
    }

    public static ChallengeReplugResult ObserveReplug(
        IEnumerable<string> unplugInstanceIds,
        string removedInstanceId,
        IEnumerable<string> currentInstanceIds)
    {
        HashSet<string> unplug = Normalize(unplugInstanceIds);
        HashSet<string> current = Normalize(currentInstanceIds);
        string removed = removedInstanceId.Trim();

        if (string.IsNullOrWhiteSpace(removed))
        {
            return new ChallengeReplugResult(false, string.Empty, "Replug target identity is missing.");
        }

        HashSet<string> expected = new(unplug, StringComparer.OrdinalIgnoreCase) { removed };
        if (current.SetEquals(expected))
        {
            return new ChallengeReplugResult(true, removed, string.Empty);
        }

        return new ChallengeReplugResult(
            false,
            string.Empty,
            "Replug must restore the exact candidate that was just removed, with no other candidate change.");
    }

    private static HashSet<string> Normalize(IEnumerable<string> values) =>
        values
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}

public sealed record ChallengeUnplugResult(
    bool Success,
    string RemovedInstanceId,
    IReadOnlyList<string> UnplugSet,
    string Error);

public sealed record ChallengeReplugResult(
    bool Success,
    string TargetInstanceId,
    string Error);
