import assert from 'node:assert/strict';
import {describe, it, mock} from 'node:test';

import type {InitialOpts, W3CDriverCaps} from '@appium/types';
import {errors, isErrorType} from 'appium/driver.js';

import type {WincoreDriverConstraints} from '../lib/capabilities/constraints.js';
import {createUser32Mock, mockUser32} from './helpers/user32.js';

// The driver loads lib/winapi/user32.ts (koffi, `user32.dll`), which can't load off-Windows
mockUser32(createUser32Mock());
const {AppiumWincoreDriver} = await import('../lib/driver.js');

type TestCaps = W3CDriverCaps<WincoreDriverConstraints>;

function makeCaps(extra: Record<string, unknown> = {}): TestCaps {
  return {
    alwaysMatch: {
      platformName: 'Windows',
      'appium:automationName': 'Wincore',
      'appium:app': 'Root',
      ...extra,
    },
  } as unknown as TestCaps;
}

describe('AppiumWincoreDriver.createSession error wrapping', () => {
  it('wraps StaleElementReferenceError from startServerSession into SessionNotCreatedError', async () => {
    const driver = new AppiumWincoreDriver({} as InitialOpts);
    const original = new errors.StaleElementReferenceError('Element is no longer available');
    const deleteSpy = mock.method(driver, 'deleteSession', async () => {});
    mock.method(driver, 'startServerSession', async () => {
      throw original;
    });

    await assert.rejects(
      () => driver.createSession(makeCaps({'appium:app': undefined, 'appium:appTopLevelWindow': '0x1234'})),
      (err: unknown) => {
        assert.ok(isErrorType(err, errors.SessionNotCreatedError));
        assert.ok(err instanceof Error);
        assert.match(err.message, /Element is no longer available/);
        assert.strictEqual(err.cause, original);
        return true;
      },
    );
    assert.equal(deleteSpy.mock.callCount(), 1);
  });

  it('wraps UnknownError from startServerSession into SessionNotCreatedError', async () => {
    const driver = new AppiumWincoreDriver({} as InitialOpts);
    const original = new errors.UnknownError('Application window did not appear in the UI Automation tree');
    const deleteSpy = mock.method(driver, 'deleteSession', async () => {});
    mock.method(driver, 'startServerSession', async () => {
      throw original;
    });

    await assert.rejects(
      () => driver.createSession(makeCaps()),
      (err: unknown) => {
        assert.ok(isErrorType(err, errors.SessionNotCreatedError));
        assert.ok(err instanceof Error);
        assert.match(err.message, /did not appear in the UI Automation tree/);
        assert.strictEqual(err.cause, original);
        return true;
      },
    );
    assert.equal(deleteSpy.mock.callCount(), 1);
  });

  it('reports the first error if the cleanup fails too', async () => {
    const driver = new AppiumWincoreDriver({} as InitialOpts);
    mock.method(driver, 'startServerSession', async () => {
      throw new errors.UnknownError('Cannot start WincoreServer');
    });

    await assert.rejects(
      () => driver.createSession(makeCaps({'appium:postrun': {script: 'exit'}})),
      /Cannot start WincoreServer/,
    );
  });

  it('wraps plain Error and non-Error rejections into SessionNotCreatedError', async () => {
    for (const thrown of [new Error('unexpected failure'), 'raw string failure', null]) {
      const driver = new AppiumWincoreDriver({} as InitialOpts);
      mock.method(driver, 'deleteSession', async () => {});
      mock.method(driver, 'startServerSession', async () => {
        throw thrown;
      });

      await assert.rejects(
        () => driver.createSession(makeCaps()),
        (err: unknown) => {
          assert.ok(isErrorType(err, errors.SessionNotCreatedError));
          assert.ok(err instanceof Error);
          const expectedMsg = thrown instanceof Error ? thrown.message : String(thrown);
          assert.ok(err.message.includes(expectedMsg));
          if (thrown instanceof Error) {
            assert.strictEqual(err.cause, thrown);
          }
          return true;
        },
      );
    }
  });

  it('rethrows an existing SessionNotCreatedError without double-wrapping', async () => {
    const driver = new AppiumWincoreDriver({} as InitialOpts);
    const original = new errors.SessionNotCreatedError('Already wrapped');
    mock.method(driver, 'deleteSession', async () => {});
    mock.method(driver, 'startServerSession', async () => {
      throw original;
    });

    await assert.rejects(
      () => driver.createSession(makeCaps()),
      (err: unknown) => {
        assert.strictEqual(err, original);
        return true;
      },
    );
  });

  it('preserves InvalidArgumentError from capability validation unchanged', async () => {
    const driver = new AppiumWincoreDriver({} as InitialOpts);
    const deleteSpy = mock.method(driver, 'deleteSession', async () => {});
    const startSpy = mock.method(driver, 'startServerSession', async () => {});

    await assert.rejects(
      () => driver.createSession(makeCaps({'appium:appTopLevelWindow': '0x1234'})),
      (err: unknown) => {
        assert.ok(isErrorType(err, errors.InvalidArgumentError));
        assert.ok(err instanceof Error);
        assert.match(err.message, /Specify either app or appTopLevelWindow/);
        return true;
      },
    );
    assert.equal(startSpy.mock.callCount(), 0);
    assert.equal(deleteSpy.mock.callCount(), 1);
  });
});

describe('AppiumWincoreDriver.createSession capabilities', () => {
  it('accepts a numeric appTopLevelWindow', async () => {
    const driver = new AppiumWincoreDriver({} as InitialOpts);
    mock.method(driver, 'startServerSession', async () => {});

    await driver.createSession(makeCaps({'appium:app': undefined, 'appium:appTopLevelWindow': 1234}));

    assert.strictEqual(driver.caps.appTopLevelWindow, 1234);
    await driver.deleteSession();
  });
});

describe('AppiumWincoreDriver.validateDesiredCaps', () => {
  it('rejects the capabilities before the session starts', async () => {
    const driver = new AppiumWincoreDriver({} as InitialOpts);
    const postrunSpy = mock.method(driver, 'executePowerShellScript', async () => '');

    await assert.rejects(
      driver.createSession(makeCaps({'appium:appTopLevelWindow': '1', 'appium:postrun': {script: 'exit'}})),
      /Specify either app or appTopLevelWindow/,
    );

    assert.equal(postrunSpy.mock.callCount(), 0);
  });
});

describe('AppiumWincoreDriver.deleteSession', () => {
  it('cleans up and reports the error if the postrun script fails', async () => {
    const driver = new AppiumWincoreDriver({} as InitialOpts);
    mock.method(driver, 'startServerSession', async () => {});
    await driver.createSession(makeCaps({'appium:postrun': {script: 'exit 1'}}));
    const dispose = mock.fn(async () => {});
    const sendCommand = async () => {
      throw new Error('postrun failed');
    };
    driver.serverClient = {sendCommand, dispose} as any;
    const detach = mock.fn();
    driver._logFileMirror = {path: '', detach};

    await assert.rejects(driver.deleteSession(), /postrun failed/);

    assert.equal(dispose.mock.callCount(), 1);
    assert.equal(driver.sessionId, null);
    assert.equal(detach.mock.callCount(), 1);
  });
});
