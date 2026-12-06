/**
 * Unit tests for lib/utils/log-file.ts
 */
import assert from 'node:assert/strict';
import {existsSync, mkdtempSync, readFileSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {basename, join} from 'node:path';
import {afterEach, beforeEach, describe, it, mock} from 'node:test';

import {MODULE_NAME} from '../../lib/constants.js';
import {attachLogFileMirror} from '../../lib/utils/log-file.js';

async function waitForFileFlush() {
  await new Promise((resolve) => setTimeout(resolve, 40));
}

describe('attachLogFileMirror', () => {
  let tempDir: string;
  let originalLocalAppData: string | undefined;

  beforeEach(() => {
    tempDir = mkdtempSync(join(tmpdir(), 'wincore-logfile-'));
    originalLocalAppData = process.env.LOCALAPPDATA;
  });

  afterEach(async () => {
    if (originalLocalAppData === undefined) {
      delete process.env.LOCALAPPDATA;
    } else {
      process.env.LOCALAPPDATA = originalLocalAppData;
    }
    await waitForFileFlush();
    rmSync(tempDir, {recursive: true, force: true});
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
    await waitForFileFlush();

    assert.equal(origInfo.mock.callCount(), 1);
    assert.equal(origError.mock.callCount(), 1);

    const content = readFileSync(logPath, 'utf8');
    assert.match(content, /\[INFO\] AppiumWincoreDriver log mirror attached at/);
    assert.match(content, /\[INFO\] hello \{"a":1\} \[object Object\]/);
    assert.match(content, /\[ERROR\] .*boom.*Error: no-stack/s);
  });

  it('generates a timestamped session log file when given a trailing-slash directory path', async () => {
    const dirWithSlash = `${join(tempDir, 'logs')}/`;
    const logger = {info: mock.fn()};
    const mirror = attachLogFileMirror(logger, dirWithSlash);
    mirror.detach();
    await waitForFileFlush();

    assert.equal(existsSync(mirror.path), true);
    assert.match(basename(mirror.path), /^session-.*\.log$/);
  });

  it('defaults to LOCALAPPDATA/<MODULE_NAME>/session-*.log when value is boolean true', async () => {
    process.env.LOCALAPPDATA = join(tempDir, 'localappdata');
    const logger = {debug: mock.fn()};
    const mirror = attachLogFileMirror(logger, true);
    mirror.detach();
    await waitForFileFlush();

    assert.ok(mirror.path.startsWith(join(tempDir, 'localappdata', MODULE_NAME)));
    assert.match(basename(mirror.path), /^session-.*\.log$/);
    assert.equal(existsSync(mirror.path), true);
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

    mirror.detach();
    // Second detach is a safe no-op
    mirror.detach();

    assert.equal(logger.info, ownInfo);
    assert.equal(Object.prototype.hasOwnProperty.call(logger, 'debug'), false);
    assert.equal(logger.debug, protoDebug);

    (logger.info as (...a: unknown[]) => void)('after-detach');
    await waitForFileFlush();

    const content = readFileSync(logPath, 'utf8');
    assert.equal(content.includes('after-detach'), false);
  });
});
