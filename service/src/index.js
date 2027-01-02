import { createBugHandler, pruneBugs } from "./bugs.js";
import { createDownloadsHandler, updateDownloads } from "./downloads.js";
import { answerRetired } from "./retired.js";
import { createBugStore } from "./store-bugs.js";
import { createCountStore } from "./store-count.js";

const bugStore = (env) => (env.BUGS ? createBugStore(env.BUGS) : null);

export default {
  async fetch(request, env, ctx) {
    const { pathname } = new URL(request.url);
    if (request.method.toUpperCase() === "GET" && pathname === "/v1/downloads") {
      return createDownloadsHandler({ listStore: createCountStore(env.DB) })(request);
    }
    if (pathname === "/v1/bug") {
      return createBugHandler({ store: bugStore(env), env })(request, ctx);
    }
    return answerRetired(request);
  },
  async scheduled(controller, env) {
    try {
      await pruneBugs({ store: bugStore(env) });
    } finally {
      await updateDownloads({ listStore: createCountStore(env.DB), nowMs: controller?.scheduledTime });
    }
  },
};
