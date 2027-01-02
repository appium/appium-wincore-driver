import path from 'node:path';

import {strongbox} from '@appium/strongbox';
import type {ChromedriverOpts} from 'appium-chromedriver';
import {Chromedriver, installDriverFromCdn} from 'appium-chromedriver';
import {errors} from 'appium/driver.js';
import {fs} from 'appium/support.js';
import {sleep} from 'asyncbox';

import {CHROMEDRIVER_ALLOW_ANY_EXECUTABLE_FEATURE, MODULE_NAME} from '../constants.js';
import type {AppiumWincoreDriver} from '../driver.js';
import {cdpRequest, resolveChromeDriverVersion} from '../utils/index.js';

const NATIVE_APP = 'NATIVE_APP';
const WEBVIEW = 'WEBVIEW';
const WEBVIEW_BASE = `${WEBVIEW}_`;
const WEBVIEW_HINT_THRESHOLD = 3;

/**
 * Gets the name of the currently active context (`NATIVE_APP` or a `WEBVIEW_<id>` handle).
 * @returns The current context name.
 */
export async function getCurrentContext(this: AppiumWincoreDriver): Promise<string> {
  return (this.currentContext ??= NATIVE_APP);
}

/**
 * Switches the active context. Switching to `NATIVE_APP` (or omitting the name) stops any
 * running Chromedriver/proxy; switching to a `WEBVIEW_<id>` handle resolves the matching
 * Chromium/Edge webview via CDP, resolves (downloads or reuses) a matching chromedriver/edgedriver
 * executable, and starts proxying WebDriver commands to it.
 * @param name - The context name to switch to, or `null`/omitted for `NATIVE_APP`.
 * @returns Resolves once the context switch (and, for webviews, chromedriver startup) completes.
 */
export async function setContext(this: AppiumWincoreDriver, name?: string | null): Promise<void> {
  if (!name || name === NATIVE_APP) {
    await stopChromedriver.call(this);
    return;
  }

  const webViewDetails = await this.getWebViewDetails();
  const pageId = name.replace(WEBVIEW_BASE, '');
  const page = webViewDetails.pages?.find((p) => p.id === pageId);
  if (!page) {
    throw new errors.InvalidArgumentError(`Web view not found: ${name}`);
  }

  const {browserType, browserVersion} = resolveBrowserVersion(webViewDetails);
  this.log.debug(`Type: ${browserType}, Version: ${browserVersion}`);

  const executable = await getDriverExecutable.call(this, browserType, browserVersion);
  const chromedriverOpts: ChromedriverOpts & {details?: WebViewDetails} = {
    executable,
    // chromedriver >= 11 rejects executables missing from its checksum allowlist
    allowUnverifiedExecutable: this.isFeatureEnabled(CHROMEDRIVER_ALLOW_ANY_EXECUTABLE_FEATURE),
    details: webViewDetails,
  };
  if (this.basePath) {
    chromedriverOpts.reqBasePath = this.basePath;
  }

  // Stop any active Chromedriver before starting a new one so direct WEBVIEW -> WEBVIEW
  // switches do not leak an orphaned driver process.
  if (this.chromedriver) {
    await stopChromedriver.call(this);
  }

  const debuggerAddress = (page.webSocketDebuggerUrl ?? '').replace('ws://', '').split('/')[0];
  const options = {debuggerAddress};
  const caps = {
    'ms:edgeOptions': options,
    'goog:chromeOptions': options,
  };

  const cd = await startChromedriver.call(this, chromedriverOpts, caps);
  this.currentContext = name;
  this.proxyReqRes = cd.proxyReq.bind(cd);
  this.proxyCommand = cd.jwproxy.command.bind(cd.jwproxy);
  this.jwpProxyActive = true;
}

/**
 * Stops the active Chromedriver instance (if any) and clears proxy/context state.
 * @param resetContext - Context value to restore (`NATIVE_APP` by default, or `null` on session teardown).
 */
export async function stopChromedriver(
  this: AppiumWincoreDriver,
  resetContext: string | null = NATIVE_APP,
): Promise<void> {
  const cd = this.chromedriver;
  this.chromedriver = null;
  this.jwpProxyActive = false;
  this.proxyReqRes = null;
  this.proxyCommand = null;
  this.currentContext = resetContext;
  if (cd) {
    await cd.stop();
  }
}

/**
 * Lists all available contexts: the native app plus one `WEBVIEW_<id>` entry per open
 * webview page discovered via CDP.
 * @returns The list of available context names.
 */
export async function getContexts(this: AppiumWincoreDriver): Promise<string[]> {
  const webViewDetails = await this.getWebViewDetails();
  return [NATIVE_APP, ...(webViewDetails.pages?.map((page) => `${WEBVIEW_BASE}${page.id}`) ?? [])];
}

