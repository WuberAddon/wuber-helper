import { createHandler } from "./routes.js";
import { createD1Store } from "./store-d1.js";

const takeoffCounters = new Map();

export default {
  async fetch(request, env) {
    const store = createD1Store(env.DB);
    const handler = createHandler({ store, env, takeoffCounters });
    return handler(request);
  },
};
