/**
 * Unit tests for pushFile and pullFile against a temporary directory.
 */
import assert from 'node:assert/strict';
import {existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync} from 'node:fs';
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

  beforeEach(() => {
    tempDir = mkdtempSync(join(tmpdir(), 'wincore-fs-'));
  });

  afterEach(() => {
    rmSync(tempDir, {recursive: true, force: true});
  });

  describe('pushFile', () => {
    it('asserts MODIFY_FS_FEATURE and validates required arguments', async () => {
      const driver = createMockDriver() as any;

      await assert.rejects(pushFile.call(driver, '', 'YWJj'), errors.InvalidArgumentError);
      assertCalledWith(driver.assertFeatureEnabled, MODIFY_FS_FEATURE);

      await assert.rejects(pushFile.call(driver, join(tempDir, 'a.txt'), ''), errors.InvalidArgumentError);
    });

    it('creates missing parent directories, writes decoded content, and overwrites existing files', async () => {
      const driver = createMockDriver() as any;
      const nestedPath = join(tempDir, 'sub', 'dir', 'hello.txt');

      await pushFile.call(driver, nestedPath, Buffer.from('first version', 'utf8').toString('base64'));
      assert.equal(existsSync(nestedPath), true);
      assert.equal(readFileSync(nestedPath, 'utf8'), 'first version');

      await pushFile.call(driver, nestedPath, Buffer.from('second version', 'utf8').toString('base64'));
      assert.equal(readFileSync(nestedPath, 'utf8'), 'second version');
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
    it('asserts MODIFY_FS_FEATURE and rejects missing remotePath', async () => {
      const driver = createMockDriver() as any;
      await assert.rejects(pullFile.call(driver, ''), errors.InvalidArgumentError);
      assertCalledWith(driver.assertFeatureEnabled, MODIFY_FS_FEATURE);
    });

    it('returns base64-encoded content of an existing file and rejects for missing files', async () => {
      const driver = createMockDriver() as any;
      const filePath = join(tempDir, 'note.txt');
      writeFileSync(filePath, 'hello wincore', 'utf8');

      const encoded = await pullFile.call(driver, filePath);
      assert.equal(Buffer.from(encoded, 'base64').toString('utf8'), 'hello wincore');

      await assert.rejects(pullFile.call(driver, join(tempDir, 'missing.txt')), {code: 'ENOENT'});
    });
  });
});
