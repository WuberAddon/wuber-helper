# Wuber Helper List Service

This Cloudflare Worker stores and serves the twenty Wuber Helper character lists (ten realm types times two factions: Horde `H` and Alliance `A`) at `https://helper.wuber.io`.

## Public vs private

- **Public (anyone can read the list files):** character name, role (`d` driver, `c` clicker, `r` rider), when last heard open, and place number, per realm type and faction.
- **Kept privately by the service:** the day each name was last confirmed, the scrambled (salted SHA-256 hash) install number that listed it, removals (name, realm type, why, when, and the scrambled install number), and the day's send counts per scrambled install number.

## What is stored

The D1 database has seven tables:

- **`names`**: character name, realm type, faction, role (`d` driver, `c` clicker, `r` rider), last heard open timestamp, place number, last confirmed UTC day, and a salted SHA-256 hash of the install ID that added it.
- **`removed`**: characters taken off via the website (`why = site_ask` for active owners, `why = site_unowned` for stale entries and names on no list), by the owner (`why = owner_off`), or struck by an administrator (`why = strike`), per realm type.
- **`installs`**: daily send, sighting, new-name, written-row and takeoff counts per salted install hash or salted address hash (IPv6 by its `/56`), used only for daily rate limits and cleared after the UTC day ends.
- **`lists`**: the prebuilt JSON list body, build timestamp, dirty flag, and version counter for each of the 20 `(realm, faction)` pairs, rebuilt straight after a write marks it dirty and served with `Cache-Control: public, max-age=5` and an `ETag`. Two more rows keep the finished server table (`__servers__`) and the download counts (`__downloads__`).
- **`helper_versions`**: how many uploads arrived each day from each Helper version (`none` when it sent no version), and how many of those were not stored. No install numbers, addresses or names. Pruned after 365 days.
- **`channel_reports`**: per-world Wuber channel status reports per salted install hash, deleted after 7 days or by `/v1/forget`.
- **`server_claims`**: numeric server ID to realm type mappings per salted install hash, deleted after 60 days or by `/v1/forget`.

## Helper versions

- The app sends its version in the `X-Wuber-Helper` header.
- `GET /v1/helper/latest` answers `{"latest":"x.y.z","url":"..."}` from the `HELPER_LATEST` and `HELPER_URL` vars in `wrangler.toml`.
- When `HELPER_MIN_VERSION` is set, an upload from an older Helper, or one sending no version, is answered `200` but not stored. Removals are still applied, and list downloads work for every version. Helpers up to 1.0.6 send no version.
- To read the daily counts (`day` is days since 1 January 1970, UTC):
  ```sh
  npx wrangler d1 execute wuber-helper --remote --command "SELECT day, version, sends, dropped FROM helper_versions ORDER BY day DESC, version"
  ```

## Feedback

A message a player sends from inside the game is forwarded to a private Discord channel through the webhook in the `FEEDBACK_WEBHOOK` Worker secret. Only the words and the Wuber version are forwarded, with mentions and embeds switched off. The service does not store or log it. Line breaks and tabs become spaces, other control and format characters are removed, and the text is cut to 500 characters. Limit: 5 an hour per address.

## Bug reports

`https://wuber.io/bug/` sends a report a player pasted to `POST /v1/bug` as `{ "v": 1, "report": "...", "note": "..." }`. The answer is `{ "ok": true, "id": "WB-4F7K" }`. The Worker has no route that gives a report back: only the owner of the Cloudflare account can read them.

- **Stored** in a database of its own (`wuber-bugs`, binding `BUGS`, `schema-bugs.sql`): number, time, Wuber version, up to three first lines, the player's words and the report (gzipped). The scheduled job deletes it after **60 days**. If more than 400 MB are stored, the oldest days go sooner.
- **Notice:** the number, the version and those lines go to the private Discord channel of the `FEEDBACK_WEBHOOK` secret, in a text box, with mentions, links and embeds made harmless. Without the secret, or when Discord does not answer, the report is stored all the same.
- **Accepted** only from origin `https://wuber.io`, as plain text without control characters: report up to 150,000 characters, words up to 1,000, body up to 512 KB.
- **Limits:** 5 a minute and 20 a day per address, 1,000 a day and 40 MB a day in all. The address is counted as a salted hash that is different every day, is never stored with a report and is deleted after the day ends.
- **Switch:** the `BUG_INBOX` var. Anything but `on` answers `503`, and the page points to Discord.

Read them on a PC signed in with `npx wrangler login` (nothing else is needed, and the script only reads):

```sh
node tools/bugs.mjs            # the newest 30
node tools/bugs.mjs WB-4F7K    # one in full; add --out <folder> to save it as a file
```

## What is never stored

- Account folder names, file paths, gold, rides, notes, blocks, favourites, chat text, or data from any other addon (a bug report holds what its player pasted).
- Raw install IDs (stored only as `SHA-256(INSTALL_SALT + install)`).
- Raw IP or network addresses (never stored or logged; daily per-address rate limits store only a salted SHA-256 hash of the address or IPv6 `/56` prefix in `installs` for the current UTC day, deleted after the day ends).

## How long a change takes

- A send or removal rebuilds the changed list before it is answered, so the change is there within a few seconds (cache: `max-age=5`); Cloudflare's cache in front of the Worker may answer with the previous list for up to a minute more.
- A list built less than 5 seconds ago is rebuilt once, about 5 seconds after that build, however many writes arrive meanwhile.
- The scheduled job rebuilds anything still marked dirty every **15 minutes** (the safety net).
- Copies already packaged inside addon downloads stay until the next addon release.

