# Deploying the service

## Bug report inbox

Once, before the first deploy that has the `BUGS` binding:

1. `npx wrangler d1 create wuber-bugs`, and add the `database_id` it prints to the `BUGS` block in `wrangler.toml` (not a secret).
2. `npx wrangler d1 execute wuber-bugs --remote --file schema-bugs.sql`
3. `npx wrangler secret list` shows the names of the secrets. `INSTALL_SALT` and `FEEDBACK_WEBHOOK` must be there; no new one is needed. Without `FEEDBACK_WEBHOOK` reports are stored but nobody is told.
4. `npx wrangler deploy`, then send a test report from `https://wuber.io/bug/` and read it with `node tools/bugs.mjs`.

- **Switch it off:** in the dashboard, Workers & Pages, `wuber-helper`, Settings, Variables: set `BUG_INBOX` to `off`. It works within seconds. Change `wrangler.toml` too, or the next deploy switches it on again.
- **Delete one report** (a player asked): `npx wrangler d1 execute wuber-bugs --remote --command "DELETE FROM bug_reports WHERE id = 'WB-4F7K'"`

## Updating the live service

From the `service/` folder of an up-to-date `main`: `npm test`, then `npx wrangler deploy` (4.69.0 or newer, for `[cache]`).

For the download count (`GET /v1/downloads`):

- Nothing to set up: no secret, no table, no `schema.sql` run. It uses one row of `lists`, made by the scheduled job.
- After deploying, `curl -si https://helper.wuber.io/v1/downloads` answers at once with the counts from the code. Each source is asked once within about an hour: `at` must be newer then. `npx wrangler tail` shows a source that does not answer.
- Should a wrong count ever get in, this puts every source back to the counts in the code, and the next runs count up again. Raise the `floor` numbers and `FLOOR_AT` in `src/downloads.js` and deploy first if they are old:
  ```sh
  npx wrangler d1 execute wuber-helper --remote --command "DELETE FROM lists WHERE realm = '__downloads__'"
  ```

To go back to the previous version: `npx wrangler rollback`.