export interface WebViewDetails {
  /**
   * Web view details as returned by /json/version CDP endpoint
   * @example
   * {
   *  "Browser": "Edg/145.0.3800.97",
   *  "Protocol-Version": "1.3",
   *  "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36 Edg/145.0.0.0",
   *  "V8-Version": "14.5.40.9",
   *  "WebKit-Version": "537.36 (@f4c49d5241f148220b99eb7f045ac370a1694a15)",
   *  "webSocketDebuggerUrl": "ws://localhost:10900/devtools/browser/7039e1b9-f75d-44eb-8583-7279c107bb18"
   * }
   */
  info?: CDPVersionResponse;

  /**
   * Web view details as returned by /json/list CDP endpoint
   * @example // TODO: change example to not include Spotify / use mock data
   * [ {
   *    "description": "",
   *    "devtoolsFrontendUrl": "https://chrome-devtools-frontend.appspot.com/serve_rev/@80be69ef794ba862ff256b0b23f051cbbc32e1ed/inspector.html?ws=localhost:9222/devtools/page/21C6035BC3E0A67D0BB6AE10F4A66D4A",
   *    "faviconUrl": "https://xpui.app.spotify.com/favicon.ico",
   *    "id": "21C6035BC3E0A67D0BB6AE10F4A66D4A",
   *    "title": "Spotify - Web Player: Music for everyone",
   *    "type": "page",
   *    "url": "https://xpui.app.spotify.com/index.html",
   *    "webSocketDebuggerUrl": "ws://localhost:9222/devtools/page/21C6035BC3E0A67D0BB6AE10F4A66D4A"
   * }, {
   *    "description": "",
   *    "devtoolsFrontendUrl": "https://chrome-devtools-frontend.appspot.com/serve_rev/@80be69ef794ba862ff256b0b23f051cbbc32e1ed/inspector.html?ws=localhost:9222/devtools/page/7E7008B3C464CD91224ADF976115101F",
   *    "id": "7E7008B3C464CD91224ADF976115101F",
   *    "title": "",
   *    "type": "worker",
   *    "url": "",
   *    "webSocketDebuggerUrl": "ws://localhost:10900/devtools/page/7E7008B3C464CD91224ADF976115101F"
   * } ]
   */
  pages?: CDPListResponse;
}

interface CDPVersionResponse {
  Browser: string;
  'Protocol-Version': string;
  'User-Agent': string;
  'V8-Version': string;
  'WebKit-Version': string;
  webSocketDebuggerUrl: string;
}

interface CDPListResponseEntry {
  description: string;
  devtoolsFrontendUrl: string;
  faviconUrl: string;
  id: string;
  title: string;
  type: string;
  url: string;
  webSocketDebuggerUrl: string;
}

type CDPListResponse = CDPListResponseEntry[];

/**
 * Queries the app's CDP endpoint (`/json/version` and `/json/list`) for available webview
 * pages. Requires the `webviewEnabled` capability.
 * @param waitForWebviewMs - Optional delay, in milliseconds, to wait before querying (useful
 * while a webview is still initializing).
 * @returns The CDP version info and list of open pages.
 */
export async function getWebViewDetails(this: AppiumWincoreDriver, waitForWebviewMs?: number): Promise<WebViewDetails> {
  if (!this.caps.webviewEnabled) {
    throw new errors.InvalidArgumentError(
      'WebView support is not enabled. Please set the "appium:webviewEnabled" capability to true and try again.',
    );
  }

  this.log.debug(`Getting a list of available webviews`);

  const waitMs = waitForWebviewMs ? Number(waitForWebviewMs) : 0;
  if (waitMs) {
    this.log.debug(`waiting for ${waitMs} ms`);
    await sleep(waitMs);
  }

  const host = 'localhost';

  if (
    (this.caps.app === 'none' || this.caps.app === 'root' || this.caps.appTopLevelWindow != null) &&
    this.caps.webviewDevtoolsPort == null
  ) {
    throw new errors.InvalidArgumentError(
      `Capability "appium:webviewDevtoolsPort" must be set when using "none", "root", or "appTopLevelWindow" with "appium:webviewEnabled"`,
    );
  }

  const port = (this.webviewDevtoolsPort ??= this.caps.webviewDevtoolsPort ?? null);

  const request = async <T>(endpoint: string): Promise<T | undefined> => {
    try {
      return await cdpRequest.call(this, {host, port, endpoint, timeout: 10000});
    } catch (err) {
      this.log.debug(`CDP request to ${host}:${port}${endpoint} failed: ${describeCdpError(err)}`);
    }
  };
  const info = await request<CDPVersionResponse>('/json/version');
  const pages = await request<CDPListResponse>('/json/list');

  // A webview may still be starting. Stop counting once the session has logged the hint.
  if (this.webviewDiscoveryFailures < WEBVIEW_HINT_THRESHOLD) {
    if (info !== undefined || pages !== undefined) {
      this.webviewDiscoveryFailures = 0;
    } else if (++this.webviewDiscoveryFailures === WEBVIEW_HINT_THRESHOLD) {
      this.log.info(
        `No DevTools endpoint answered on ${host}:${port}. The app may not have created a webview yet. ` +
          `Check that the browser or webview started with --remote-debugging-port=${port}. ` +
          'For WebView2, the driver sets WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS only for apps it launches. ' +
          'WebView2 Runtime 150 and later ignores this variable in elevated apps. See the hybrid guide.',
      );
    }
  }
  return {info, pages};
}

