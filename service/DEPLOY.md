# Deploying the Wuber Helper list service

Run these commands from the `service/` folder. Secrets belong only in Worker secrets — never put them in a file, a commit, a chat line, or a log.

1. Sign in to Cloudflare:
   ```sh
   npx wrangler login
   ```
2. Create the D1 database:
   ```sh
   npx wrangler d1 create wuber-helper
   ```
   Copy the `database_id` it prints and paste it into `wrangler.toml` (the database ID is not a secret).
3. Apply the schema to the remote database:
   ```sh
   npx wrangler d1 execute wuber-helper --remote --file schema.sql
   ```
4. Set the two Worker secrets:
   ```sh
   npx wrangler secret put ADMIN_TOKEN
   npx wrangler secret put INSTALL_SALT
   ```
   Use a random string of at least 16 characters for `INSTALL_SALT`.
5. Deploy the Worker (this also attaches the custom domain `helper.wuber.io`):
   ```sh
   npx wrangler deploy
   ```
6. In the Cloudflare dashboard, open **Workers & Pages**, select `wuber-helper`, open **Settings** -> **Domains**, and check that `helper.wuber.io` is listed (add it there if it is not).
7. Open `https://helper.wuber.io/v1/list/EU-PvE/H.json`: it must show `{"v":1,...,"names":[]}`. Then report `live`.

## Feedback channel

The feedback route needs one more Worker secret, the webhook address of the private Discord channel. Paste it only at the prompt:

```sh
npx wrangler secret put FEEDBACK_WEBHOOK
```

Until it is set the route answers `503` and Helpers keep their messages for the next try.

## Bug report inbox

Once, before the first deploy that has the `BUGS` binding:

1. `npx wrangler d1 create wuber-bugs`, and add the `database_id` it prints to the `BUGS` block in `wrangler.toml` (not a secret).
2. `npx wrangler d1 execute wuber-bugs --remote --file schema-bugs.sql`
3. `npx wrangler secret list` shows the names of the secrets. `INSTALL_SALT` and `FEEDBACK_WEBHOOK` must be there; no new one is needed. Without `FEEDBACK_WEBHOOK` reports are stored but nobody is told.
4. `npx wrangler deploy`, then send a test report from `https://wuber.io/bug/` and read it with `node tools/bugs.mjs`.

- **Switch it off:** in the dashboard, Workers & Pages, `wuber-helper`, Settings, Variables: set `BUG_INBOX` to `off`. It works within seconds. Change `wrangler.toml` too, or the next deploy switches it on again.
- **Delete one report** (a player asked): `npx wrangler d1 execute wuber-bugs --remote --command "DELETE FROM bug_reports WHERE id = 'WB-4F7K'"`

## Updating the live service

For a code-only change (no change to `schema.sql`), from the `service/` folder of an up-to-date `main`:

1. `npm test`
2. `npx wrangler deploy`
3. Check that the list answers with the new headers:
   ```sh
   curl -si https://helper.wuber.io/v1/list/EU-PvE/H.json
   ```
   Send the `etag` it shows back in an `If-None-Match` header: the answer must be `304`.

When `schema.sql` gained a table, run `npx wrangler d1 execute wuber-helper --remote --file schema.sql` before deploying (it only creates what is missing).

For the channel news and the cache in front of the Worker:

- Run the `schema.sql` command above first: it adds the `channel_reports` table. Without it the Worker still works, only without channel news.
- `wrangler.toml` has `[cache] enabled = true`, which needs wrangler 4.69.0 or newer (`npx wrangler@latest deploy`).
- After deploying, ask for a list twice: `curl -si https://helper.wuber.io/v1/list/EU-PvE/H.json`. The second answer should show `cf-cache-status: HIT`. Then send its `etag` in `If-None-Match`: the answer should be `304`.
- A cached answer runs no Worker code and reads nothing from D1, but it may still count towards the free plan's daily requests. Watch the request count in the dashboard.

For the server table (`GET /v1/servers`, filled from the `servers` field of Helper sends):

- Run `npx wrangler d1 execute wuber-helper --remote --file schema.sql` before deploying: it adds the `server_claims` table. Without it the Worker still takes sends, only the claims are not stored and the table stays empty.
- After deploying: `curl -si https://helper.wuber.io/v1/servers` answers `{"v":1,"made":...,"servers":{}}` with `cache-control: public, max-age=3600`. A server shows up once three installs name the same realm type for it and that realm has more than half of that server's claims.
- Claims older than 60 days are deleted by the daily cron; `/v1/forget` deletes the install's claims.

For the download count (`GET /v1/downloads`):

- Nothing to set up: no secret, no table, no `schema.sql` run. It uses one row of `lists`, made by the scheduled job.
- After deploying, `curl -si https://helper.wuber.io/v1/downloads` answers at once with the counts from the code. Each source is asked once within about an hour: `at` must be newer then. `npx wrangler tail` shows a source that does not answer.
- Should a wrong count ever get in, this puts every source back to the counts in the code, and the next runs count up again. Raise the `floor` numbers and `FLOOR_AT` in `src/downloads.js` and deploy first if they are old:
  ```sh
  npx wrangler d1 execute wuber-helper --remote --command "DELETE FROM lists WHERE realm = '__downloads__'"
  ```

To go back to the previous version: `npx wrangler rollback`.
