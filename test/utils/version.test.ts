import assert from 'node:assert/strict';
import {describe, it} from 'node:test';

import {getDriverVersion} from '../../lib/utils/version.js';

describe('getDriverVersion', () => {
  it('should resolve a non-empty version string from package.json and memoize it', async () => {
    const first = await getDriverVersion();
    const second = await getDriverVersion();

    assert.equal(typeof first, 'string');
    assert.match(first, /^\d+\.\d+\.\d+/);
    assert.equal(second, first);
  });
});
