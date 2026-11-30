import http from 'node:http';
import net from 'node:net';
import path from 'node:path';
import {fileURLToPath} from 'node:url';

import {errors} from 'appium/driver.js';
import {fs, zip, node, tempDir} from 'appium/support.js';

import type {AppiumWincoreDriver} from './driver.js';

export const currentFilename = fileURLToPath(import.meta.url);

export async function findFreePort(start: number, end: number): Promise<number> {
  for (let port = start; port <= end; port++) {
    const free = await new Promise<boolean>((resolve) => {
      const srv = net.createServer();
      srv.once('error', () => resolve(false));
      srv.once('listening', () => srv.close(() => resolve(true)));
      srv.listen(port);
    });
    if (free) {
      return port;
    }
  }
  throw new Error(`No free port available in range ${start}-${end}.`);
}

export const MODULE_NAME = 'appium-wincore-driver';

const FFMPEG_IDLE_TIMEOUT_MS = 30_000;

/**
 * Resolves the path to the bundled ffmpeg binary from the ffmpeg-static package.
 * Used by startRecordingScreen; no system PATH fallback.
 */
export async function getBundledFfmpegPath(driver: AppiumWincoreDriver): Promise<string | null> {
  const ffmpegExecutablePath = driver.caps.ffmpegExecutablePath;

  if (ffmpegExecutablePath) {
    const exists = await fs.exists(ffmpegExecutablePath);
    if (!exists) {
      throw new errors.InvalidArgumentError(`ffmpeg executable not found at: ${ffmpegExecutablePath}`);
    }

    return ffmpegExecutablePath;
  }

  const root = node.getModuleRootSync(MODULE_NAME, currentFilename);
  if (!root) {
    throw new errors.InvalidArgumentError(`Cannot find the root folder of the ${MODULE_NAME} Node.js module`);
  }

  const exePath = path.join(root, 'ffmpeg', 'ffmpeg.exe');

  if (await fs.exists(exePath)) {
    return exePath;
  }

  const tmpRoot = await tempDir.openDir();

  driver.log.info(`ffmpeg: downloading into temp folder ${tmpRoot}`);

  try {
    await fs.mkdir(tmpRoot, {recursive: true});

    driver.log.info(`ffmpeg: fetching latest release info from GitHub`);

    const res = await fetch('https://api.github.com/repos/GyanD/codexffmpeg/releases/latest', {
      headers: {
        accept: 'application/vnd.github+json',
      },
    });

    if (!res.ok) {
      throw new errors.UnknownError(`Failed to fetch ffmpeg release: ${res.status}`);
    }

    driver.log.info(`ffmpeg: parsing release metadata`);

    const release = (await res.json()) as {
      assets: {name: string; browser_download_url: string}[];
    };

    const asset = release.assets?.find((a) => a.name.endsWith('full_build.zip'));

    if (!asset?.browser_download_url) {
      throw new errors.UnknownError('No ffmpeg full_build.zip asset found in latest release');
    }

    driver.log.info(`ffmpeg: downloading ${asset.name}`);

    // Extract while receiving, so no archive is written to the disk
    const abort = new AbortController();
    let idleTimer: NodeJS.Timeout | undefined;
    const resetIdleTimer = () => {
      clearTimeout(idleTimer);
      idleTimer = setTimeout(
        () => abort.abort(new Error(`ffmpeg download stalled for ${FFMPEG_IDLE_TIMEOUT_MS} ms`)),
        FFMPEG_IDLE_TIMEOUT_MS,
      );
    };

    try {
      resetIdleTimer();
      const download = await fetch(asset.browser_download_url, {signal: abort.signal});
      if (!download.ok || !download.body) {
        throw new errors.UnknownError(`Failed to download ${asset.name}: ${download.status} ${download.statusText}`);
      }

      driver.log.info(`ffmpeg: extracting archive`);

      // The timer restarts on every received chunk, so only a stalled download is aborted
      async function* body() {
        for await (const chunk of download.body as AsyncIterable<Uint8Array>) {
          resetIdleTimer();
          yield chunk;
        }
      }
      await zip.extractStreamTo(body(), tmpRoot);
    } finally {
      clearTimeout(idleTimer);
    }

    driver.log.info(`ffmpeg: searching for ffmpeg.exe`);

    const found = await fs.walkDir(
      tmpRoot,
      true,
      (itemPath: string, isDirectory: boolean) =>
        !isDirectory && path.basename(itemPath).toLowerCase() === 'ffmpeg.exe',
    );

    if (!found) {
      throw new errors.UnknownError('ffmpeg.exe not found after extraction');
    }

    driver.log.info(`ffmpeg: moving binary to ${exePath}`);

    await fs.mkdir(path.dirname(exePath), {recursive: true});
    await fs.mv(found, exePath, {mkdirp: true});

    driver.log.info(`ffmpeg: ready at ${exePath}`);

    return exePath;
  } finally {
    driver.log.info(`ffmpeg: cleaning up temp directory`);
    await fs.rimraf(tmpRoot);
  }
}

