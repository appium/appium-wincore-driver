import path from 'node:path';

import type {AppiumLogger} from '@appium/types';
import {errors} from 'appium/driver.js';
import {fs, zip, node, tempDir} from 'appium/support.js';

import {MODULE_NAME} from '../constants.js';

const FFMPEG_IDLE_TIMEOUT_MS = 30_000;
const FFMPEG_RELEASE_URL = 'https://api.github.com/repos/GyanD/codexffmpeg/releases/latest';
const FFMPEG_ARCHIVE_SUFFIX = 'full_build.zip';
const FFMPEG_HINT = 'Set the ffmpegExecutablePath capability to use a local ffmpeg instead.';

type Log = AppiumLogger;
/** The part of the driver needed here (keeps utils independent of the driver class). */
export interface FfmpegHost {
  caps: {ffmpegExecutablePath?: string};
  log: Log;
}
type ReleaseAsset = {name: string; browser_download_url: string};

/**
 * Resolves the ffmpeg executable path for screen recording: the `ffmpegExecutablePath` capability if set,
 * else the copy bundled in the module root, else downloads the latest release there. No system PATH fallback.
 */
export async function getBundledFfmpegPath(driver: FfmpegHost): Promise<string> {
  const customPath = driver.caps.ffmpegExecutablePath;
  if (customPath) {
    if (!(await fs.exists(customPath))) {
      throw new errors.InvalidArgumentError(`ffmpeg executable not found at: ${customPath}`);
    }
    return customPath;
  }

  const root = node.getModuleRootSync(MODULE_NAME, import.meta.filename);
  if (!root) {
    throw new errors.InvalidArgumentError(`Cannot find the root folder of the ${MODULE_NAME} Node.js module`);
  }

  const exePath = path.join(root, 'ffmpeg', 'ffmpeg.exe');
  if (!(await fs.exists(exePath))) {
    await downloadFfmpeg(exePath, driver.log);
  }
  return exePath;
}

/** Downloads the latest release and installs its `ffmpeg.exe` at `exePath`, using a temp folder that is always removed. */
async function downloadFfmpeg(exePath: string, log: Log): Promise<void> {
  const tmpRoot = await tempDir.openDir();
  log.info(`ffmpeg: downloading into temp folder ${tmpRoot}`);

  try {
    await fs.mkdir(tmpRoot, {recursive: true});

    const asset = await fetchLatestAsset(log);
    log.info(`ffmpeg: downloading ${asset.name}`);
    await downloadAndExtract(asset, tmpRoot, log);

    log.info(`ffmpeg: searching for ffmpeg.exe`);
    const found = await fs.walkDir(
      tmpRoot,
      true,
      (itemPath: string, isDirectory: boolean) =>
        !isDirectory && path.basename(itemPath).toLowerCase() === 'ffmpeg.exe',
    );
    if (!found) {
      throw new errors.UnknownError(`ffmpeg.exe not found after extraction. ${FFMPEG_HINT}`);
    }

    log.info(`ffmpeg: moving binary to ${exePath}`);
    await fs.mkdir(path.dirname(exePath), {recursive: true});
    await fs.mv(found, exePath, {mkdirp: true});
    log.info(`ffmpeg: ready at ${exePath}`);
  } finally {
    log.info(`ffmpeg: cleaning up temp directory`);
    await fs.rimraf(tmpRoot);
  }
}

async function fetchLatestAsset(log: Log): Promise<ReleaseAsset> {
  log.info(`ffmpeg: fetching latest release info from GitHub`);
  const res = await fetch(FFMPEG_RELEASE_URL, {headers: {accept: 'application/vnd.github+json'}});
  if (!res.ok) {
    throw new errors.UnknownError(`Failed to fetch ffmpeg release: ${res.status}. ${FFMPEG_HINT}`);
  }

  log.info(`ffmpeg: parsing release metadata`);
  const release = (await res.json()) as {assets?: ReleaseAsset[]};
  const asset = release.assets?.find((a) => a.name.endsWith(FFMPEG_ARCHIVE_SUFFIX));
  if (!asset?.browser_download_url) {
    throw new errors.UnknownError(`No ffmpeg ${FFMPEG_ARCHIVE_SUFFIX} asset found in latest release. ${FFMPEG_HINT}`);
  }
  return asset;
}

/** Streams the archive straight into the extractor, so nothing is written to disk besides the extracted files. */
async function downloadAndExtract(asset: ReleaseAsset, destDir: string, log: Log): Promise<void> {
  const abort = new AbortController();
  let idleTimer: NodeJS.Timeout | undefined;
  const armIdleTimer = () => {
    clearTimeout(idleTimer);
    idleTimer = setTimeout(
      () => abort.abort(new Error(`ffmpeg download stalled for ${FFMPEG_IDLE_TIMEOUT_MS} ms. ${FFMPEG_HINT}`)),
      FFMPEG_IDLE_TIMEOUT_MS,
    );
  };

  // The timer only runs while waiting for the next chunk, not while the extractor processes one
  async function* chunks(body: AsyncIterable<Uint8Array>): AsyncGenerator<Uint8Array, void> {
    const iterator = body[Symbol.asyncIterator]();
    try {
      for (;;) {
        armIdleTimer();
        const next = await iterator.next();
        clearTimeout(idleTimer);
        if (next.done) {
          return;
        }
        yield next.value;
      }
    } finally {
      await iterator.return?.();
    }
  }

  try {
    armIdleTimer();
    const download = await fetch(asset.browser_download_url, {signal: abort.signal});
    if (!download.ok || !download.body) {
      throw new errors.UnknownError(
        `Failed to download ${asset.name}: ${download.status} ${download.statusText}. ${FFMPEG_HINT}`,
      );
    }

    log.info(`ffmpeg: extracting archive`);
    await zip.extractStreamTo(chunks(download.body as AsyncIterable<Uint8Array>), destDir);
  } finally {
    clearTimeout(idleTimer);
  }
}
