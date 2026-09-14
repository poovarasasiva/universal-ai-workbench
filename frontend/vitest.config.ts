import { defineConfig } from 'vitest/config';

/**
 * Test runner configuration.
 *
 * The only thing set here is how many worker processes run at once, and it is set because the
 * default does not survive a constrained machine. Vitest forks one worker per CPU by default; on
 * a developer box already running Docker, a local model and a dev server, that is a dozen Node
 * processes appearing at once on a machine with a few hundred megabytes free. They do not fail
 * cleanly - they time out waiting to start, and the run reports "Failed to start forks worker"
 * with no tests executed, which reads like a broken suite rather than a full machine.
 *
 * Two workers is enough to overlap I/O without the memory spike. The suite takes a few seconds
 * either way, because these are unit tests against jsdom rather than anything heavy.
 *
 * If tests ever become slow enough that this matters, raise it - but measure the machine first.
 */
export default defineConfig({
  test: {
    pool: 'forks',
    poolOptions: {
      forks: {
        maxForks: 2,
        minForks: 1,
      },
    },

    // A worker that cannot start within this window is a resource problem, not a slow test.
    // The default is shorter and turns a busy machine into a confusing failure.
    testTimeout: 20_000,
    hookTimeout: 20_000,
  },
});
