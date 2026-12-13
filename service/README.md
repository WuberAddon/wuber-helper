# Wuber Helper List Service

This Cloudflare Worker stores and serves the sixteen Wuber Helper character lists (eight realm types times two factions: Horde `H` and Alliance `A`) at `https://helper.wuber.io`.

## Public vs private

- **Public (anyone can read the list files):** character name, role (`d` driver, `c` clicker, `r` rider), when last heard open, and place number, per realm type and faction; for drivers also their usual hours and a long-session mark (see "Usual hours").
- **Kept privately by the service:** the day each name was last confirmed, the scrambled (salted SHA-256 hash) install number that listed it, removals (name, realm type, why, when, and the scrambled install number), and the day's send counts per scrambled install number.

## What is stored

The D1 database has five tables:

- **`names`**: character name, realm type, faction, role (`d` driver, `c` clicker, `r` rider), last heard open timestamp, place number, last confirmed UTC day, and a salted SHA-256 hash of the install ID that added it.
- **`removed`**: characters taken off via the website (`why = site`, recording the salted hash of the install that added them) or struck by an administrator (`why = strike`), per realm type.
- **`installs`**: daily send and sighting counts per salted install hash, used only for daily rate limits and cleared after the day ends.
- **`lists`**: the prebuilt JSON list body, build timestamp, dirty flag, and version counter for each of the 16 `(realm, faction)` pairs, rebuilt straight after a write marks it dirty and served with `Cache-Control: public, max-age=5` and an `ETag`.

- **`helper_versions`**: how many uploads arrived each day from each Helper version (`none` when it sent no version), and how many of those were not stored. No install numbers, addresses or names.

## Helper versions

- The app sends its version in the `X-Wuber-Helper` header.
- `GET /v1/helper/latest` answers `{"latest":"x.y.z","url":"..."}` from the `HELPER_LATEST` and `HELPER_URL` vars in `wrangler.toml`.
- When `HELPER_MIN_VERSION` is set, an upload from an older Helper, or one sending no version, is answered `200` but not stored. Removals are still applied, and list downloads work for every version. Helpers up to 1.0.6 send no version.
- To read the daily counts (`day` is days since 1 January 1970, UTC):
  ```sh
  npx wrangler d1 execute wuber-helper --remote --command "SELECT day, version, sends, dropped FROM helper_versions ORDER BY day DESC, version"
  ```

## Feedback

A message a player sends from inside the game is forwarded to a private Discord channel through the webhook in the `FEEDBACK_WEBHOOK` Worker secret. Only the words and the Wuber version are forwarded, with mentions switched off. The service does not store or log it. Line breaks and tabs become spaces, other control characters are removed, and the text is cut to 500 characters. Limit: about 5 an hour per address, counted per server copy.

## What is never stored

- Account folder names, file paths, gold, rides, notes, blocks, favourites, chat text, or data from any other addon.
- Raw install IDs (stored only as `SHA-256(INSTALL_SALT + install)`).
- IP or network addresses (never written to the database or any log line; `takeoff` rate limiting uses only an in-memory salted hash per Worker isolate).

## How long a change takes

- A send or removal rebuilds the changed list before it is answered, so the change is there within a few seconds (cache: `max-age=5`).
- A list built less than 5 seconds ago is rebuilt once, about 5 seconds after that build, however many writes arrive meanwhile.
- The scheduled job rebuilds anything still marked dirty every **5 minutes** (the safety net), and every list at least once a day so old usual hours fall off.
- Copies already packaged inside addon downloads stay until the next addon release.

## Usual hours

Worked out only from the sightings Helpers already send (a listed driver's "last heard open"); nothing new is sent. Each driver row keeps a 24-bit mask of the UTC hours it was heard open this week and last week, and the day of its last session of 3 hours or more (sightings up to 2 hours apart count as one session). They live in the `names` row, so they go with the name.

A list file carries them in a separate key after `names`, only for listed drivers heard in the last two weeks, so the v1 part (`v`, `made`, `realm`, `faction`, `names`) is byte for byte what it was:

```json
{"v":1,"made":...,"realm":"EU-PvE","faction":"H","names":[...],"hours":{"Mia Farwalker":"0f0000L"}}
```

Code: 6 hex digits (bit h = heard during UTC hour h in the last two weeks), then `L` when there was a long session in the last two weeks (a bridge candidate).

## Limits

- At most 50 own characters per install.
- At most 60 sends and 1,000 sightings per install per UTC day.
- At most 200 sightings per send request.
- Maximum request body size of 16 KB.
- Website takeoff limit: **about 20 an hour per address (approximate)**, counted per server copy.
- At most 2,000 entries per list file (ordered: drivers newest `last_open` first, then clickers, then riders).
- Any character not confirmed by a Helper for 30 days is automatically removed by the scheduled job.

## How removal works

- **Unticking in the Helper (`POST /v1/send` `off`):** immediately deletes the character if it was added by that install.
- **Forgetting an install (`POST /v1/forget`):** deletes every character added by that install.
- **Website removal (`POST /v1/takeoff`):** accepted only from origin `https://wuber.io`. Deletes the character on both factions for that realm type and records `why = site`. An ordinary send no longer re-lists a site-removed name; instead the send answer includes `taken_off` for that character so the Helper unticks it, and only an explicit send with `"relist": true` from the install that first added it lists it again. (Because the website does not ask for proof of ownership, checking the first install is the closest the service can come to its owner's own Helper.)
- **Administrator strike (`POST /v1/strike`):** requires `Authorization: Bearer <ADMIN_TOKEN>`. Deletes the character on both factions and blocks it from being listed again by any install, even with `"relist": true`, until `undo: true` is sent.

## Endpoints

- `GET /v1/list/<realm>/<faction>.json` — returns the JSON list for one of the 16 `(realm, faction)` pairs (`304` with no body when `If-None-Match` matches its `ETag`), or `404` for an unknown realm type or faction.
- `POST /v1/send` — submits ticked characters, unticked (`off`) characters, and `seen` driver sightings.
- `POST /v1/forget` — removes all names added by an install.
- `POST /v1/feedback` — forwards one feedback message (`503` until `FEEDBACK_WEBHOOK` is set, `502` when Discord does not take it).
- `POST /v1/takeoff` — website removal for both factions of a realm type.
- `POST /v1/strike` — administrator strike or undo.
