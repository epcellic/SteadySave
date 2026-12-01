namespace CtrlSSaveAssistant;

internal sealed record SaveTarget(nint Window, int Pid, string ExePath, string Name);
internal readonly record struct SaveFrame(bool Send, int Seconds = 0, double RemainingFraction = 0);

internal sealed class SaveCadence
{
    private readonly Dictionary<string, long> _deadlines = new(StringComparer.OrdinalIgnoreCase);
    private bool _enabled;
    private long _period;
    private int _lead;
    private Preview? _preview;

    private sealed record Preview(SaveTarget Target, long Deadline);

    internal bool Configure(bool enabled, int intervalSeconds, int countdownSeconds)
    {
        long period = SaveInterval.LimitSeconds(intervalSeconds) * 1000L;
        int lead = Math.Clamp(countdownSeconds, 0, SaveInterval.CountdownLimit(intervalSeconds)) * 1000;
        bool reset = _enabled != enabled || _period != period;
        if (reset)
            _deadlines.Clear();
        bool cancelPreview = reset || _lead != lead;
        if (cancelPreview)
            _preview = null;
        _enabled = enabled;
        _period = period;
        _lead = lead;
        return cancelPreview;
    }

    internal void SyncRunning(IEnumerable<string> running, long now)
    {
        if (!_enabled)
            return;
        var paths = running.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string missing in _deadlines.Keys.Where(path => !paths.Contains(path)).ToList())
            _deadlines.Remove(missing);
        foreach (string path in paths)
            _deadlines.TryAdd(path, now + _period);
    }

    internal SaveFrame Advance(SaveTarget? target, long now)
    {
        if (!_enabled || target is null)
        {
            _preview = null;
            return default;
        }

        if (_preview is { } active &&
            (active.Target.Window != target.Window || active.Target.Pid != target.Pid ||
                !string.Equals(active.Target.ExePath, target.ExePath, StringComparison.OrdinalIgnoreCase)))
            _preview = null;

        if (!_deadlines.TryGetValue(target.ExePath, out long deadline))
        {
            _deadlines[target.ExePath] = now + _period;
            return default;
        }

        if (_lead == 0)
            return new SaveFrame(now >= deadline);
        if (_preview is null && now < deadline - _lead)
            return default;

        // When a background app comes back after its due time it gets a full preview.
        _preview ??= new Preview(target, Math.Max(deadline, now + _lead));
        long remaining = _preview.Deadline - now;
        if (remaining <= 0)
            return new SaveFrame(Send: true);
        return new SaveFrame(Send: false, (int)((remaining + 999) / 1000), Math.Min(1.0, (double)remaining / _lead));
    }

    internal double? Progress(string? path, long now)
    {
        if (path is null || !_deadlines.TryGetValue(path, out long deadline))
            return null;
        if (string.Equals(_preview?.Target.ExePath, path, StringComparison.OrdinalIgnoreCase))
            deadline = _preview!.Deadline;
        return Math.Clamp(1 - (double)(deadline - now) / _period, 0, 1);
    }

    internal bool IsDue(string path, long now) => _deadlines.TryGetValue(path, out long deadline) && now >= deadline;

    internal void FinishCycle(string? path, long now)
    {
        if (path is null)
            return;
        if (_deadlines.ContainsKey(path))
            _deadlines[path] = now + _period;
        if (string.Equals(_preview?.Target.ExePath, path, StringComparison.OrdinalIgnoreCase))
            _preview = null;
    }
}
