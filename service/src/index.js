import { createD1ListStore, createListHandler, runScheduled } from "./lists.js";
import { createHandler } from "./routes.js";
import { createD1Store } from "./store-d1.js";

const takeoffCounters = new Map();
const sendCounters = new Map();

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (request.method.toUpperCase() === "GET" && url.pathname.startsWith("/v1/list/")) {
      const listHandler = createListHandler({ listStore: createD1ListStore(env.DB) });
      return listHandler(request);
    }
    const store = createD1Store(env.DB);
    const handler = createHandler({ store, env, takeoffCounters, sendCounters });
    return handler(request);
  },
  async scheduled(_controller, env) {
    await runScheduled({
      store: createD1Store(env.DB),
      listStore: createD1ListStore(env.DB),
    });
  },
};
