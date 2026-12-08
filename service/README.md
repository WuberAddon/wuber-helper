# Wuber Helper List Service

This Cloudflare Worker stores and serves the sixteen Wuber Helper character lists (eight realm types times two factions: Horde `H` and Alliance `A`).

## What is stored

The D1 database has four tables:

- **`names`**: character name, realm type, faction, role (`d` driver, `c` clicker, `r` rider), last heard open timestamp, place number, last confirmed UTC day, and a salted SHA-256 hash of the install ID that added it.
- **`removed`**: characters taken off via the website (`why = site`, recording the salted hash of the install that added them) or struck by an administrator (`why = strike`), per realm type.
- **`installs`**: daily send and sighting counts per salted install hash, used only for daily rate limits and cleared after the day ends.
- **`lists`**: the prebuilt JSON list body, build timestamp, and dirty flag for each of the 16 `(realm, faction)` pairs, rebuilt every 15 minutes when marked dirty and served with `Cache-Control: public, max-age=300`.

## What is never stored

- Account folder names, file paths, gold, rides, notes, blocks, favourites, chat text, or data from any other addon.
- Raw install IDs (stored only as `SHA-256(INSTALL_SALT + install)`).
- IP or network addresses (never written to the database or any log line; `takeoff` rate limiting uses only an in-memory salted hash per Worker isolate).

## Limits

- At most 50 own characters per install.
- At most 60 sends and 1,000 sightings per install per UTC day.
- At most 200 sightings per send request.
- Maximum request body size of 16 KB.
- At most 20 `takeoff` requests per hour per hashed address.
- At most 2,000 entries per list file (ordered: drivers newest `last_open` first, then clickers, then riders).
- Any character not confirmed by a Helper for 30 days is automatically removed by the scheduled job.

## How removal works

- **Unticking in the Helper (`POST /v1/send` `off`):** immediately deletes the character if it was added by that install.
- **Forgetting an install (`POST /v1/forget`):** deletes every character added by that install.
- **Website removal (`POST /v1/takeoff`):** accepted only from origin `https://wuber.io`. Deletes the character on both factions for that realm type and records `why = site`. Because the website does not ask for proof of ownership, the character stays off until a `send` from the install that first added it lists it again.
- **Administrator strike (`POST /v1/strike`):** requires `Authorization: Bearer <ADMIN_TOKEN>`. Deletes the character on both factions and blocks it from being listed again by any install until `undo: true` is sent.

## Endpoints

- `GET /v1/list/<realm>/<faction>.json` — returns the JSON list for one of the 16 `(realm, faction)` pairs, or `404` for an unknown realm type or faction.
- `POST /v1/send` — submits ticked characters, unticked (`off`) characters, and `seen` driver sightings.
- `POST /v1/forget` — removes all names added by an install.
- `POST /v1/takeoff` — website removal for both factions of a realm type.
- `POST /v1/strike` — administrator strike or undo.
