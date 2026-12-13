// Lua table parser ported from Wuber's tools/build-seeds.js (GPL-3.0-only).
using System.Globalization;
using System.Text;

namespace WuberHelper.Core;

public static class SavedFileReader
{
    public const long MaxFileSizeBytes = 50L * 1024 * 1024;

    public static SavedFileReadResult ReadFile(string filePath, string? accountName = null)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return SavedFileReadResult.Fail("Missing file path.");

        byte[] bytes;
        try
        {
            using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > MaxFileSizeBytes)
            {
                return SavedFileReadResult.Fail("Saved file exceeds the 50 MB limit.");
            }

            bytes = new byte[fs.Length];
            fs.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SavedFileReadResult.Fail(ex.Message);
        }

        Dictionary<string, object?>? wuberDb;
        try
        {
            LuaParser parser = new(bytes);
            wuberDb = parser.ParseWuberDb();
        }
        catch (LuaParseException ex)
        {
            return SavedFileReadResult.Fail(ex.Message);
        }

        string resolvedAccount = accountName ?? InferAccountName(filePath);
        return SavedFileReadResult.Ok(BuildSnapshot(resolvedAccount, wuberDb) with { WrittenAtUtc = WrittenAt(filePath) });
    }

    private static DateTime? WrittenAt(string filePath)
    {
        try { return File.GetLastWriteTimeUtc(filePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string InferAccountName(string filePath)
    {
        string? svDir = Path.GetDirectoryName(filePath);
        string? accDir = svDir is null ? null : Path.GetDirectoryName(svDir);
        return string.IsNullOrEmpty(accDir) ? string.Empty : Path.GetFileName(accDir);
    }

    private static AccountSnapshot BuildSnapshot(string accountName, Dictionary<string, object?>? db)
    {
        if (db is null)
        {
            return new AccountSnapshot(accountName, null, Array.Empty<CharacterRecord>(), Array.Empty<DriverSighting>());
        }

        string? accountRuleset = db.TryGetValue("ruleset", out object? rsObj) && rsObj is string rs && !string.IsNullOrWhiteSpace(rs)
            ? rs.Trim()
            : null;

        List<CharacterRecord> characters = new();
        if (db.TryGetValue("chars", out object? charsObj) && charsObj is Dictionary<string, object?> charsDict)
        {
            HashSet<string> crewNames = new(StringComparer.OrdinalIgnoreCase);
            foreach (object? val in charsDict.Values)
            {
                if (val is not Dictionary<string, object?> entry) continue;
                if (!entry.TryGetValue("crew", out object? crewObj) || crewObj is not Dictionary<string, object?> crewDict) continue;
                foreach (object? mVal in crewDict.Values)
                {
                    if (mVal is Dictionary<string, object?> mEntry
                        && mEntry.TryGetValue("name", out object? mNameObj)
                        && mNameObj is string mName
                        && !string.IsNullOrWhiteSpace(mName))
                    {
                        crewNames.Add(mName.Trim());
                    }
                }
            }

            foreach ((string key, object? val) in charsDict)
            {
                if (val is not Dictionary<string, object?> entry) continue;
                string name = key.Trim();
                if (!NameValidator.IsValidName(name)) continue;

                bool listMe = !entry.TryGetValue("starter", out object? starterObj) || starterObj is not bool s || s;
                bool wasDriver = entry.TryGetValue("drive", out object? driveObj) && driveObj is bool d && d;
                bool isCrew = (entry.TryGetValue("captain", out object? capObj) && capObj is string cap && !string.IsNullOrWhiteSpace(cap))
                    || crewNames.Contains(name);
                // Only the character's own value: WuberDB.ruleset belongs to whichever character logged in last.
                string realmType = entry.TryGetValue("ruleset", out object? crsObj) && crsObj is string crs && !string.IsNullOrWhiteSpace(crs)
                    ? crs.Trim()
                    : AccountSnapshot.UnknownRealmType;

                // The side Wuber saved for the character; anything but "H" or "A" (an older Wuber, no side yet) is no side.
                string? faction = entry.TryGetValue("faction", out object? facObj) && facObj is string fac && ListRules.IsValidFaction(fac)
                    ? fac
                    : null;
                // The server id of the character's GUID: what the game still says about the realm when it names none.
                long? serverId = entry.TryGetValue("server", out object? srvObj) && srvObj is double srv
                    && srv >= 1 && srv <= int.MaxValue && srv == Math.Floor(srv)
                    ? (long)srv
                    : null;

                characters.Add(new CharacterRecord(name, realmType, listMe, wasDriver, isCrew, faction, serverId));
            }
        }

        List<DriverSighting> sightings = new();
        if (db.TryGetValue("seenDrivers", out object? seenObj) && seenObj is Dictionary<string, object?> seenDict)
        {
            foreach (object? val in seenDict.Values)
            {
                if (val is not Dictionary<string, object?> entry) continue;
                if (!entry.TryGetValue("name", out object? nameObj) || nameObj is not string rawName) continue;
                string name = rawName.Trim();
                if (!NameValidator.IsValidName(name)) continue;

                if (!entry.TryGetValue("at", out object? atObj) || atObj is not double atNum || !double.IsFinite(atNum)) continue;

                string realmType = entry.TryGetValue("ruleset", out object? drsObj) && drsObj is string drs && !string.IsNullOrWhiteSpace(drs)
                    ? drs.Trim()
                    : AccountSnapshot.UnknownRealmType;
                bool unlisted = entry.TryGetValue("unlisted", out object? unlObj) && unlObj is bool u && u;

                sightings.Add(new DriverSighting(name, (long)atNum, realmType, unlisted));
            }
        }

        List<FeedbackMessage> feedback = new();
        if (db.TryGetValue("feedback", out object? fbObj) && fbObj is Dictionary<string, object?> fbDict)
        {
            foreach (object? val in fbDict.Values)
            {
                if (val is not Dictionary<string, object?> entry) continue;
                if (!entry.TryGetValue("id", out object? idObj) || idObj is not string id || !FeedbackRules.IsValidId(id)) continue;
                if (!entry.TryGetValue("at", out object? atObj) || atObj is not double atNum || !double.IsFinite(atNum) || atNum < 0) continue;
                if (!entry.TryGetValue("ver", out object? verObj) || verObj is not string ver || !FeedbackRules.IsValidVersion(ver)) continue;
                if (!entry.TryGetValue("text", out object? textObj) || textObj is not string text || !FeedbackRules.IsValidText(text)) continue;
                feedback.Add(new FeedbackMessage(id, (long)atNum, ver, text));
            }
        }

        return new AccountSnapshot(accountName, accountRuleset, characters, sightings, feedback) { Channels = ReadChannelWorlds(db) };
    }

    // WuberDB.chanCycle.worlds["<realm type>|<H or A>"]; anything else (none, or one list for the whole account) is nothing.
    private static List<ChannelWorld> ReadChannelWorlds(Dictionary<string, object?> db)
    {
        List<ChannelWorld> result = new();
        if (!db.TryGetValue("chanCycle", out object? cycleObj) || cycleObj is not Dictionary<string, object?> cycle
            || !cycle.TryGetValue("worlds", out object? worldsObj) || worldsObj is not Dictionary<string, object?> worlds)
        {
            return result;
        }
        foreach ((string key, object? val) in worlds)
        {
            string[] parts = key.Split('|');
            if (val is not Dictionary<string, object?> world || parts.Length != 2
                || !ListRules.IsValidRealmType(parts[0]) || !ListRules.IsValidFaction(parts[1]))
            {
                continue;
            }
            string? live = world.TryGetValue("live", out object? liveObj) && liveObj is string l && ChannelNames.IsValid(l) ? l : null;
            long liveAt = world.TryGetValue("liveAt", out object? atObj) && atObj is double at && double.IsFinite(at) && at > 0 ? (long)at : 0;
            List<DeadChannel> dead = new();
            if (world.TryGetValue("dead", out object? deadObj) && deadObj is Dictionary<string, object?> names)
            {
                foreach ((string name, object? when) in names)
                {
                    if (ChannelNames.IsValid(name) && when is double t && double.IsFinite(t)) dead.Add(new DeadChannel(name, (long)t));
                }
            }
            if (live is null && dead.Count == 0) continue;
            result.Add(new ChannelWorld(parts[0], parts[1], live, liveAt,
                dead.OrderByDescending(d => d.At).ThenBy(d => d.Name, StringComparer.Ordinal).ToList()));
        }
        return result;
    }

    private sealed class LuaParseException(string message) : Exception(message);

    private sealed class LuaParser(byte[] src)
    {
        private const int MaxDepth = 64;
        // An editor may have saved the file with a byte order mark in front: the game reads past it, and so does this.
        private int _i = src.Length >= 3 && src[0] == 0xEF && src[1] == 0xBB && src[2] == 0xBF ? 3 : 0;

        public Dictionary<string, object?>? ParseWuberDb()
        {
            Dictionary<string, object?>? wuberDb = null;
            while (true)
            {
                Skip();
                if (_i >= src.Length) break;
                string name = ReadName();
                Skip();
                if (Peek() != (byte)'=') Fail($"expected '=' after {name}");
                _i++;
                bool keep = name == "WuberDB";
                object? val = ReadValue(0, keep, isWuberDbRoot: keep);
                if (keep) wuberDb = val as Dictionary<string, object?>;
                Skip();
                if (Peek() == (byte)';') _i++;
            }
            return wuberDb;
        }

        private byte Peek(int offset = 0) => _i + offset < src.Length ? src[_i + offset] : (byte)0;

        private Never Fail<Never>(string msg)
        {
            int line = 1;
            for (int k = 0; k < _i && k < src.Length; k++)
            {
                if (src[k] == (byte)'\n') line++;
            }
            throw new LuaParseException($"{msg} at line {line}");
        }

        private void Fail(string msg) => Fail<object>(msg);

        private int LongBracket()
        {
            int j = _i + 1, level = 0;
            while (j < src.Length && src[j] == (byte)'=') { level++; j++; }
            return j < src.Length && src[j] == (byte)'[' ? level : -1;
        }

        private byte[] ReadLong(int level)
        {
            _i += level + 2;
            if (Peek() == (byte)'\r') _i++;
            if (Peek() == (byte)'\n') _i++;
            int start = _i;
            while (_i < src.Length)
            {
                if (src[_i] == (byte)']')
                {
                    int k = _i + 1, eq = 0;
                    while (eq < level && k < src.Length && src[k] == (byte)'=') { eq++; k++; }
                    if (eq == level && k < src.Length && src[k] == (byte)']')
                    {
                        byte[] result = src[start.._i];
                        _i = k + 1;
                        return result;
                    }
                }
                _i++;
            }
            return Fail<byte[]>("unfinished long string");
        }

        private void Skip()
        {
            while (_i < src.Length)
            {
                while (_i < src.Length && src[_i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v') _i++;
                if (Peek() == (byte)'-' && Peek(1) == (byte)'-')
                {
                    _i += 2;
                    if (Peek() == (byte)'[')
                    {
                        int level = LongBracket();
                        if (level >= 0) { ReadLong(level); continue; }
                    }
                    while (_i < src.Length && src[_i] != (byte)'\n') _i++;
                    continue;
                }
                break;
            }
        }

        private string ReadString()
        {
            byte q = src[_i++];
            using MemoryStream ms = new();
            while (true)
            {
                if (_i >= src.Length) Fail("unfinished string");
                byte c = src[_i++];
                if (c == q) break;
                if (c == (byte)'\n') Fail("line break in string");
                if (c != (byte)'\\') { ms.WriteByte(c); continue; }
                if (_i >= src.Length) Fail("unfinished escape");
                byte e = src[_i++];
                switch (e)
                {
                    case (byte)'n': ms.WriteByte((byte)'\n'); break;
                    case (byte)'t': ms.WriteByte((byte)'\t'); break;
                    case (byte)'r': ms.WriteByte((byte)'\r'); break;
                    case (byte)'a': ms.WriteByte(0x07); break;
                    case (byte)'b': ms.WriteByte((byte)'\b'); break;
                    case (byte)'f': ms.WriteByte((byte)'\f'); break;
                    case (byte)'v': ms.WriteByte((byte)'\v'); break;
                    case (byte)'\\': ms.WriteByte((byte)'\\'); break;
                    case (byte)'"': ms.WriteByte((byte)'"'); break;
                    case (byte)'\'': ms.WriteByte((byte)'\''); break;
                    case (byte)'\n': ms.WriteByte((byte)'\n'); break;
                    case (byte)'\r': ms.WriteByte((byte)'\n'); if (Peek() == (byte)'\n') _i++; break;
                    case (byte)'x':
                        if (_i + 2 > src.Length) Fail("bad \\x escape");
                        string hex = Encoding.ASCII.GetString(src, _i, 2);
                        if (!byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte hv)) Fail("bad \\x escape");
                        ms.WriteByte(hv);
                        _i += 2;
                        break;
                    case (byte)'z':
                        while (_i < src.Length && src[_i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v') _i++;
                        break;
                    default:
                        if (e is >= (byte)'0' and <= (byte)'9')
                        {
                            int val = e - '0', digits = 1;
                            while (digits < 3 && Peek() is >= (byte)'0' and <= (byte)'9') { val = val * 10 + (src[_i++] - '0'); digits++; }
                            if (val > 255) Fail("bad decimal escape");
                            ms.WriteByte((byte)val);
                        }
                        else Fail($"bad escape \\{(char)e}");
                        break;
                }
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private double ReadNumber()
        {
            int start = _i;
            if (Peek() == (byte)'-') _i++;
            if (Peek() == (byte)'0' && Peek(1) is (byte)'x' or (byte)'X')
            {
                _i += 2;
                int hexStart = _i;
                while (IsHex(Peek())) _i++;
                if (_i == hexStart) Fail("bad number");
                string hex = Encoding.ASCII.GetString(src, hexStart, _i - hexStart);
                ulong u = ulong.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return src[start] == (byte)'-' ? -(double)u : u;
            }
            int digits = 0;
            while (Peek() is >= (byte)'0' and <= (byte)'9') { _i++; digits++; }
            if (Peek() == (byte)'.') { _i++; while (Peek() is >= (byte)'0' and <= (byte)'9') { _i++; digits++; } }
            if (digits == 0) Fail("bad number");
            if (Peek() is (byte)'e' or (byte)'E')
            {
                _i++;
                if (Peek() is (byte)'+' or (byte)'-') _i++;
                int expDigits = 0;
                while (Peek() is >= (byte)'0' and <= (byte)'9') { _i++; expDigits++; }
                if (expDigits == 0) Fail("bad number");
            }
            string text = Encoding.ASCII.GetString(src, start, _i - start);
            return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        // The game writes a number that is not a number the way the C library prints it: "-nan(ind)" on Windows.
        // One such value (an average of nothing, say) must not make the whole saved file, and so a whole account, unreadable.
        private double SkipNanTag()
        {
            if (Peek() != (byte)'(') return double.NaN;
            int j = _i + 1;
            while (j < src.Length && (IsIdentPart(src[j]))) j++;
            if (j < src.Length && src[j] == (byte)')') _i = j + 1;
            return double.NaN;
        }

        // Older Windows spellings: "1.#INF", "-1.#IND", "1.#QNAN" (read after the "1." part).
        private double? ReadOddNumberTail(bool negative)
        {
            if (Peek() != (byte)'#') return null;
            _i++;
            int start = _i;
            while (IsIdentPart(Peek())) _i++;
            string w = Encoding.ASCII.GetString(src, start, _i - start).ToUpperInvariant();
            if (w == "INF") return negative ? double.NegativeInfinity : double.PositiveInfinity;
            if (w is "IND" or "QNAN" or "SNAN") return double.NaN;
            return Fail<double?>($"unexpected #{w}");
        }

        private static bool IsHex(byte b) => b is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'a' and <= (byte)'f') or (>= (byte)'A' and <= (byte)'F');
        private static bool IsIdentStart(byte b) => b is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (byte)'_';
        private static bool IsIdentPart(byte b) => IsIdentStart(b) || b is >= (byte)'0' and <= (byte)'9';

        private string ReadName()
        {
            if (!IsIdentStart(Peek())) Fail("expected a name");
            int start = _i;
            while (IsIdentPart(Peek())) _i++;
            return Encoding.ASCII.GetString(src, start, _i - start);
        }

        private Dictionary<string, object?>? ReadTable(int depth, bool keep, bool isWuberDbRoot)
        {
            if (depth > MaxDepth) Fail("table nesting too deep");
            _i++; // '{'
            Dictionary<string, object?>? dict = keep ? new Dictionary<string, object?>(StringComparer.Ordinal) : null;
            int nextIndex = 1;
            while (true)
            {
                Skip();
                if (Peek() == (byte)'}') { _i++; break; }
                string? key = null;
                bool hasKey = false;
                if (Peek() == (byte)'[' && LongBracket() < 0)
                {
                    _i++;
                    Skip();
                    object? keyVal = ReadValue(depth + 1, keep: true, isWuberDbRoot: false);
                    if (keyVal is null) Fail("nil table key");
                    Skip();
                    if (Peek() != (byte)']') Fail("expected ']'");
                    _i++;
                    Skip();
                    if (Peek() != (byte)'=') Fail("expected '='");
                    _i++;
                    key = Convert.ToString(keyVal, CultureInfo.InvariantCulture);
                    hasKey = true;
                }
                else if (IsIdentStart(Peek()))
                {
                    int save = _i;
                    string name = ReadName();
                    Skip();
                    if (Peek() == (byte)'=' && Peek(1) != (byte)'=')
                    {
                        _i++;
                        key = name;
                        hasKey = true;
                    }
                    else _i = save;
                }
                if (!hasKey) key = (nextIndex++).ToString(CultureInfo.InvariantCulture);

                Skip();
                bool keepChild = keep && (!isWuberDbRoot || key is "ruleset" or "chars" or "seenDrivers" or "feedback" or "chanCycle");
                object? val = ReadValue(depth + 1, keepChild, isWuberDbRoot: false);
                if (keepChild && key is not null && val is not null) dict![key] = val;

                Skip();
                byte sep = Peek();
                if (sep is (byte)',' or (byte)';') { _i++; continue; }
                if (sep == (byte)'}') { _i++; break; }
                Fail("expected ',' or '}'");
            }
            return dict;
        }

        private object? ReadValue(int depth, bool keep, bool isWuberDbRoot)
        {
            Skip();
            byte c = Peek();
            if (c == (byte)'{') return ReadTable(depth, keep, isWuberDbRoot);
            if (c is (byte)'"' or (byte)'\'') return ReadString();
            if (c == (byte)'[')
            {
                int level = LongBracket();
                if (level >= 0) return Encoding.UTF8.GetString(ReadLong(level));
                Fail("unexpected '['");
            }
            if (c == (byte)'-' || c == (byte)'.' || c is >= (byte)'0' and <= (byte)'9')
            {
                if (c == (byte)'-' && IsIdentStart(Peek(1)))
                {
                    _i++;
                    string w = ReadName();
                    if (w == "inf") return double.NegativeInfinity;
                    if (w == "nan") { SkipNanTag(); return double.NaN; }
                    Fail($"unexpected -{w}");
                }
                double num = ReadNumber();
                return ReadOddNumberTail(negative: c == (byte)'-') ?? num;
            }
            if (IsIdentStart(c))
            {
                string w = ReadName();
                return w switch
                {
                    "true" => true,
                    "false" => false,
                    "nil" => null,
                    "inf" => double.PositiveInfinity,
                    "nan" => SkipNanTag(),
                    _ => Fail<object?>($"unexpected name {w}")
                };
            }
            return Fail<object?>($"unexpected character '{(char)c}'");
        }
    }
}
