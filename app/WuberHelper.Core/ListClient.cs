using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WuberHelper.Core;

public sealed record TakenOffEntry(string Name, string Realm, string Faction);

/// <summary>NoSuchList: the service itself answered that it has no list for this realm type (a Helper newer than the service).</summary>
public sealed record ListFetchResult(int StatusCode, RealmList? List, string? ETag = null, bool NoSuchList = false);

public sealed record ApiResponse(bool Ok, int StatusCode, string? Why, string? Error = null, IReadOnlyList<TakenOffEntry>? TakenOff = null, bool OffApplied = false, IReadOnlyList<TakenOffEntry>? TakeoffAsked = null)
{
    public IReadOnlyList<TakenOffEntry> TakenOff { get; init; } = TakenOff ?? Array.Empty<TakenOffEntry>();
    public IReadOnlyList<TakenOffEntry> TakeoffAsked { get; init; } = TakeoffAsked ?? Array.Empty<TakenOffEntry>();
}

public sealed class ListClient : IDisposable
{
    public const string VersionHeader = "X-Wuber-Helper";
    private readonly HttpClient _http;
    private readonly ServiceEndpoints _endpoints;
    private readonly bool _ownsClient;

    /// <summary>This Helper's version, sent with every service request.</summary>
    public string? HelperVersion { get; }

    public ListClient(HttpClient httpClient, ServiceEndpoints? endpoints = null, string? helperVersion = null)
    {
        HelperVersion = helperVersion;
        if (!string.IsNullOrWhiteSpace(helperVersion)) httpClient.DefaultRequestHeaders.TryAddWithoutValidation(VersionHeader, helperVersion);
        _http = httpClient;
        _http.Timeout = TimeSpan.FromSeconds(15);
        _endpoints = endpoints ?? ServiceEndpoints.BuiltIn;
    }

    public ListClient(HttpMessageHandler handler, ServiceEndpoints? endpoints = null, string? helperVersion = null) : this(new HttpClient(handler), endpoints, helperVersion) => _ownsClient = true;

    /// <summary>The newest released Helper according to the service, or null on any error.</summary>
    public async Task<HelperRelease?> FetchLatestAsync(CancellationToken ct = default)
    {
        try
        {
            using HttpResponseMessage res = await _http.GetAsync($"{_endpoints.Service.TrimEnd('/')}/v1/helper/latest", ct);
            if (!res.IsSuccessStatusCode) return null;
            string? body = await HelperSettings.ReadBodyAsync(res.Content, HelperSettings.MaxApiResponseBytes, ct);
            if (body is null) return null;
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("latest", out JsonElement lEl) || lEl.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("url", out JsonElement uEl) || uEl.ValueKind != JsonValueKind.String) return null;
            string latest = lEl.GetString()!, url = uEl.GetString()!;
            return Regex.IsMatch(latest, @"\A[0-9]{1,3}(\.[0-9]{1,3}){2}\z") && HelperSettings.IsAllowedWuberUrl(url) ? new HelperRelease(latest, url) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    public static RealmList? ParseAndValidateList(string json, string expectedRealm, string expectedFaction)
    {
        if (!ListRules.IsValidRealmType(expectedRealm) || !ListRules.IsValidFaction(expectedFaction)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("v", out JsonElement vEl) || !vEl.TryGetInt32(out int v) || v != 1) return null;
            if (!root.TryGetProperty("made", out JsonElement mEl) || !mEl.TryGetInt64(out long made) || made < 0) return null;
            if (!root.TryGetProperty("realm", out JsonElement rEl) || rEl.GetString() != expectedRealm) return null;
            if (!root.TryGetProperty("faction", out JsonElement fEl) || fEl.GetString() != expectedFaction) return null;
            if (!root.TryGetProperty("names", out JsonElement nEl) || nEl.ValueKind != JsonValueKind.Array) return null;

            List<ListEntry> entries = new();
            foreach (JsonElement item in nEl.EnumerateArray())
            {
                if (entries.Count >= DataFileWriter.MaxEntriesPerList) break;
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 4) continue;
                string? name = item[0].ValueKind == JsonValueKind.String ? item[0].GetString() : null;
                string? role = item[1].ValueKind == JsonValueKind.String ? item[1].GetString() : null;
                if (!NameValidator.IsValidName(name) || !ListRules.IsValidRole(role)) continue;
                if (!item[2].TryGetInt64(out long heard) || heard < 0 || !item[3].TryGetInt32(out int place) || place < 0) continue;
                entries.Add(new ListEntry(name!, role!, heard, place));
            }
            return new RealmList(1, made, expectedRealm, expectedFaction, entries, ParseHours(root, entries), ParseChannels(root));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The list's "channels" key: { live, dead[], made }. Anything but channel names is left out.</summary>
    private static ChannelNews? ParseChannels(JsonElement root)
    {
        if (!root.TryGetProperty("channels", out JsonElement cEl) || cEl.ValueKind != JsonValueKind.Object) return null;
        if (!cEl.TryGetProperty("made", out JsonElement mEl) || mEl.ValueKind != JsonValueKind.Number || !mEl.TryGetInt64(out long made) || made < 0) return null;
        string? live = cEl.TryGetProperty("live", out JsonElement lEl) && lEl.ValueKind == JsonValueKind.String && ChannelNames.IsValid(lEl.GetString()) ? lEl.GetString() : null;
        List<string> dead = new();
        if (cEl.TryGetProperty("dead", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in dEl.EnumerateArray())
            {
                if (dead.Count >= ChannelNames.MaxDead) break;
                if (item.ValueKind == JsonValueKind.String && ChannelNames.IsValid(item.GetString())) dead.Add(item.GetString()!);
            }
        }
        return live is not null || dead.Count > 0 ? new ChannelNews(live, dead, made) : null;
    }

    /// <summary>Usual hours from the list's "hours" key: only for drivers in the list, only well-formed codes.</summary>
    private static Dictionary<string, string>? ParseHours(JsonElement root, List<ListEntry> entries)
    {
        if (!root.TryGetProperty("hours", out JsonElement hEl) || hEl.ValueKind != JsonValueKind.Object) return null;
        var drivers = entries.Where(e => e.Role == "d").Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var hours = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty p in hEl.EnumerateObject())
        {
            if (hours.Count >= DataFileWriter.MaxEntriesPerList) break;
            if (!drivers.Contains(p.Name) || p.Value.ValueKind != JsonValueKind.String) continue;
            string? code = p.Value.GetString();
            if (HoursCode.IsValid(code)) hours[p.Name] = code!;
        }
        return hours.Count > 0 ? hours : null;
    }

