namespace WuberHelper.Core;

public sealed class Engine(HelperSettings settings, ListClient client, SendLog sendLog, string? settingsPath = null, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<(string Realm, string Faction), RealmList> _heldLists = new();

    public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists => _heldLists;
    public DateTimeOffset? LastFetchedAt { get; private set; }

    public void SeedHeldList(RealmList list) => _heldLists[(list.Realm, list.Faction)] = list;

    public bool LoadCachedLists(string gameClientFolder)
    {
        (Dictionary<(string Realm, string Faction), RealmList> lists, DateTimeOffset? fetchedAt) = DataFileWriter.Read(gameClientFolder);
        if (lists.Count == 0) return false;
        foreach (var kv in lists) _heldLists[kv.Key] = kv.Value;
        LastFetchedAt = fetchedAt;
        return true;
    }

    public async Task<bool> SyncAsync(IEnumerable<AccountSnapshot> snapshots, string gameClientFolder, int? interfaceVersion, CancellationToken ct = default)
    {
        if (settings.Paused) return false;
        (SendPayload payload, string json) = PayloadBuilder.FitAndSerialize(PayloadBuilder.Build(snapshots, settings, _heldLists));
        ApiResponse res = await client.SendAsync(json, ct);
        sendLog.Append(_clock(), res.StatusCode, json);
        if (res.Ok)
        {
            var sentSet = payload.Chars.Select(c => (c.Name.ToLowerInvariant(), c.Realm, c.Faction)).ToHashSet();
            var offSet = payload.Off.Select(o => (o.Name.ToLowerInvariant(), o.Realm, o.Faction)).ToHashSet();
            var takenOffSet = res.TakenOff.Select(t => (t.Name.ToLowerInvariant(), t.Realm, t.Faction)).ToHashSet();
            foreach (CharacterChoice ch in settings.Characters)
            {
                var k = (ch.Name.ToLowerInvariant(), ch.Realm, ch.Faction);
                if (sentSet.Contains(k))
                {
                    if (takenOffSet.Contains(k))
                    {
                        ch.Ticked = false;
                        ch.WasListed = false;
                        ch.TakenOffOnSite = true;
                    }
                    else
                    {
                        ch.WasListed = true;
                        ch.TakenOffOnSite = false;
                    }
                }
                else if (offSet.Contains(k))
                {
                    ch.WasListed = false;
                }
            }
            if (settingsPath is not null) settings.Save(settingsPath);
        }
        await RefreshAsync(gameClientFolder, interfaceVersion, ct);
        return true;
    }

    public async Task<bool> RefreshAsync(string gameClientFolder, int? interfaceVersion, CancellationToken ct = default)
    {
        if (settings.Paused) return false;
        var targets = settings.Characters.Where(c => (c.Ticked || c.WasListed) && ListRules.IsValidRealmType(c.Realm) && ListRules.IsValidFaction(c.Faction)).Select(c => (c.Realm, c.Faction)).Distinct().Take(16).ToList();
        bool anyUpdated = false;
        bool anyNotModified = false;
        foreach ((string realm, string faction) in targets)
        {
            ListFetchResult res = await client.FetchListResultAsync(realm, faction, ct);
            if (res.List is not null)
            {
                _heldLists[(realm, faction)] = res.List;
                anyUpdated = true;
            }
            else if (res.StatusCode == 304)
            {
                anyNotModified = true;
            }
        }
        if (anyUpdated)
        {
            DataFileWriter.Write(gameClientFolder, interfaceVersion, _heldLists, targets);
            LastFetchedAt = _clock();
        }
        else if (anyNotModified && LastFetchedAt is null && _heldLists.Count > 0)
        {
            LastFetchedAt = _clock();
        }
        return anyUpdated || anyNotModified;
    }

    public async Task<bool> OnSavedFileChangedAsync(string savedFilePath, string gameClientFolder, int? interfaceVersion, CancellationToken ct = default)
    {
        if (settings.Paused) return false;
        SavedFileReadResult read = SavedFileReader.ReadFile(savedFilePath);
        return read.Success && read.Snapshot is not null && await SyncAsync([read.Snapshot], gameClientFolder, interfaceVersion, ct);
    }

    public void AttachWatcher(SavedFileWatcher watcher, string gameClientFolder, int? interfaceVersion) =>
        watcher.FileChanged += path => _ = OnSavedFileChangedAsync(path, gameClientFolder, interfaceVersion);

    public async Task<ApiResponse> ForgetAsync(CancellationToken ct = default)
    {
        string json = PayloadBuilder.SerializeForget(new ForgetPayload(1, settings.Install));
        ApiResponse res = await client.ForgetAsync(settings.Install, ct);
        sendLog.Append(_clock(), res.StatusCode, json);
        foreach (CharacterChoice c in settings.Characters) { c.Ticked = false; c.WasListed = false; }
        if (settingsPath is not null) settings.Save(settingsPath);
        return res;
    }
}