/**
 * Formats a CDP request failure for logging. Connection errors carry the code and the
 * address that was tried (e.g. `ECONNREFUSED 127.0.0.1:9222`); when Node tries several
 * addresses for `localhost`, the individual errors are listed.
 */
function describeCdpError(err: unknown): string {
  if (err instanceof AggregateError && err.errors.length > 0) {
    return err.errors.map(describeCdpError).join('; ');
  }
  if (err instanceof Error) {
    return err.message || ((err as NodeJS.ErrnoException).code ?? err.name);
  }
  return String(err);
}

const CDN_ENV_VARS = {
  Chrome: 'WINCORE_CHROMEDRIVER_CDN_URL',
  Edge: 'WINCORE_EDGEDRIVER_CDN_URL',
} as const;

/**
 * Resolves the custom CDN and whether its downloads are trusted. A capability is never trusted:
 * the binary must be known to chromedriver, so it is meant for mirrors of official builds.
 * The server-side environment variable is set by the administrator, so it is trusted.
 */
function getCdnOptions(this: AppiumWincoreDriver, browserType: 'Edge' | 'Chrome'): {cdnUrl?: string; trust?: boolean} {
  const capValue = this.caps[browserType === 'Edge' ? 'edgedriverCdnUrl' : 'chromedriverCdnUrl'];
  if (capValue) {
    return {cdnUrl: capValue, trust: false};
  }
  const envValue = process.env[CDN_ENV_VARS[browserType]];
  return envValue ? {cdnUrl: envValue, trust: true} : {};
}

/** Resolves the driver executable: a local one from the capability, or a downloaded and cached one. */
async function getDriverExecutable(
  this: AppiumWincoreDriver,
  browserType: 'Edge' | 'Chrome',
  browserVersion: `${number}.${number}.${number}.${number}`,
): Promise<string> {
  const executablePath =
    browserType === 'Edge' ? this.caps.edgedriverExecutablePath : this.caps.chromedriverExecutablePath;

  if (executablePath) {
    if (!(await fs.exists(executablePath))) {
      throw new errors.InvalidArgumentError(`Driver executable not found at path: ${executablePath}`);
    }

    this.log.debug(
      `Using local ${browserType} driver executable at ${executablePath}. ` +
        `Automatic download is disabled and CDN URLs are ignored. ` +
        `You must ensure this binary matches the WebView/Chromium version (${browserVersion}).`,
    );

    return executablePath;
  }

  const isEdge = browserType === 'Edge';
  const cdnOptions = getCdnOptions.call(this, browserType);
  const exeName = isEdge ? 'msedgedriver.exe' : 'chromedriver.exe';
  // Per-user storage that survives driver upgrades, next to the checksum trust store of chromedriver.
  // It is new, so drivers cached by older versions (without a registered checksum) are not reused.
  const cacheDir = strongbox(MODULE_NAME, {suffix: isEdge ? 'msedgedrivers' : 'chromedrivers'}).container;

  // The browser patch may have no published driver; only the official Chrome source can be queried
  let driverVersion: string = browserVersion;
  if (!isEdge && !cdnOptions.cdnUrl) {
    const published = await resolveChromeDriverVersion(browserVersion);
    if (published) {
      driverVersion = published;
      this.log.debug(`Using Chrome driver version ${published} for browser version ${browserVersion}`);
    } else {
      // Offline or unknown build: prefer a compatible driver that is already cached
      const cached = await findCachedDriver(cacheDir, browserVersion, exeName);
      if (cached) {
        this.log.debug(`Cannot resolve the published Chrome driver version, using the cached ${cached}`);
        return cached;
      }
    }
  }

  const destination = path.join(cacheDir, driverVersion, exeName);

  if (await fs.exists(destination)) {
    return destination;
  }

  this.log.debug(`Downloading ${browserType} driver version ${driverVersion}...`);
  try {
    return await installDriverFromCdn({
      browser: isEdge ? 'edge' : 'chrome',
      version: driverVersion,
      destination,
      ...cdnOptions,
    });
  } catch (err) {
    // Only transport failures fall back; checksum and extraction errors must propagate
    const cached =
      !isEdge &&
      !cdnOptions.cdnUrl &&
      isDownloadError(err) &&
      (await findCachedDriver(cacheDir, browserVersion, exeName));
    if (!cached) {
      throw err;
    }
    this.log.warn(
      `Cannot download the Chrome driver ${driverVersion}, using the cached ${cached}: ${(err as Error).message}`,
    );
    return cached;
  }
}

