/**
 * Unit tests for WincoreServerClient's server-error → WebDriver-error mapping.
 */
import assert from 'node:assert/strict';
import {describe, it, mock} from 'node:test';

import {errors} from 'appium/driver.js';

import {WincoreServerClient} from '../../lib/server/client.js';

const log = {info: mock.fn(), debug: mock.fn(), warn: mock.fn(), error: mock.fn()};

// Drives the client without spawning WincoreServer.exe: a fake process captures the
// request, then the response line is fed through the same stdout buffer path.
async function respondWith(error?: {code: string; message: string}, warning?: string): Promise<unknown> {
  const client = new WincoreServerClient(log);
  const written: string[] = [];
  (client as any).process = {stdin: {write: (s: string) => written.push(s)}};
  const pending = client.sendCommand('expandElement', {elementId: '1.2.3'});
  const {id} = JSON.parse(written[0]);
  const result = error ? undefined : 'element-id';
  (client as any).buffer = JSON.stringify({id, error, warning, result, duration_ms: 1}) + '\n';
  (client as any).processBuffer();
  return pending;
}

describe('WincoreServerClient error mapping', () => {
  it('logs an integrity warning without failing the command that attached the window', async () => {
    const warning = 'Target process 1234 runs at a higher Windows integrity level.';
    assert.equal(await respondWith(undefined, warning), 'element-id');
    assert.deepEqual(log.warn.mock.calls.at(-1)?.arguments, [warning]);
  });

  it('logs the attach warning when the same response carries a WebDriver error', async () => {
    const warning = 'Target process 1234 may be elevated.';
    const error = await respondWith({code: 'NoSuchWindow', message: 'window closed'}, warning).catch((e) => e);
    assert.ok(error instanceof errors.NoSuchWindowError);
    assert.ok(error.message.includes('window closed'));
    assert.deepEqual(log.warn.mock.calls.at(-1)?.arguments, [warning]);
  });

  it('maps InvalidElementState to InvalidElementStateError', async () => {
    const err = await respondWith({code: 'InvalidElementState', message: 'expand had no effect'}).catch((e) => e);
    assert.ok(err instanceof errors.InvalidElementStateError);
    assert.ok(err.message.includes('expand had no effect'));
  });

  it('maps NoSuchWindow to NoSuchWindowError', async () => {
    const err = await respondWith({code: 'NoSuchWindow', message: 'window closed'}).catch((e) => e);
    assert.ok(err instanceof errors.NoSuchWindowError);
    assert.ok(err.message.includes('window closed'));
  });

  it('maps ElementNotAvailable to StaleElementReferenceError', async () => {
    const err = await respondWith({code: 'ElementNotAvailable', message: 'element gone'}).catch((e) => e);
    assert.ok(err instanceof errors.StaleElementReferenceError);
    assert.ok(err.message.includes('element gone'));
  });

  it('still maps PatternNotSupported to UnknownError', async () => {
    const err = await respondWith({code: 'PatternNotSupported', message: 'no pattern'}).catch((e) => e);
    assert.ok(err instanceof errors.UnknownError);
    assert.ok(!(err instanceof errors.InvalidElementStateError));
  });

  it('maps InvalidSelector to InvalidSelectorError', async () => {
    const err = await respondWith({
      code: 'InvalidSelector',
      message: 'Malformed XPath: Expression must evaluate to a node-set.',
    }).catch((e) => e);
    assert.ok(err instanceof errors.InvalidSelectorError);
    assert.ok(err.message.includes('Malformed XPath'));
  });
});