    /// <summary>
    /// The public server table (GET /v1/servers): server id to realm type. Only ids 1..9999999 with a valid realm type are kept,
    /// at most <see cref="DataFileWriter.MaxServerEntries"/>. Null on any error or a body that is not the table.
    /// </summary>
    public async Task<SortedDictionary<int, string>?> FetchServersAsync(CancellationToken ct = default)
    {
        try
        {
            using HttpResponseMessage res = await _http.GetAsync($"{_endpoints.Service.TrimEnd('/')}/v1/servers", ct);
            if (!res.IsSuccessStatusCode) return null;
            string? body = await HelperSettings.ReadBodyAsync(res.Content, HelperSettings.MaxApiResponseBytes, ct);
            return body is null ? null : ParseServers(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    public static SortedDictionary<int, string>? ParseServers(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("v", out JsonElement vEl) || !vEl.TryGetInt32(out int v) || v != 1) return null;
            if (!root.TryGetProperty("servers", out JsonElement sEl) || sEl.ValueKind != JsonValueKind.Object) return null;
            SortedDictionary<int, string> table = new();
            foreach (JsonProperty p in sEl.EnumerateObject())
            {
                if (table.Count >= DataFileWriter.MaxServerEntries) break;
                if (!int.TryParse(p.Name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int id) || id < 1 || id > PayloadBuilder.MaxServerId) continue;
                string? realm = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                if (ListRules.IsValidRealmType(realm)) table[id] = realm!;
            }
            return table;
        }
        catch (JsonException) { return null; }
    }

    public async Task<ListFetchResult> FetchListResultAsync(string realm, string faction, CancellationToken ct = default, string? etag = null)
    {
        if (!ListRules.IsValidRealmType(realm) || !ListRules.IsValidFaction(faction)) return new ListFetchResult(0, null);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_endpoints.Lists.TrimEnd('/')}/{realm}/{faction}.json");
            if (etag is not null) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using HttpResponseMessage res = await _http.SendAsync(req, ct);
            int code = (int)res.StatusCode;
            RealmList? list = null;
            if (res.IsSuccessStatusCode)
            {
                string? body = await HelperSettings.ReadBodyAsync(res.Content, HelperSettings.MaxListResponseBytes, ct);
                if (body is not null) list = ParseAndValidateList(body, realm, faction);
            }
            bool noSuchList = res.StatusCode == System.Net.HttpStatusCode.NotFound
                && SaysNotFound(await HelperSettings.ReadBodyAsync(res.Content, HelperSettings.MaxApiResponseBytes, ct));
            return new ListFetchResult(code, list, list is null ? null : res.Headers.ETag?.ToString(), noSuchList);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return new ListFetchResult(0, null); }
    }

    // Only the service's own answer counts: any other 404 (a proxy, a page not there for a moment) says nothing about the realm type.
    private static bool SaysNotFound(string? body)
    {
        if (string.IsNullOrEmpty(body)) return false;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("why", out JsonElement why)
                && why.ValueKind == JsonValueKind.String && why.GetString() == "not_found";
        }
        catch (JsonException) { return false; }
    }

    public async Task<RealmList?> FetchListAsync(string realm, string faction, CancellationToken ct = default) =>
        (await FetchListResultAsync(realm, faction, ct)).List;

    public Task<ApiResponse> SendAsync(string jsonBody, CancellationToken ct = default) =>
        PostJsonAsync($"{_endpoints.Service.TrimEnd('/')}/v1/send", jsonBody, ct);

    public Task<ApiResponse> SendFeedbackAsync(string jsonBody, CancellationToken ct = default) =>
        PostJsonAsync($"{_endpoints.Service.TrimEnd('/')}/v1/feedback", jsonBody, ct);

    public Task<ApiResponse> ForgetAsync(string installId, CancellationToken ct = default) =>
        PostJsonAsync($"{_endpoints.Service.TrimEnd('/')}/v1/forget", PayloadBuilder.SerializeForget(new ForgetPayload(1, installId)), ct);

    private async Task<ApiResponse> PostJsonAsync(string url, string jsonBody, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            using HttpResponseMessage res = await _http.PostAsync(url, content, ct);
            bool ok = res.IsSuccessStatusCode;
            string? why = null;
            bool offApplied = false;
            List<TakenOffEntry> takenOff = new();
            List<TakenOffEntry> takeoffAsked = new();
            string? body = await HelperSettings.ReadBodyAsync(res.Content, HelperSettings.MaxApiResponseBytes, ct);
            if (body is null) return new ApiResponse(false, (int)res.StatusCode, null, "Response too large");
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("ok", out JsonElement okEl) && okEl.ValueKind is JsonValueKind.True or JsonValueKind.False) ok = ok && okEl.GetBoolean();
                if (doc.RootElement.TryGetProperty("why", out JsonElement whyEl) && whyEl.ValueKind == JsonValueKind.String) why = whyEl.GetString();
                if (doc.RootElement.TryGetProperty("off_applied", out JsonElement oaEl) && oaEl.ValueKind == JsonValueKind.True) offApplied = true;
                takenOff = ParseEntryList(doc.RootElement, "taken_off");
                takeoffAsked = ParseEntryList(doc.RootElement, "takeoff_asked");
            }
            catch (JsonException) { }
            return new ApiResponse(ok, (int)res.StatusCode, why, TakenOff: takenOff, OffApplied: offApplied, TakeoffAsked: takeoffAsked);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return new ApiResponse(false, 0, null, ex.Message); }
    }

    private static List<TakenOffEntry> ParseEntryList(JsonElement root, string propertyName)
    {
        List<TakenOffEntry> entries = new();
        if (!root.TryGetProperty(propertyName, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
            return entries;
        foreach (JsonElement item in el.EnumerateArray())
        {
            if (entries.Count >= PayloadBuilder.MaxChars) break;
            if (item.ValueKind != JsonValueKind.Object) continue;
            string? name = item.TryGetProperty("name", out JsonElement nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
            string? realm = item.TryGetProperty("realm", out JsonElement rEl) && rEl.ValueKind == JsonValueKind.String ? rEl.GetString() : null;
            string? faction = item.TryGetProperty("faction", out JsonElement fEl) && fEl.ValueKind == JsonValueKind.String ? fEl.GetString() : null;
            if (!NameValidator.IsValidName(name) || !ListRules.IsValidRealmType(realm) || !ListRules.IsValidFaction(faction)) continue;
            entries.Add(new TakenOffEntry(name!, realm!, faction!));
        }
        return entries;
    }

    public void Dispose() { if (_ownsClient) _http.Dispose(); }
}
