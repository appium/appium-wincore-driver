/**
 * Unit tests for lib/utils/log-file.ts
 */
import assert from 'node:assert/strict';
import {mkdtemp, readFile, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {basename, join} from 'node:path';
import {afterEach, beforeEach, describe, it, mock} from 'node:test';

import {MODULE_NAME} from '../../lib/constants.js';
import {attachLogFileMirror} from '../../lib/utils/log-file.js';

async function waitForLogContent(
  filePath: string,
  predicate: (content: string) => boolean,
  timeoutMs = 2000,
): Promise<string> {
  const deadline = Date.now() + timeoutMs;
  let lastContent = '';
  while (Date.now() < deadline) {
    try {
      lastContent = await readFile(filePath, 'utf8');
      if (predicate(lastContent)) {
        return lastContent;
      }
    } catch (err) {
      if ((err as NodeJS.ErrnoException).code !== 'ENOENT') {
        throw err;
      }
    }
    await new Promise((resolve) => setTimeout(resolve, 5));
  }
  throw new Error(`Timed out waiting for log content in ${filePath}; last content: ${JSON.stringify(lastContent)}`);
}

describe('attachLogFileMirror', () => {
  let tempDir: string;
  let originalLocalAppData: string | undefined;

  beforeEach(async () => {
    tempDir = await mkdtemp(join(tmpdir(), 'wincore-logfile-'));
    originalLocalAppData = process.env.LOCALAPPDATA;
  });

  afterEach(async () => {
    if (originalLocalAppData === undefined) {
      delete process.env.LOCALAPPDATA;
    } else {
      process.env.LOCALAPPDATA = originalLocalAppData;
    }
    await rm(tempDir, {recursive: true, force: true, maxRetries: 10, retryDelay: 50});
  });

  it('creates missing parent directories, mirrors log calls, and formats strings, objects, circular refs, and Errors', async () => {
    const logPath = join(tempDir, 'nested', 'dir', 'driver.log');
    const origInfo = mock.fn((..._args: unknown[]) => 'info-ret');
    const origError = mock.fn();
    const logger: Record<string, unknown> = {
      info: origInfo,
      error: origError,
      warn: 'not-a-function',
    };

    const mirror = attachLogFileMirror(logger, logPath);
    assert.equal(mirror.path, logPath);

    const circular: Record<string, unknown> = {};
    circular.self = circular;
    const errWithStack = new Error('boom');
    const errNoStack = new Error('no-stack');
    errNoStack.stack = undefined;

    assert.equal((logger.info as (...a: unknown[]) => unknown)('hello', {a: 1}, circular), 'info-ret');
    (logger.error as (...a: unknown[]) => unknown)(errWithStack, errNoStack);
    assert.equal(logger.warn, 'not-a-function');

    mirror.detach();

    assert.equal(origInfo.mock.callCount(), 1);
    assert.equal(origError.mock.callCount(), 1);

    const content = await waitForLogContent(logPath, (text) => text.includes('Error: no-stack'));
    assert.match(content, /\[INFO\] AppiumWincoreDriver log mirror attached at/);
    assert.match(content, /\[INFO\] hello \{"a":1\} \[object Object\]/);
    assert.match(content, /\[ERROR\] .*boom.*Error: no-stack/s);
  });

  it('generates a timestamped session log file when given a trailing-slash directory path', async () => {
    const dirWithSlash = `${join(tempDir, 'logs')}/`;
    const logger = {info: mock.fn()};
    const mirror = attachLogFileMirror(logger, dirWithSlash);
    mirror.detach();

    const content = await waitForLogContent(mirror.path, (text) =>
      text.includes('AppiumWincoreDriver log mirror attached at'),
    );
    assert.match(content, /\[INFO\] AppiumWincoreDriver log mirror attached at/);
    assert.match(basename(mirror.path), /^session-.*\.log$/);
  });

  it('defaults to LOCALAPPDATA/<MODULE_NAME>/session-*.log when value is boolean true', async () => {
    process.env.LOCALAPPDATA = join(tempDir, 'localappdata');
    const logger = {debug: mock.fn()};
    const mirror = attachLogFileMirror(logger, true);
    mirror.detach();

    assert.ok(mirror.path.startsWith(join(tempDir, 'localappdata', MODULE_NAME)));
    assert.match(basename(mirror.path), /^session-.*\.log$/);
    const content = await waitForLogContent(mirror.path, (text) =>
      text.includes('AppiumWincoreDriver log mirror attached at'),
    );
    assert.match(content, /\[INFO\] AppiumWincoreDriver log mirror attached at/);
  });

  it('restores own and prototype logger methods on detach, stops mirroring, and makes detach idempotent', async () => {
    const logPath = join(tempDir, 'restore.log');
    const protoDebug = mock.fn();
    const proto = {debug: protoDebug};
    const ownInfo = mock.fn();
    const logger = Object.assign(Object.create(proto) as Record<string, unknown>, {info: ownInfo});

    const mirror = attachLogFileMirror(logger, logPath);
    assert.notEqual(logger.info, ownInfo);
    assert.equal(Object.prototype.hasOwnProperty.call(logger, 'debug'), true);

    (logger.info as (...a: unknown[]) => void)('before-detach');
    mirror.detach();
    // Second detach is a safe no-op
    mirror.detach();

    assert.equal(logger.info, ownInfo);
    assert.equal(Object.prototype.hasOwnProperty.call(logger, 'debug'), false);
    assert.equal(logger.debug, protoDebug);

    (logger.info as (...a: unknown[]) => void)('after-detach');

    const content = await waitForLogContent(logPath, (text) => text.includes('before-detach'));
    assert.equal(content.includes('after-detach'), false);
  });

  for (const detachFirst of [false, true]) {
    it(`warns once and restores the logger when the file fails ${detachFirst ? 'after' : 'before'} detach`, async () => {
      const {promise: warned, resolve} = Promise.withResolvers<void>();
      const info = mock.fn();
      const warn = mock.fn(() => resolve());
      const logger = {info, warn};

      // A folder cannot be written as a file, and the stream reports that only later
      const mirror = attachLogFileMirror(logger, tempDir);
      if (detachFirst) {
        mirror.detach();
      }
      await warned;

      assert.equal(logger.info, info);
      assert.equal(logger.warn, warn);
      logger.info('after the error');
      mirror.detach();
      assert.equal(info.mock.callCount(), 1);
      assert.equal(warn.mock.callCount(), 1);
    });
  }
});
