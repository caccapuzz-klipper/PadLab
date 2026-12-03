// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Service;

internal sealed class RecentLogBuffer
{
    private readonly object _sync = new();
    private readonly Queue<string> _lines = new();
    private readonly int _capacity;

    public RecentLogBuffer(int capacity = 180)
    {
        _capacity = Math.Max(20, capacity);
    }

    public void Add(string line)
    {
        lock (_sync)
        {
            _lines.Enqueue(line);
            while (_lines.Count > _capacity)
            {
                _lines.Dequeue();
            }
        }
    }

    public string[] Snapshot()
    {
        lock (_sync)
        {
            return _lines.ToArray();
        }
    }
}