export async function cdpRequest<T = unknown>(
  this: AppiumWincoreDriver | undefined,
  {host, port, endpoint, timeout},
): Promise<T> {
  if (this?.log) {
    this.log.debug(`Sending request to ${host}:${port}${endpoint}`);
  }

  return new Promise<T>((resolve, reject) => {
    const options = {
      hostname: host,
      port,
      path: endpoint,
      method: 'GET',
      agent: new http.Agent({keepAlive: false}),
      timeout,
    };

    const req = http.request(options, (res) => {
      let data = '';

      res.on('data', (chunk) => {
        data += chunk;
      });

      res.on('end', () => {
        try {
          resolve(JSON.parse(data));
        } catch (err) {
          reject(err);
        }
      });
    });

    req.on('error', reject);

    req.on('timeout', () => {
      req.destroy(new Error('Request timed out'));
    });

    req.end();
  });
}

const CHROME_PATCH_VERSIONS_URL =
  'https://googlechromelabs.github.io/chrome-for-testing/latest-patch-versions-per-build.json';

/**
 * Resolves the latest published ChromeDriver version for the same `MAJOR.MINOR.BUILD` as the
 * browser, as the exact browser patch may have no driver of its own.
 * @returns The version, or `undefined` if the lookup fails or has no match.
 */
export async function resolveChromeDriverVersion(browserVersion: string): Promise<string | undefined> {
  const build = browserVersion.split('.').slice(0, 3).join('.');
  try {
    const response = await fetch(CHROME_PATCH_VERSIONS_URL, {signal: AbortSignal.timeout(10_000)});
    if (!response.ok) {
      return undefined;
    }
    const {builds} = (await response.json()) as {builds?: Record<string, {version?: string}>};
    return builds?.[build]?.version;
  } catch {
    return undefined;
  }
}

const SupportedEasingFunctions = Object.freeze(['linear', 'ease', 'ease-in', 'ease-out', 'ease-in-out']);

export function assertSupportedEasingFunction(value: string) {
  const cubicBezierRegex =
    /^cubic-bezier\(\s*(0|1|0?\.\d+|\d+(\.\d+)?)\s*,\s*(-?0|-?1|-?0?\.\d+|-?\d+(\.\d+)?)\s*,\s*(0|1|0?\.\d+|\d+(\.\d+)?)\s*,\s*(-?0|-?1|-?0?\.\d+|-?\d+(\.\d+)?)\s*\)$/;
  if (!SupportedEasingFunctions.includes(value) && !cubicBezierRegex.test(value)) {
    throw new errors.InvalidArgumentError(
      `Unsupported or invalid easing function '${value}' in appium:smoothPointerMove capability. ` +
        `Supported functions are [${SupportedEasingFunctions.join(', ')}, cubic-bezier(x1,y1,x2,y2)].`,
    );
  }
}

export function assertIntegerCap(capName: string, value: number, min: number): void {
  if (!Number.isInteger(value) || value < min) {
    throw new errors.InvalidArgumentError(
      `Invalid capability '${capName}': must be an integer >= ${min} (got ${value}).`,
    );
  }
}

export function isUwpAppId(appId: string): boolean {
  return appId.includes('!') && appId.includes('_') && !(appId.includes('/') || appId.includes('\\'));
}

export function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, Math.max(ms, 0)));
}

/**
 * Reads PNG image dimensions from a base64-encoded PNG string without any external library.
 * PNG stores width/height as big-endian uint32 at bytes 16–23 of the raw binary
 * (after the 8-byte signature + 4-byte chunk length + 4-byte "IHDR" type).
 */
export function getPngDimensions(base64: string): {width: number; height: number} {
  const buf = Buffer.from(base64, 'base64');
  return {width: buf.readUInt32BE(16), height: buf.readUInt32BE(20)};
}
