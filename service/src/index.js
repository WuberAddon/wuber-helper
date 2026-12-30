import { createBugHandler, pruneBugs } from "./bugs.js";
import { createD1ListStore, createListHandler, createListRebuilder, runScheduled } from "./lists.js";
import { createServersHandler, SERVERS_SAVE_SEC } from "./servers.js";
import { createHandler } from "./routes.js";
import { createBugStore } from "./store-bugs.js";
import { createD1Store } from "./store-d1.js";

const takeoffCounters = new Map();
const sendCounters = new Map();
const feedbackCounters = new Map();
const forgetCounters = new Map();
const strikeCounters = new Map();
const pendingRebuilds = new Map();

const bugStore = (env) => (env.BUGS ? createBugStore(env.BUGS) : null);

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);
    if (request.method.toUpperCase() === "GET" && url.pathname.startsWith("/v1/list/")) {
      const listHandler = createListHandler({ listStore: createD1ListStore(env.DB) });
      return listHandler(request);
    }
    if (request.method.toUpperCase() === "GET" && url.pathname === "/v1/servers") {
      return createServersHandler({ listStore: createD1ListStore(env.DB), saveSec: SERVERS_SAVE_SEC })(request);
    }
    if (url.pathname === "/v1/bug") {
      return createBugHandler({ store: bugStore(env), env })(request, ctx);
    }
    const store = createD1Store(env.DB);
    const onListsChanged = createListRebuilder({ listStore: createD1ListStore(env.DB), pending: pendingRebuilds });
    const handler = createHandler({
      store,
      env,
      takeoffCounters,
      sendCounters,
      feedbackCounters,
      forgetCounters,
      strikeCounters,
      onListsChanged,
    });
    return handler(request, ctx);
  },
  async scheduled(_controller, env) {
    await pruneBugs({ store: bugStore(env) });
    await runScheduled({
      store: createD1Store(env.DB),
      listStore: createD1ListStore(env.DB),
    });
  },
};
