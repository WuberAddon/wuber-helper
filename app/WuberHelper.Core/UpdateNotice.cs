namespace WuberHelper.Core;

public sealed record HelperRelease(string Latest, string Url);

/// <summary>Asks the service on start and once a day whether a newer Helper is out. It never downloads or installs anything.</summary>
public sealed class UpdateNotice(ListClient client, HelperSettings settings, Action save)
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(24);
    private DateTimeOffset? _askedAt;
    private HelperRelease? _newer;

    /// <summary>The newer release to show, or null when up to date or dismissed.</summary>
    public HelperRelease? Visible => _newer is not null && _newer.Latest != settings.DismissedUpdate ? _newer : null;

    /// <summary>True when it asked the service this time.</summary>
    public async Task<bool> CheckIfDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        if (settings.Paused || (_askedAt is DateTimeOffset at && now - at < Every)) return false;
        _askedAt = now;
        HelperRelease? release = await client.FetchLatestAsync(ct);
        // A failed check keeps what an earlier one found.
        if (release is not null) _newer = IsNewer(release.Latest, client.HelperVersion) ? release : null;
        return true;
    }

    /// <summary>The release to announce from the tray: given once per version, also across restarts.</summary>
    public HelperRelease? TakeTrayNotice()
    {
        if (Visible is not { } release || release.Latest == settings.NotifiedUpdate) return null;
        settings.NotifiedUpdate = release.Latest;
        save();
        return release;
    }

    public void Dismiss()
    {
        if (_newer is null) return;
        settings.DismissedUpdate = _newer.Latest;
        save();
    }

    private static bool IsNewer(string latest, string? current) =>
        Version.TryParse(latest, out Version? l) && Version.TryParse(current, out Version? c) && l > c;
}