const NETWORK_ERROR_CODE =
  /^(E(CONN|PIPE|TIMEDOUT|NOTFOUND|AI_AGAIN|NETUNREACH|HOSTUNREACH)|ERR_STREAM_PREMATURE_CLOSE|UND_ERR_)/;

/**
 * Whether the installer failed to fetch the archive, including a connection lost while reading it.
 * chromedriver has no dedicated error type, so this uses the message prefixes and network error codes.
 */
function isDownloadError(err: unknown): boolean {
  for (let e = err as any, depth = 0; e && depth < 5; e = e.cause, depth++) {
    if (
      /^Cannot download the driver archive|^The download from .+ (stalled|exceeds)/.test(e.message ?? '') ||
      NETWORK_ERROR_CODE.test(e.code ?? '')
    ) {
      return true;
    }
  }
  return false;
}

/** Finds the cached driver with the newest patch sharing `MAJOR.MINOR.BUILD` with the browser. */
async function findCachedDriver(
  cacheDir: string,
  browserVersion: string,
  exeName: string,
): Promise<string | undefined> {
  const build = browserVersion.split('.').slice(0, 3).join('.');
  const versions = ((await fs.readdir(cacheDir).catch(() => [])) as string[])
    .filter((v) => /^\d+(\.\d+){3}$/.test(v) && v.startsWith(`${build}.`))
    .sort((a, b) => Number(b.split('.')[3]) - Number(a.split('.')[3]));
  for (const version of versions) {
    const executable = path.join(cacheDir, version, exeName);
    if (await fs.exists(executable)) {
      return executable;
    }
  }
  return undefined;
}

function resolveBrowserVersion(webViewDetails: WebViewDetails): {
  browserType: 'Edge' | 'Chrome';
  browserVersion: string;
} {
  const browser = webViewDetails.info?.Browser ?? '';
  const match = browser.match(/(Chrome|Edg)\/([\d.]+)/);

  if (!match?.[1] || (match[1] !== 'Edg' && match[1] !== 'Chrome')) {
    throw new errors.InvalidArgumentError(`Unsupported browser type: ${match?.[1]}`);
  }

  const browserType = match[1] === 'Edg' ? 'Edge' : 'Chrome';
  const browserVersion = match[2] ?? '';

  const DRIVER_VERSION_REGEX = /^\d+(\.\d+){3}$/;
  if (!DRIVER_VERSION_REGEX.test(browserVersion)) {
    throw new errors.InvalidArgumentError(`Invalid browser version: ${browserVersion}`);
  }

  return {browserType, browserVersion};
}

async function startChromedriver(
  this: AppiumWincoreDriver,
  chromedriverOpts: ChromedriverOpts & {details?: WebViewDetails},
  caps: Record<string, unknown>,
): Promise<Chromedriver> {
  if (this.isDeletingSession || this.sessionId === null) {
    throw new errors.NoSuchDriverError('Session was terminated while starting Chromedriver');
  }
  const cd = new Chromedriver(chromedriverOpts);
  // Track the instance before start() so a concurrent deleteSession() can stop it.
  this.chromedriver = cd;
  try {
    await cd.start(caps);
    this.log.debug('Chromedriver started. Session ID:', cd.sessionId());

    // WebDriver timeouts belong to the session, not the context: the fresh Chromedriver
    // session starts with implicit wait 0, so carry over whatever the client already set.
    // Without this, finds in the webview fail instantly while the page is still loading.
    if (this.implicitWaitMs) {
      await cd.jwproxy.command('/timeouts', 'POST', {implicit: this.implicitWaitMs});
    }

    if (this.isDeletingSession || this.chromedriver !== cd || this.sessionId === null) {
      throw new errors.NoSuchDriverError('Session was terminated while starting Chromedriver');
    }
    return cd;
  } catch (err) {
    if (this.chromedriver === cd) {
      this.chromedriver = null;
    }
    try {
      await cd.stop();
    } catch (stopErr) {
      this.log.debug(
        `Failed to stop chromedriver after startup error: ${stopErr instanceof Error ? stopErr.message : String(stopErr)}`,
      );
    }
    throw err;
  }
}
