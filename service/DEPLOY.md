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

## Updating the live service

For a code-only change (no change to `schema.sql`), from the `service/` folder of an up-to-date `main`:

1. `npm test`
2. `npx wrangler deploy`
3. Check that the list answers with the new headers:
   ```sh
   curl -si https://helper.wuber.io/v1/list/EU-PvE/H.json
   ```
   Send the `etag` it shows back in an `If-None-Match` header: the answer must be `304`.

When a file was added to `migrations/`, run it once before deploying, for example `npx wrangler d1 execute wuber-helper --remote --file migrations/0001-hours.sql` (it adds the usual-hours columns; running it a second time fails harmlessly with "duplicate column name").

When `schema.sql` gained a table, run `npx wrangler d1 execute wuber-helper --remote --file schema.sql` before deploying (it only creates what is missing).

To go back to the previous version: `npx wrangler rollback`.
