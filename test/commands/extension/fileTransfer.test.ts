/**
 * Unit tests for pushFile and pullFile against a temporary directory.
 */
import assert from 'node:assert/strict';
import {access, mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {afterEach, beforeEach, describe, it} from 'node:test';

import {errors} from 'appium/driver.js';

import {MODIFY_FS_FEATURE} from '../../../lib/constants.js';
import {createMockDriver} from '../../fixtures/driver.js';
import {assertCalledWith} from '../../helpers/mock.js';
import {createUser32Mock, mockUser32} from '../../helpers/user32.js';

mockUser32(createUser32Mock());
const {pullFile, pushFile} = await import('../../../lib/commands/extension.js');

describe('pushFile / pullFile', () => {
  let tempDir: string;

  beforeEach(async () => {
    tempDir = await mkdtemp(join(tmpdir(), 'wincore-fs-'));
  });

  afterEach(async () => {
    await rm(tempDir, {recursive: true, force: true, maxRetries: 10, retryDelay: 50});
  });

  describe('pushFile', () => {
    it('blocks file writes before touching disk when MODIFY_FS_FEATURE is disabled', async () => {
      const driver = createMockDriver() as any;
      driver.assertFeatureEnabled.mock.mockImplementation(() => {
        throw new Error('modify_fs feature is not enabled');
      });
      const blockedPath = join(tempDir, 'blocked', 'secret.txt');

      await assert.rejects(
        pushFile.call(driver, blockedPath, Buffer.from('nope', 'utf8').toString('base64')),
        /modify_fs feature is not enabled/,
      );
      assertCalledWith(driver.assertFeatureEnabled, MODIFY_FS_FEATURE);
      await assert.rejects(access(blockedPath), {code: 'ENOENT'});
      await assert.rejects(access(join(tempDir, 'blocked')), {code: 'ENOENT'});
    });

    it('validates required arguments', async () => {
      const driver = createMockDriver() as any;

      await assert.rejects(pushFile.call(driver, '', 'YWJj'), errors.InvalidArgumentError);
      assertCalledWith(driver.assertFeatureEnabled, MODIFY_FS_FEATURE);

      await assert.rejects(pushFile.call(driver, join(tempDir, 'a.txt'), ''), errors.InvalidArgumentError);
    });

    it('creates missing parent directories, writes decoded content, and overwrites existing files', async () => {
      const driver = createMockDriver() as any;
      const nestedPath = join(tempDir, 'sub', 'dir', 'hello.txt');

      await pushFile.call(driver, nestedPath, Buffer.from('first version', 'utf8').toString('base64'));
      await assert.doesNotReject(access(nestedPath));
      assert.equal(await readFile(nestedPath, 'utf8'), 'first version');

      await pushFile.call(driver, nestedPath, Buffer.from('second version', 'utf8').toString('base64'));
      assert.equal(await readFile(nestedPath, 'utf8'), 'second version');
    });

    it('round-trips binary data without corruption via pushFile -> pullFile', async () => {
      const driver = createMockDriver() as any;
      const binPath = join(tempDir, 'payload.bin');
      const payload = Buffer.from([0x00, 0x01, 0x02, 0x7f, 0x80, 0xfe, 0xff]);

      await pushFile.call(driver, binPath, payload.toString('base64'));
      const pulled = await pullFile.call(driver, binPath);
      assert.deepEqual(Buffer.from(pulled, 'base64'), payload);
    });
  });

  describe('pullFile', () => {
    it('blocks reading an existing file when MODIFY_FS_FEATURE is disabled', async () => {
      const driver = createMockDriver() as any;
      driver.assertFeatureEnabled.mock.mockImplementation(() => {
        throw new Error('modify_fs feature is not enabled');
      });
      const existingPath = join(tempDir, 'existing.txt');
      await writeFile(existingPath, 'sensitive', 'utf8');

      await assert.rejects(pullFile.call(driver, existingPath), /modify_fs feature is not enabled/);
      assertCalledWith(driver.assertFeatureEnabled, MODIFY_FS_FEATURE);
    });

    it('rejects missing remotePath', async () => {
      const driver = createMockDriver() as any;
      await assert.rejects(pullFile.call(driver, ''), errors.InvalidArgumentError);
      assertCalledWith(driver.assertFeatureEnabled, MODIFY_FS_FEATURE);
    });

    it('returns base64-encoded content of an existing file and rejects for missing files', async () => {
      const driver = createMockDriver() as any;
      const filePath = join(tempDir, 'note.txt');
      await writeFile(filePath, 'hello wincore', 'utf8');

      const encoded = await pullFile.call(driver, filePath);
      assert.equal(Buffer.from(encoded, 'base64').toString('utf8'), 'hello wincore');

      await assert.rejects(pullFile.call(driver, join(tempDir, 'missing.txt')), {code: 'ENOENT'});
    });
  });
});
