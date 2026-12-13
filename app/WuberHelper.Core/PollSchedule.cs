namespace WuberHelper.Core;

public enum PollAction { None, RefreshLists, SyncRemovals }

/// <summary>
/// Decides what the tray timer does. Lists are polled every 15 minutes while the game is running, at once when the game
/// starts (so the game reads a fresh list at login), and every three hours while it is closed (so the list is never
/// days old). Only the names in the process list are looked at, never the game itself.
/// A removal that has not reached the service yet is retried whether the game is running or not.
/// </summary>
public sealed class PollSchedule(DateTimeOffset start)
{
    // The game reads the list only at login or /reload, so asking often buys little and the service's free plan
    // counts every request: 4 per player-hour. An unchanged list answers 304 with no body.
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    /// <summary>The first wait after a failed poll; each further failure doubles it, up to Interval.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan RemovalRetry = TimeSpan.FromMinutes(15);
    /// <summary>How often the process list is read to notice the game starting.</summary>
    public static readonly TimeSpan GameCheckEvery = TimeSpan.FromSeconds(5);
    /// <summary>With the game closed: 8 requests a day, mostly answered 304.</summary>
    public static readonly TimeSpan ClosedInterval = TimeSpan.FromHours(3);

    private DateTimeOffset _nextPoll = start + Interval;
    private DateTimeOffset _nextRemoval = start + RemovalRetry;
    private DateTimeOffset _nextGameCheck = start;
    private DateTimeOffset _nextClosedPoll = start + ClosedInterval;
    // Unknown until the first look: a game already running when the Helper starts is covered by its start-up fetch.
    private bool? _gameRunning;
    private int _failures;

    public PollAction Next(DateTimeOffset now, HelperSettings settings, Func<bool> gameRunning)
    {
        if (settings.Paused) return PollAction.None;
        if (settings.HasPendingRemovals && now >= _nextRemoval)
        {
            _nextRemoval = now + RemovalRetry;
            return PollAction.SyncRemovals;
        }
        if (settings.Characters.Count == 0) return PollAction.None;
        if (now >= _nextGameCheck)
        {
            bool running = gameRunning();
            _nextGameCheck = now + GameCheckEvery;
            bool started = running && _gameRunning == false;
            _gameRunning = running;
            if (started)
            {
                // The game just started: fetch now, whatever the backoff, so the list is fresh before login.
                _failures = 0;
                _nextPoll = now + Interval;
                return PollAction.RefreshLists;
            }
        }
        if (now < _nextPoll) return PollAction.None;
        _nextPoll = now + Interval;
        if (_gameRunning == true) return PollAction.RefreshLists;
        _failures = 0;
        if (now < _nextClosedPoll) return PollAction.None;
        _nextClosedPoll = now + ClosedInterval;
        return PollAction.RefreshLists;
    }

    /// <summary>A failed poll is tried again sooner, doubling up to Interval; a success resets it.</summary>
    public void Report(DateTimeOffset now, bool ok)
    {
        _failures = ok ? 0 : Math.Min(_failures + 1, 10);
        double seconds = _failures == 0 ? Interval.TotalSeconds : Math.Min(RetryAfter.TotalSeconds * Math.Pow(2, _failures - 1), Interval.TotalSeconds);
        _nextPoll = now + TimeSpan.FromSeconds(seconds);
    }
}
