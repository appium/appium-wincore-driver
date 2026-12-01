/**
 * Shared mocks for unit tests: `asyncbox`'s `sleep` becomes a no-op and `node:path`'s `normalize` an identity function,
 * so tests are fast and platform-independent. Call (and await) before importing the code under test.
 * A test file that needs a different `asyncbox` mock must not use this and mock `asyncbox` itself
 * (a module can only be mocked once per process).
 */
import {mock} from 'node:test';

import {mockModule} from './mock.js';

export async function mockCommonModules() {
  const sleep = mock.fn(async (..._args: any[]): Promise<void> => {});
  mockModule('asyncbox', {...(await import('asyncbox')), sleep});

  const actualPath = await import('node:path');
  const normalize = (p: string) => p;
  mockModule('node:path', {...actualPath, default: {...actualPath.default, normalize}, normalize});
  return {sleep};
}
