namespace CtrlSSaveAssistant;

internal sealed record SaveTarget(nint Window, int Pid, string ExePath, string Name);
internal readonly record struct SaveFrame(bool Send, int Seconds = 0, double RemainingFraction = 0);

internal sealed class SaveCadence
{
    private SaveTarget? _target;
    private long _deadline;
    private long _period;
    private int _lead;
    private bool _enabled;

    internal bool Configure(bool enabled, int intervalSeconds, int countdownSeconds)
    {
        long period = SaveInterval.LimitSeconds(intervalSeconds) * 1000L;
        int lead = Math.Clamp(countdownSeconds, 0, SaveInterval.CountdownLimit(intervalSeconds)) * 1000;
        bool restart = _enabled != enabled || _period != period;
        if (restart)
            _target = null;
        bool cancelPreview = restart || _lead != lead;
        _enabled = enabled;
        _period = period;
        _lead = lead;
        return cancelPreview;
    }

    internal SaveFrame Advance(SaveTarget? focused, long now)
    {
        if (!_enabled || focused is null)
        {
            _target = null;
            return default;
        }
        if (_target?.Window != focused.Window || _target.Pid != focused.Pid ||
            !string.Equals(_target.ExePath, focused.ExePath, StringComparison.OrdinalIgnoreCase))
        {
            _target = focused;
            _deadline = now + _period;
        }
        long left = _deadline - now;
        if (left <= 0)
            return new SaveFrame(Send: true);
        return left > _lead ? default : new SaveFrame(false, (int)((left + 999) / 1000), (double)left / _lead);
    }

    internal double? Progress(string? path, long now) => _target is not null &&
        string.Equals(_target.ExePath, path, StringComparison.OrdinalIgnoreCase)
        ? Math.Clamp(1 - (double)(_deadline - now) / _period, 0, 1) : null;

    internal void FinishCycle(string? path, long now)
    {
        if (_target is not null && string.Equals(_target.ExePath, path, StringComparison.OrdinalIgnoreCase))
            _deadline = now + _period;
    }
}
