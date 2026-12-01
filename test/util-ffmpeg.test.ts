/**
 * Unit tests for the ffmpeg download in lib/utils/ffmpeg.ts
 */
import assert from 'node:assert/strict';
import {mkdtemp} from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import {after, afterEach, before, describe, it, mock} from 'node:test';

import * as support from 'appium/support.js';

import {mockModule} from './helpers/mock.js';

const {fs, zip} = support;
const root = await mkdtemp(path.join(os.tmpdir(), 'wincore-ffmpeg-'));
mockModule('appium/support.js', {...support, node: {...support.node, getModuleRootSync: () => root}});

const {getBundledFfmpegPath} = await import('../lib/utils/index.js');

const driver: any = {caps: {}, log: {info: () => {}, debug: () => {}, warn: () => {}}};
const exePath = path.join(root, 'ffmpeg', 'ffmpeg.exe');
let archive: Buffer;

function mockFetch(downloadStatus = 200) {
  return mock.method(globalThis, 'fetch', async (url: string) =>
    url.includes('api.github.com')
      ? Response.json({assets: [{name: 'ffmpeg-1-full_build.zip', browser_download_url: 'https://dl/x.zip'}]})
      : new Response(downloadStatus === 200 ? new Uint8Array(archive) : null, {status: downloadStatus}),
  );
}

describe('getBundledFfmpegPath download', () => {
  before(async () => {
    const src = await mkdtemp(path.join(os.tmpdir(), 'wincore-ffmpeg-src-'));
    await fs.mkdir(path.join(src, 'ffmpeg-1-full_build', 'bin'), {recursive: true});
    await fs.writeFile(path.join(src, 'ffmpeg-1-full_build', 'bin', 'ffmpeg.exe'), 'binary');
    archive = await zip.toInMemoryZip(src);
    await fs.rimraf(src);
  });

  afterEach(async () => {
    mock.restoreAll();
    await fs.rimraf(path.join(root, 'ffmpeg'));
  });

  after(() => fs.rimraf(root));

  it('streams the archive into the extractor and installs the executable', async () => {
    mockFetch();
    assert.equal(await getBundledFfmpegPath(driver), exePath);
    assert.equal(await fs.readFile(exePath, 'utf8'), 'binary');
  });

  it('does not limit the total download time, only the idle time', async (t) => {
    t.mock.timers.enable({apis: ['setTimeout']});
    mock.method(globalThis, 'fetch', async (url: string, init?: {signal?: AbortSignal}) => {
      if (url.includes('api.github.com')) {
        return Response.json({assets: [{name: 'ffmpeg-1-full_build.zip', browser_download_url: 'https://dl/x.zip'}]});
      }
      const chunks = [archive.subarray(0, 20), archive.subarray(20)];
      return new Response(
        new ReadableStream(
          {
            start(controller) {
              init?.signal?.addEventListener('abort', () => controller.error(init.signal?.reason));
            },
            pull(controller) {
              // Each read takes 20 s: 40 s in total, but the download is never idle for 30 s
              t.mock.timers.tick(20_000);
              const chunk = chunks.shift();
              chunk ? controller.enqueue(chunk) : controller.close();
            },
          },
          // No prefetch, so the clock only advances on reads requested by the consumer
          {highWaterMark: 0},
        ),
      );
    });
    assert.equal(await getBundledFfmpegPath(driver), exePath);
  });

  it('aborts a stalled download', async (t) => {
    t.mock.timers.enable({apis: ['setTimeout']});
    mock.method(globalThis, 'fetch', async (url: string, init?: {signal?: AbortSignal}) => {
      if (url.includes('api.github.com')) {
        return Response.json({assets: [{name: 'ffmpeg-1-full_build.zip', browser_download_url: 'https://dl/x.zip'}]});
      }
      return new Response(
        new ReadableStream({
          start(controller) {
            init?.signal?.addEventListener('abort', () => controller.error(init.signal?.reason));
          },
        }),
      );
    });
    let settled = false;
    const result = assert.rejects(getBundledFfmpegPath(driver), /stalled/).finally(() => (settled = true));
    // Pass the idle timeout once the download has started (after the real file system work)
    while (!settled) {
      await new Promise((resolve) => setImmediate(resolve));
      t.mock.timers.tick(30_000);
    }
    await result;
  });

  it('fails if the archive cannot be downloaded', async () => {
    mockFetch(404);
    await assert.rejects(getBundledFfmpegPath(driver), /Failed to download ffmpeg-1-full_build.zip: 404/);
    assert.equal(await fs.exists(exePath), false);
  });
});
