/**
 * Unit tests for lib/utils/sleep.ts
 */
import assert from 'node:assert/strict';
import {describe, it, mock} from 'node:test';

import {mockModule} from '../helpers/mock.js';

const sleep = mock.fn(async (..._args: any[]): Promise<void> => {});
mockModule('asyncbox', {...(await import('asyncbox')), sleep});

const {lenientSleep} = await import('../../lib/utils/index.js');

describe('lenientSleep', () => {
  it('passes finite numbers through', async () => {
    await lenientSleep(100);
    assert.deepEqual(sleep.mock.calls.at(-1)?.arguments, [100]);
  });

  for (const [input, expected] of [
    ['500', 500],
    [null, 0],
    [undefined, 0],
    [-5, 0],
    [Number.NaN, 0],
    [Infinity, 0],
    ['abc', 0],
  ] as const) {
    it(`coerces ${String(input)} to ${expected}`, async () => {
      await lenientSleep(input);
      assert.deepEqual(sleep.mock.calls.at(-1)?.arguments, [expected]);
    });
  }
});
