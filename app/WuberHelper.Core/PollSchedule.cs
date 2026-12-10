namespace WuberHelper.Core;

public enum PollAction { None, RefreshLists, SyncRemovals }

/// <summary>
/// Decides what the tray timer does. Lists are polled only while the game is running;
/// a removal that has not reached the service yet is retried whether it is running or not.
/// </summary>
public sealed class PollSchedule(DateTimeOffset start)
{
    // A new name arrives within about a minute, at 60 requests per player-hour, which keeps the service's
    // request count low. An unchanged list answers 304 with no body.
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RemovalRetry = TimeSpan.FromMinutes(15);

    private DateTimeOffset _nextPoll = start + Interval;
    private DateTimeOffset _nextRemoval = start + RemovalRetry;
    private int _failures;

    public PollAction Next(DateTimeOffset now, HelperSettings settings, Func<bool> gameRunning)
    {
        if (settings.Paused) return PollAction.None;
        if (settings.HasPendingRemovals && now >= _nextRemoval)
        {
            _nextRemoval = now + RemovalRetry;
            return PollAction.SyncRemovals;
        }
        if (settings.Characters.Count == 0 || now < _nextPoll) return PollAction.None;
        _nextPoll = now + Interval;
        if (gameRunning()) return PollAction.RefreshLists;
        _failures = 0;
        return PollAction.None;
    }

    /// <summary>Doubles the wait after each failed poll, up to MaxBackoff; a success resets it.</summary>
    public void Report(DateTimeOffset now, bool ok)
    {
        _failures = ok ? 0 : Math.Min(_failures + 1, 10);
        double seconds = Math.Min(Interval.TotalSeconds * Math.Pow(2, _failures), MaxBackoff.TotalSeconds);
        _nextPoll = now + TimeSpan.FromSeconds(seconds);
    }
}
