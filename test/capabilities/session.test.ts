import assert from 'node:assert/strict';
import {describe, it, mock} from 'node:test';

import {errors, isErrorType} from 'appium/driver.js';

import {validateSessionCapabilities} from '../../lib/capabilities/session.js';

describe('validateSessionCapabilities', () => {
  const log = {info: mock.fn()};

  it('rejects app together with appTopLevelWindow', () => {
    assert.throws(
      () => validateSessionCapabilities({app: 'Root', appTopLevelWindow: '1'} as any, log),
      (err: unknown) => isErrorType(err, errors.InvalidArgumentError),
    );
  });

  it('rejects an appTopLevelWindow which cannot be a window handle', () => {
    for (const appTopLevelWindow of [0, Number.NaN, true, {}]) {
      assert.throws(
        () => validateSessionCapabilities({appTopLevelWindow} as any, log),
        (err: unknown) => isErrorType(err, errors.InvalidArgumentError),
      );
    }
  });

  it('rejects an unsupported smoothPointerMove', () => {
    assert.throws(
      () => validateSessionCapabilities({smoothPointerMove: 'bounce'} as any, log),
      /Unsupported or invalid easing function/,
    );
  });
});
