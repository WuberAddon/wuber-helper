namespace WuberHelper.Core;

public sealed class Engine(HelperSettings settings, ListClient client, SendLog sendLog, string? settingsPath = null, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<(string Realm, string Faction), RealmList> _heldLists = new();
    private readonly Dictionary<(string Realm, string Faction), string> _etags = new();
    // The poll timer and a saved-file send can both refresh; only one may write Data.lua at a time.
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private (string Folder, DateTimeOffset At)? _lastWrite;
    private static readonly TimeSpan CheckedRewriteEvery = TimeSpan.FromMinutes(1);
    // Two syncs can overlap; only one may send feedback at a time, so no message goes twice.
    private readonly SemaphoreSlim _feedbackGate = new(1, 1);

    // The public server table (server id -> realm type): the last good one is kept; asked for at most once every six hours.
    private SortedDictionary<int, string> _servers = new();
    private DateTimeOffset? _serversAskedAt;
    public static readonly TimeSpan ServersEvery = TimeSpan.FromHours(6);

    public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists => _heldLists;
    public IReadOnlyDictionary<int, string> Servers => _servers;
    public DateTimeOffset? LastFetchedAt { get; private set; }

    // Realm types and sides the service has no list for yet. The window reads this while a refresh may be writing it.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Realm, string Faction), bool> _notOpen = new();

    /// <summary>The service answered that it has no list for this realm type and side yet, so nothing sent for it is on a list.</summary>
    public bool IsListNotOpen(string realm, string faction) => _notOpen.ContainsKey((realm, faction));

    public void SeedHeldList(RealmList list)
    {
        _heldLists[(list.Realm, list.Faction)] = list;
        _etags.Remove((list.Realm, list.Faction));
    }

    public bool LoadCachedLists(string gameClientFolder)
    {
        if (_servers.Count == 0) _servers = DataFileWriter.ReadServers(gameClientFolder);
        (Dictionary<(string Realm, string Faction), RealmList> lists, DateTimeOffset? fetchedAt) = DataFileWriter.Read(gameClientFolder);
        if (lists.Count == 0) return false;
        foreach (var kv in lists)
        {
            _heldLists[kv.Key] = kv.Value;
            _etags.Remove(kv.Key);
        }
        LastFetchedAt = fetchedAt;
        return true;
    }

    public async Task<bool> SyncAsync(IEnumerable<AccountSnapshot> snapshots, string? gameClientFolder, int? interfaceVersion, CancellationToken ct = default)
    {
        if (settings.Paused) return false;
        List<AccountSnapshot> snapList = snapshots.ToList();
        bool ok = await SyncListAsync(snapList, gameClientFolder, interfaceVersion, ct);
        await SendFeedbackAsync(snapList, gameClientFolder, interfaceVersion, ct);
        return ok;
    }

    private async Task<bool> SyncListAsync(List<AccountSnapshot> snapList, string? gameClientFolder, int? interfaceVersion, CancellationToken ct)
    {
        var listMeByChar = new Dictionary<(string Name, string Realm), bool>();
        foreach (CharacterRecord r in CharacterMerge.Merge(snapList))
        {
            var key = (r.Name.ToLowerInvariant(), r.RealmType);
            listMeByChar[key] = listMeByChar.TryGetValue(key, out bool prev) ? prev && r.ListMe : r.ListMe;
        }
        bool settingsChanged = false;
        // Older versions saved one entry per junctioned account folder; keep each character once.
        if (settings.KeepEachCharacterOnce()) settingsChanged = true;
        foreach (CharacterChoice ch in settings.Characters)
        {
            if (CharacterMerge.TryListMe(listMeByChar, ch, out bool listMe) && ch.LastKnownListMe != listMe)
            {
                ch.LastKnownListMe = listMe;
                settingsChanged = true;
            }
        }
        if (settings.PendingForget)
        {
            if (settingsChanged && settingsPath is not null) settings.Save(settingsPath);
            ApiResponse forgetRes = await RetryPendingForgetAsync(ct);
            if (!forgetRes.Ok) return false;
            if (!settings.Characters.Any(c => c.Ticked))
            {
                await RefreshAsync(gameClientFolder, interfaceVersion, ct);
                return true;
            }
            settingsChanged = false;
        }
        foreach (CharacterChoice ch in settings.Characters)
        {
            if (!NameValidator.IsValidName(ch.Name) || !ListRules.IsValidRealmType(ch.Realm) || !ListRules.IsValidFaction(ch.Faction))
            {
                // Not picked yet (realm type or side): nothing for this place, but an old listing elsewhere is still taken off.
                if (ch.PendingOff || ch.PendingOwnerOff || ch.WasListed || ch.SentUnconfirmed)
                {
                    ch.PendingOff = false;
                    ch.PendingOwnerOff = false;
                    ch.WasListed = false;
                    ch.SentUnconfirmed = false;
                    settingsChanged = true;
                }
                if (ch.PreviousFaction is not null && (!ListRules.IsValidRealmType(ch.OldListingRealm) || !ListRules.IsValidFaction(ch.PreviousFaction)))
                {
                    ch.ClearOldListing();
                    settingsChanged = true;
                }
            }
        }
        (SendPayload payload, string json) = PayloadBuilder.FitAndSerialize(PayloadBuilder.Build(snapList, settings, _heldLists, _clock()));
        var sentSet = payload.Chars.Select(c => (c.Name.ToLowerInvariant(), c.Realm, c.Faction)).ToHashSet();
        var relistSet = payload.Chars.Where(c => c.Relist).Select(c => (c.Name.ToLowerInvariant(), c.Realm, c.Faction)).ToHashSet();
        var offSet = payload.Off.Select(o => (o.Name.ToLowerInvariant(), o.Realm, o.Faction)).ToHashSet();
        foreach (CharacterChoice ch in settings.Characters)
        {
            var k = (ch.Name.ToLowerInvariant(), ch.Realm, ch.Faction);
            if (sentSet.Contains(k))
            {
                if (!ch.WasListed && !ch.SentUnconfirmed) { ch.SentUnconfirmed = true; settingsChanged = true; }
                if (ch.PendingOff) { ch.PendingOff = false; settingsChanged = true; }
                if (ch.PendingOwnerOff) { ch.PendingOwnerOff = false; settingsChanged = true; }
            }
            else if (offSet.Contains(k))
            {
                if (!ch.PendingOff) { ch.PendingOff = true; settingsChanged = true; }
            }
        }
        if (settingsChanged && settingsPath is not null) settings.Save(settingsPath);
        ApiResponse res = await client.SendAsync(json, ct);
        sendLog.Append(_clock(), res.StatusCode, json);
        if (res.Ok)
        {
            var takenOffSet = res.TakenOff.Select(t => (t.Name.ToLowerInvariant(), t.Realm, t.Faction)).ToHashSet();
            var takeoffAskedSet = res.TakeoffAsked.Select(t => (t.Name.ToLowerInvariant(), t.Realm, t.Faction)).ToHashSet();
            foreach (CharacterChoice ch in settings.Characters)
            {
                var k = (ch.Name.ToLowerInvariant(), ch.Realm, ch.Faction);
                if (sentSet.Contains(k))
                {
                    if (takenOffSet.Contains(k))
                    {
                        ch.Ticked = false;
                        ch.WasListed = false;
                        ch.SentUnconfirmed = false;
                        ch.PendingOff = false;
                        ch.PendingOwnerOff = false;
                        ch.PendingRelist = false;
                        ch.RemovalAsked = false;
                        ch.TakenOffOnSite = true;
                    }
                    else
                    {
                        ch.WasListed = true;
                        ch.SentUnconfirmed = false;
                        ch.PendingOff = false;
                        ch.PendingOwnerOff = false;
                        ch.PendingRelist = false;
                        ch.TakenOffOnSite = false;
                        if (takeoffAskedSet.Contains(k)) ch.RemovalAsked = true;
                        else if (relistSet.Contains(k)) ch.RemovalAsked = false;
                    }
                }
                else if (offSet.Contains(k))
                {
                    ch.WasListed = false;
                    ch.SentUnconfirmed = false;
                    ch.PendingOff = false;
                    ch.PendingOwnerOff = false;
                    ch.PendingRelist = false;
                    ch.RemovalAsked = false;
                }
                ClearOldSideIfTakenOff(ch, offSet);
            }
            if (settingsPath is not null) settings.Save(settingsPath);
        }
        else if (res.OffApplied && offSet.Count > 0)
        {
            foreach (CharacterChoice ch in settings.Characters)
            {
                var k = (ch.Name.ToLowerInvariant(), ch.Realm, ch.Faction);
                if (offSet.Contains(k))
                {
                    ch.WasListed = false;
                    ch.SentUnconfirmed = false;
                    ch.PendingOff = false;
                    ch.PendingOwnerOff = false;
                    ch.RemovalAsked = false;
                }
                ClearOldSideIfTakenOff(ch, offSet);
            }
            if (settingsPath is not null) settings.Save(settingsPath);
        }
        await RefreshAsync(gameClientFolder, interfaceVersion, ct);
        return res.Ok;
    }

    // The old side or realm type of a character the player moved is done with once the send that took it off has been accepted.
    private static void ClearOldSideIfTakenOff(CharacterChoice ch, HashSet<(string, string, string)> offSet)
    {
        if (ch.PreviousFaction is not null && ch.OldListingRealm is string oldRealm && offSet.Contains((ch.Name.ToLowerInvariant(), oldRealm, ch.PreviousFaction)))
            ch.ClearOldListing();
    }

    private async Task SendFeedbackAsync(List<AccountSnapshot> snapList, string? gameClientFolder, int? interfaceVersion, CancellationToken ct)
    {
        List<FeedbackMessage> waiting = snapList.SelectMany(s => s.Feedback).DistinctBy(m => m.Id).OrderBy(m => m.At).ToList();
        if (waiting.Count == 0) return;
        await _feedbackGate.WaitAsync(ct);
        try
        {
            bool tellAddon = false;
            foreach (FeedbackMessage m in waiting)
            {
                if (settings.Paused) break;
                // Already sent but still saved in the game: the addon has not read feedbackSent yet.
                if (settings.SentFeedback.Contains(m.Id)) { tellAddon = true; continue; }
                string json = PayloadBuilder.SerializeFeedback(new FeedbackPayload(1, settings.Install, m.Id, m.At, m.Ver, m.Text));
                ApiResponse res = await client.SendFeedbackAsync(json, ct);
                sendLog.Append(_clock(), res.StatusCode, json);
                if (res.Ok)
                {
                    settings.RememberSentFeedback(m.Id);
                    if (settingsPath is not null) settings.Save(settingsPath);
                    tellAddon = true;
                }
                // A refused message must not hold up the others; anything else waits for the next sync.
                else if (res.StatusCode != 400) break;
            }
            if (tellAddon) await WriteFeedbackSentAsync(gameClientFolder, interfaceVersion, ct);
        }
        finally { _feedbackGate.Release(); }
    }

    // A refresh only writes Data.lua when a character is listed, so the sent ids are written here from the held lists.
    private async Task WriteFeedbackSentAsync(string? gameClientFolder, int? interfaceVersion, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(gameClientFolder)) return;
        await _refreshGate.WaitAsync(ct);
        try
        {
            if (_heldLists.Count == 0) LoadCachedLists(gameClientFolder);
            List<(string Realm, string Faction)> targets = ListTargets();
            if (targets.Count == 0) targets = _heldLists.Keys.ToList();
            DataFileWriter.Write(gameClientFolder, interfaceVersion, _heldLists, targets, checkedUnixSeconds: (LastFetchedAt ?? _clock()).ToUnixTimeSeconds(), helperVersion: client.HelperVersion, feedbackSent: settings.SentFeedback, servers: _servers);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next fetch must bring the whole list again so it can be written then.
            _etags.Clear();
            _lastWrite = null;
        }
        finally { _refreshGate.Release(); }
    }

    private List<(string Realm, string Faction)> ListTargets() =>
        settings.Characters.Where(c => (c.Ticked || c.WasListed) && ListRules.IsValidRealmType(c.Realm) && ListRules.IsValidFaction(c.Faction)).Select(c => (c.Realm, c.Faction)).Distinct().ToList();

    public async Task<bool> RefreshAsync(string? gameClientFolder, int? interfaceVersion, CancellationToken ct = default)
    {
        if (settings.Paused || string.IsNullOrEmpty(gameClientFolder)) return false;
        await _refreshGate.WaitAsync(ct);
        try { return await RefreshOneAtATimeAsync(gameClientFolder, interfaceVersion, ct); }
        finally { _refreshGate.Release(); }
    }

    private async Task<bool> RefreshOneAtATimeAsync(string gameClientFolder, int? interfaceVersion, CancellationToken ct)
    {
        var targets = ListTargets();
        bool anyUpdated = false;
        bool anyNotModified = false;
        bool serversChanged = await RefreshServersAsync(gameClientFolder, ct);
        foreach ((string realm, string faction) in targets)
        {
            ListFetchResult res = await client.FetchListResultAsync(realm, faction, ct, _etags.GetValueOrDefault((realm, faction)));
            if (res.NoSuchList) KeepWaitingFor(realm, faction);
            else if (res.List is not null || res.StatusCode == 304) _notOpen.TryRemove((realm, faction), out _);
            if (res.List is not null)
            {
                _heldLists[(realm, faction)] = res.List;
                if (res.ETag is not null) _etags[(realm, faction)] = res.ETag;
                else _etags.Remove((realm, faction));
                anyUpdated = true;
            }
            else if (res.StatusCode == 304)
            {
                anyNotModified = true;
            }
        }
        if (serversChanged && !anyUpdated && !anyNotModified)
        {
            // Only the server table moved: it is written on its own, with the lists as they are.
            try
            {
                DataFileWriter.Write(gameClientFolder, interfaceVersion, _heldLists, targets.Count > 0 ? targets : _heldLists.Keys.ToList(), checkedUnixSeconds: (LastFetchedAt ?? _clock()).ToUnixTimeSeconds(), helperVersion: client.HelperVersion, feedbackSent: settings.SentFeedback, servers: _servers);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _serversAskedAt = null;
                return false;
            }
        }
        if (anyUpdated || anyNotModified)
        {
            DateTimeOffset now = _clock();
            // Unchanged lists only move the "checked" time, so that is written at most once a minute.
            if (anyUpdated || _lastWrite is not { } last || last.Folder != gameClientFolder || now - last.At >= CheckedRewriteEvery)
            {
                try
                {
                    DataFileWriter.Write(gameClientFolder, interfaceVersion, _heldLists, targets, checkedUnixSeconds: now.ToUnixTimeSeconds(), helperVersion: client.HelperVersion, feedbackSent: settings.SentFeedback, servers: _servers);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The next fetch must bring the whole list again so it can be written then.
                    _etags.Clear();
                    _lastWrite = null;
                    return false;
                }
                _lastWrite = (gameClientFolder, now);
            }
            LastFetchedAt = now;
        }
        return anyUpdated || anyNotModified;
    }

    /// <summary>
    /// A service that does not know a realm type takes the send, stores the other characters and leaves these out without
    /// a word. They are not on the list, so they stay ticked and unconfirmed: every later send carries them again.
    /// </summary>
    private void KeepWaitingFor(string realm, string faction)
    {
        _notOpen[(realm, faction)] = true;
        bool changed = false;
        foreach (CharacterChoice c in settings.Characters)
        {
            if (!c.Ticked || !c.WasListed || c.Realm != realm || c.Faction != faction) continue;
            c.WasListed = false;
            c.SentUnconfirmed = true;
            changed = true;
        }
        if (changed && settingsPath is not null) settings.Save(settingsPath);
    }

    /// <summary>Asks for the server table when six hours have passed since the last ask; a failed ask keeps the old table. True when the table changed.</summary>
    private async Task<bool> RefreshServersAsync(string gameClientFolder, CancellationToken ct)
    {
        DateTimeOffset now = _clock();
        if (_serversAskedAt is { } asked && now - asked < ServersEvery) return false;
        _serversAskedAt = now;
        if (_servers.Count == 0) _servers = DataFileWriter.ReadServers(gameClientFolder);
        SortedDictionary<int, string>? fresh = await client.FetchServersAsync(ct);
        // An empty table over a held one is not taken: the service only ever has fewer claims by mistake.
        if (fresh is null || (fresh.Count == 0 && _servers.Count > 0)) return false;
        bool changed = !fresh.SequenceEqual(_servers);
        _servers = fresh;
        return changed;
    }

    public async Task<bool> OnSavedFileChangedAsync(string savedFilePath, string gameClientFolder, int? interfaceVersion, CancellationToken ct = default)
    {
        if (settings.Paused) return false;
        SavedFileReadResult read = SavedFileReader.ReadFile(savedFilePath);
        return read.Success && read.Snapshot is not null && await SyncAsync([read.Snapshot], gameClientFolder, interfaceVersion, ct);
    }

    public void AttachWatcher(SavedFileWatcher watcher, string gameClientFolder, int? interfaceVersion) =>
        watcher.FileChanged += path => _ = OnSavedFileChangedAsync(path, gameClientFolder, interfaceVersion);

    public void AttachWatcher(SavedFileWatcher watcher, Func<IReadOnlyList<AccountSnapshot>> readAllSnapshots, string gameClientFolder, int? interfaceVersion) =>
        watcher.FileChanged += path => _ = SyncAsync(readAllSnapshots(), gameClientFolder, interfaceVersion);

    public async Task<ApiResponse> ForgetAsync(CancellationToken ct = default)
    {
        settings.PendingForget = true;
        foreach (CharacterChoice c in settings.Characters) c.Ticked = false;
        if (settingsPath is not null) settings.Save(settingsPath);
        return await RetryPendingForgetAsync(ct);
    }

    private async Task<ApiResponse> RetryPendingForgetAsync(CancellationToken ct)
    {
        string json = PayloadBuilder.SerializeForget(new ForgetPayload(1, settings.Install));
        ApiResponse res = await client.ForgetAsync(settings.Install, ct);
        sendLog.Append(_clock(), res.StatusCode, json);
        if (res.Ok)
        {
            settings.PendingForget = false;
            foreach (CharacterChoice c in settings.Characters) { c.WasListed = false; c.SentUnconfirmed = false; c.PendingOff = false; c.PendingOwnerOff = false; c.PendingRelist = false; c.RemovalAsked = false; c.ClearOldListing(); }
            if (settingsPath is not null) settings.Save(settingsPath);
        }
        return res;
    }
}