## Limits

- At most 50 own characters per install.
- At most 60 sends and 1,000 sightings per install per UTC day.
- At most 200 sightings per send request.
- At most 100 new names per address and 5,000 in all per UTC day.
- Database rows written per UTC day: **2,000 per address** and **40,000 in all** for everything. Uploads from one address are counted one by one, also when they arrive together. After that only names the install already lists are refreshed, once a day each, up to 1,000 rows more per address and **6,000 in all**. Removals always work. The numbers are in `src/check.js`.
- Once half of the 40,000 is used, a driver's "last heard" time moves in steps of 10 minutes.
- Maximum request body size of 16 KB.
- Website takeoff limit: **5 an hour and 10 a day per address**, with a 24-hour cooldown on legacy relisted entries.
- At most 2,000 entries per list file (ordered: drivers newest `last_open` first, then clickers, then riders).
- Any character not confirmed by a Helper for 30 days is automatically removed by the scheduled job.

## Who holds a name

- The first install to list a character holds it, on both sides of that realm type, until it has not confirmed the name for 7 days.
- `POST /v1/send` answers `refused: [{ name, realm, faction, why }]` for each sent character that is not on the list: `other_helper` (another install holds it), `taken_off` (a removal still holds it) or `too_many` (over 50). A Helper that does not know the field ignores it. An administrator strike is not reported.

## How removal works

A removal and its record are written in one database transaction, and an upload looks at both again while it writes.

- **Unticking in the Helper (`POST /v1/send` `off`):** immediately deletes the character if it was added by that install.
- **"Remove it" in the Helper (`off` with `owner_off: true`):** counts only from the install whose listing stands, or was just taken off by the website. Other installs cannot list the name for 7 days, except one whose own listing still stands; the first one that lists it afterwards receives `takeoff_asked`, so its player is asked. The same install may list it again at any time. While another install holds the other side, only the own row is deleted.
- **Forgetting an install (`POST /v1/forget`):** deletes every character added by that install.
- **Website removal (`POST /v1/takeoff`):** accepted only from origin `https://wuber.io` with `Sec-Fetch-Site: same-site`. Always deletes the character on both factions for that realm type, whoever listed it, and answers `removed: true`, or `removed: false` when it was on no list. It records:
  - `why = site_ask` when the listing was confirmed within 7 days: others cannot list the name for 7 days. The owner's next send re-lists the character and receives `takeoff_asked` so the Helper can ask the player whether to keep it off.
  - `why = site_unowned` when it was older: others cannot list the name for 7 days.
  - `why = site_unowned` without an install when the name was on no list: held for 12 hours, and not again until it has been listed.
- **Administrator strike (`POST /v1/strike`):** requires `Authorization: Bearer <ADMIN_TOKEN>`. Deletes the character on both factions and blocks it from being listed again by any install, even with `"relist": true`, until `undo: true` is sent. The undo lifts any other removal too.

## Endpoints

- `GET /v1/list/<realm>/<faction>.json` — returns the JSON list for one of the 20 `(realm, faction)` pairs (`304` with no body when `If-None-Match` matches its `ETag`), or `404` for an unknown realm type or faction.
- `GET /v1/downloads` — the addon's total downloads (see "Download count").
- `POST /v1/send` — submits ticked characters, unticked (`off`) characters, and `seen` driver sightings.
- `POST /v1/forget` — removes all names added by an install.
- `POST /v1/feedback` — forwards one feedback message (`503` until `FEEDBACK_WEBHOOK` is set, `502` when Discord does not take it).
- `POST /v1/bug` — stores one bug report from the website (`503` when switched off or not set up).
- `POST /v1/takeoff` — website removal for both factions of a realm type.
- `POST /v1/strike` — administrator strike or undo.

## Channel news

A send may carry `channels`: per realm type and faction, the Wuber chat channel that works (`live`) and those that do not (`dead`). Only names that start with `Wuber` are taken, so never a character name. A report counts only from an install with a name on that list; one is kept per install and list.

A list then has an extra key, `"channels": { "live": "...", "dead": [...], "made": time }`, built from the reports of the last 6 hours: `live` needs more than half of those who name one, a dead name needs two installs, at most 12 dead names. Reports are deleted after 7 days, and at once by `/v1/forget`.

## Download count

`GET /v1/downloads` answers `{"total": 1849303, "at": 1798896600000}`: the addon's downloads on CurseForge, Wago and GitHub together, and when one of them last gave a good count (milliseconds). The answer is cached for 5 minutes and may be read by `https://wuber.io`. While the database cannot be read it is `503 {"error":"no count yet"}`. Nothing about the visitor is read, logged or stored.

- **Asked by the scheduled job**, after its other work, one source per run: CurseForge (through cfwidget) every 30 minutes, Wago and GitHub once an hour. No key is needed. At most 96 rows a day are written; they are not part of the 40,000.
- **Each source keeps its own last good count.** No answer in 8 seconds, an answer that is too long, no whole number or a lower number changes nothing, so the total never goes down. Before the first good answer the counts in `src/downloads.js` (`floor`) are used.
- **Jumps:** growth of up to 2% (at least 500) is taken at once, plus 5% for each day since the last good count, 50% at most. A bigger jump counts after 6 good readings in a row that agree (within that 2%), or 48 when it at least doubles the count. A normal or lower reading in between starts it again.
- **Logs:** one short line (`download count not read`, `held` or `not saved`) with the source's name.
