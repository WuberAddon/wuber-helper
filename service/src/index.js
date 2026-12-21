import { createD1ListStore, createListHandler, createListRebuilder, runScheduled } from "./lists.js";
import { createServersHandler } from "./servers.js";
import { createHandler } from "./routes.js";
import { createD1Store } from "./store-d1.js";

const takeoffCounters = new Map();
const sendCounters = new Map();
const feedbackCounters = new Map();
const forgetCounters = new Map();
const strikeCounters = new Map();
const pendingRebuilds = new Map();

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);
    if (request.method.toUpperCase() === "GET" && url.pathname.startsWith("/v1/list/")) {
      const listHandler = createListHandler({ listStore: createD1ListStore(env.DB) });
      return listHandler(request);
    }
    if (request.method.toUpperCase() === "GET" && url.pathname === "/v1/servers") {
      return createServersHandler({ listStore: createD1ListStore(env.DB) })(request);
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
    await runScheduled({
      store: createD1Store(env.DB),
      listStore: createD1ListStore(env.DB),
    });
  },
};
