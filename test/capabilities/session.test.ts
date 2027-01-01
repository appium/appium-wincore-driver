import assert from 'node:assert/strict';
import {describe, it, mock} from 'node:test';

import {errors, isErrorType} from 'appium/driver.js';

import {normalizeSessionCapabilities, validateSessionCapabilities} from '../../lib/capabilities/session.js';

describe('normalizeSessionCapabilities', () => {
  it('stringifies a numeric appTopLevelWindow in alwaysMatch and every firstMatch candidate', () => {
    const caps = {
      alwaysMatch: {'appium:appTopLevelWindow': 1},
      firstMatch: [{'appium:appTopLevelWindow': 2}, {}, {'appium:appTopLevelWindow': '3'}],
    };

    normalizeSessionCapabilities(caps as any, {warn: mock.fn()});

    assert.deepEqual(caps, {
      alwaysMatch: {'appium:appTopLevelWindow': '1'},
      firstMatch: [{'appium:appTopLevelWindow': '2'}, {}, {'appium:appTopLevelWindow': '3'}],
    });
  });

  it('warns about different prefixed and unprefixed values', () => {
    const warn = mock.fn();

    normalizeSessionCapabilities({alwaysMatch: {app: 'a', 'appium:app': 'b'}} as any, {warn});

    assert.equal(warn.mock.callCount(), 1);
  });
});

describe('validateSessionCapabilities', () => {
  const log = {info: mock.fn()};

  it('rejects app together with appTopLevelWindow', () => {
    assert.throws(
      () => validateSessionCapabilities({app: 'Root', appTopLevelWindow: '1'} as any, log),
      (err: unknown) => isErrorType(err, errors.InvalidArgumentError),
    );
  });

  it('rejects an unsupported smoothPointerMove', () => {
    assert.throws(
      () => validateSessionCapabilities({smoothPointerMove: 'bounce'} as any, log),
      /Unsupported or invalid easing function/,
    );
  });
});
