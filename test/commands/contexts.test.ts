import assert from 'node:assert/strict';
import path from 'node:path';
import {afterEach, beforeEach, describe, it, mock} from 'node:test';

import * as support from 'appium/support.js';

import {
  assertCalled,
  assertCalledTimes,
  assertCalledWith,
  assertNotCalled,
  calls,
  clearCalls,
  mockModule,
  queueRejected,
  queueResolved,
} from '../helpers/mock.js';

const utilUrl = new URL('../../lib/utils/index.js', import.meta.url).href;
const actualUtil = await import(utilUrl);
const cdpRequest = mock.fn(async (..._args: any[]): Promise<any> => undefined);
const resolveChromeDriverVersion = mock.fn(async (version: string): Promise<string | undefined> => version);
mockModule(utilUrl, {
  ...actualUtil,
  cdpRequest,
  resolveChromeDriverVersion,
});

mockModule('asyncbox', {...(await import('asyncbox')), sleep: mock.fn(async () => undefined)});

const Chromedriver = mock.fn(function () {
  return {
    start: mock.fn(async () => undefined),
    stop: mock.fn(async () => undefined),
    proxyReq: mock.fn(),
    jwproxy: {command: mock.fn()},
    sessionId: mock.fn(() => 'mock-session-id'),
  };
});
const installDriverFromCdn = mock.fn(async (opts: any) => opts.destination as string);
mockModule('appium-chromedriver', {Chromedriver, installDriverFromCdn});

mockModule('appium/support.js', {
  ...support,
  fs: {
    ...support.fs,
    exists: mock.fn(async (..._args: any[]) => true),
    readdir: mock.fn(async (..._args: any[]): Promise<string[]> => []),
  },
});

const contexts = await import('../../lib/commands/contexts.js');
const {fs} = (await import('appium/support.js')) as any;

const mockedCdpRequest = cdpRequest;
const mockedInstall = installDriverFromCdn;

function clearAll() {
  clearCalls(cdpRequest, resolveChromeDriverVersion, installDriverFromCdn, Chromedriver, fs.exists, fs.readdir);
}

/** Makes the next `new Chromedriver()` return `instance`. */
function nextChromedriver(instance: any) {
  Chromedriver.mock.mockImplementationOnce(function () {
    return instance;
  }, Chromedriver.mock.callCount());
}

function createMockDriver(capsOverrides: Record<string, unknown> = {}): any {
  return {
    caps: {
      webviewEnabled: true,
      app: 'C:\\App\\app.exe',
      ...capsOverrides,
    },
    basePath: undefined,
    chromedriver: null,
    jwpProxyActive: false,
    proxyReqRes: null,
    proxyCommand: null,
    currentContext: null,
    webviewDevtoolsPort: 10900,
    webviewDiscoveryFailures: 0,
    log: {debug: mock.fn(), info: mock.fn(), warn: mock.fn()},
    isFeatureEnabled: mock.fn((_name: string) => false),
    getCurrentContext: contexts.getCurrentContext,
    getContexts: contexts.getContexts,
    setContext: contexts.setContext,
    getWebViewDetails: contexts.getWebViewDetails,
  };
}

const MOCK_VERSION_RESPONSE = {
  Browser: 'Chrome/120.0.0.0',
  'Protocol-Version': '1.3',
  'User-Agent': 'Mock',
  'V8-Version': '12.0',
  'WebKit-Version': '537.36',
  webSocketDebuggerUrl: 'ws://localhost:10900/devtools/browser/abc',
};

const MOCK_PAGES = [
  {
    description: '',
    devtoolsFrontendUrl: '',
    faviconUrl: '',
    id: 'page1',
    title: 'Test Page',
    type: 'page',
    url: 'https://example.com',
    webSocketDebuggerUrl: 'ws://localhost:10900/devtools/page/page1',
  },
  {
    description: '',
    devtoolsFrontendUrl: '',
    faviconUrl: '',
    id: 'page2',
    title: 'Another Page',
    type: 'page',
    url: 'https://other.com',
    webSocketDebuggerUrl: 'ws://localhost:10900/devtools/page/page2',
  },
];

describe('getWebViewDetails', () => {
  beforeEach(clearAll);

  it('throws InvalidArgumentError when webviewEnabled is false', async () => {
    const driver = createMockDriver({webviewEnabled: false});
    await assert.rejects(contexts.getWebViewDetails.call(driver), /WebView support is not enabled/);
  });

  it('names the real capability in the error message', async () => {
    const driver = createMockDriver({webviewEnabled: false});
    await assert.rejects(contexts.getWebViewDetails.call(driver), /"appium:webviewEnabled"/);
  });

  it('throws when app is none and webviewDevtoolsPort is not set', async () => {
    const driver = createMockDriver({app: 'none', webviewDevtoolsPort: undefined});
    driver.webviewDevtoolsPort = null;
    await assert.rejects(contexts.getWebViewDetails.call(driver), /webviewDevtoolsPort/);
  });

  it('throws when app is root and webviewDevtoolsPort is not set', async () => {
    const driver = createMockDriver({app: 'root', webviewDevtoolsPort: undefined});
    driver.webviewDevtoolsPort = null;
    await assert.rejects(contexts.getWebViewDetails.call(driver), /webviewDevtoolsPort/);
  });

  it('throws when appTopLevelWindow is set and webviewDevtoolsPort is not set', async () => {
    const driver = createMockDriver({appTopLevelWindow: '0x1234', webviewDevtoolsPort: undefined});
    driver.webviewDevtoolsPort = null;
    await assert.rejects(contexts.getWebViewDetails.call(driver), /webviewDevtoolsPort/);
  });

  it('returns info undefined and pages undefined when CDP not reachable', async () => {
    mockedCdpRequest.mock.mockImplementation(async () => {
      throw new Error('ECONNREFUSED');
    });
    const driver = createMockDriver();
    const result = await contexts.getWebViewDetails.call(driver);
    assert.deepEqual(result, {info: undefined, pages: undefined});
  });

  it('returns CDP data when reachable', async () => {
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver();
    const result = await contexts.getWebViewDetails.call(driver);
    assert.deepEqual(result.info, MOCK_VERSION_RESPONSE);
    assert.deepEqual(result.pages, MOCK_PAGES);
  });

  describe('when the DevTools endpoint does not answer', () => {
    const debugMessages = (driver: any): string[] => calls(driver.log.debug).map(([msg]) => String(msg));
    const failedPoll = (driver: any) => {
      const err = new Error('ECONNREFUSED');
      queueRejected(mockedCdpRequest, err, err);
      return driver.getContexts();
    };

    it('logs why each CDP request failed', async () => {
      queueRejected(
        mockedCdpRequest,
        Object.assign(new Error('connect ECONNREFUSED 127.0.0.1:10900'), {code: 'ECONNREFUSED'}),
        new Error('Request timed out'),
      );
      const driver = createMockDriver();
      await contexts.getWebViewDetails.call(driver);
      const messages = debugMessages(driver);
      assert.ok(
        messages.includes('CDP request to localhost:10900/json/version failed: connect ECONNREFUSED 127.0.0.1:10900'),
        messages.join('\n'),
      );
      assert.ok(
        messages.includes('CDP request to localhost:10900/json/list failed: Request timed out'),
        messages.join('\n'),
      );
    });

    it('lists every address Node tried for localhost', async () => {
      const aggregate = new AggregateError(
        [
          Object.assign(new Error('connect ECONNREFUSED ::1:10900'), {code: 'ECONNREFUSED'}),
          Object.assign(new Error('connect ECONNREFUSED 127.0.0.1:10900'), {code: 'ECONNREFUSED'}),
        ],
        '',
      );
      queueRejected(mockedCdpRequest, aggregate, aggregate);
      const driver = createMockDriver();
      await contexts.getWebViewDetails.call(driver);
      assert.ok(
        debugMessages(driver).includes(
          'CDP request to localhost:10900/json/version failed: ' +
            'connect ECONNREFUSED ::1:10900; connect ECONNREFUSED 127.0.0.1:10900',
        ),
      );
    });

    it('falls back to the error code when the message is empty', async () => {
      const err = Object.assign(new Error(''), {code: 'ECONNRESET'});
      queueRejected(mockedCdpRequest, err, err);
      const driver = createMockDriver();
      await contexts.getWebViewDetails.call(driver);
      assert.ok(debugMessages(driver).includes('CDP request to localhost:10900/json/version failed: ECONNRESET'));
    });

    it('waits for three consecutive failures and logs the hint only once per session', async () => {
      const driver = createMockDriver();
      await failedPoll(driver);
      await failedPoll(driver);
      assertNotCalled(driver.log.info);

      await failedPoll(driver);
      assertCalledTimes(driver.log.info, 1);
      const [[hint]] = calls(driver.log.info);
      assert.match(hint, /localhost:10900/);
      assert.match(hint, /not have created a webview yet/);
      assert.match(hint, /--remote-debugging-port=10900/);
      assert.match(hint, /For WebView2/);
      assert.match(hint, /WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS/);
      assert.match(hint, /Runtime 150.*elevated/);

      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
      await driver.getContexts();
      for (let i = 0; i < 3; i++) {
        await failedPoll(driver);
      }
      assertCalledTimes(driver.log.info, 1);
    });

    it('resets the failure count when either endpoint responds, even with no pages', async () => {
      const driver = createMockDriver();
      for (const response of [
        [MOCK_VERSION_RESPONSE, undefined],
        [undefined, []],
      ]) {
        await failedPoll(driver);
        await failedPoll(driver);
        queueResolved(mockedCdpRequest, ...response);
        await driver.getContexts();
      }
      await failedPoll(driver);
      assertNotCalled(driver.log.info);
    });
  });
});

describe('getContexts', () => {
  beforeEach(clearAll);

  it('returns NATIVE_APP plus WEBVIEW_ entries from page list', async () => {
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver();
    const result = await contexts.getContexts.call(driver);
    assert.deepEqual(result, ['NATIVE_APP', 'WEBVIEW_page1', 'WEBVIEW_page2']);
  });

  it('returns only NATIVE_APP when no pages available', async () => {
    mockedCdpRequest.mock.mockImplementation(async () => {
      throw new Error('ECONNREFUSED');
    });
    const driver = createMockDriver();
    const result = await contexts.getContexts.call(driver);
    assert.deepEqual(result, ['NATIVE_APP']);
  });
});

describe('getCurrentContext', () => {
  it('returns NATIVE_APP by default', async () => {
    const driver = createMockDriver();
    driver.currentContext = null;
    const result = await contexts.getCurrentContext.call(driver);
    assert.equal(result, 'NATIVE_APP');
  });

  it('returns stored context when set', async () => {
    const driver = createMockDriver();
    driver.currentContext = 'WEBVIEW_page1';
    const result = await contexts.getCurrentContext.call(driver);
    assert.equal(result, 'WEBVIEW_page1');
  });
});

describe('setContext', () => {
  beforeEach(clearAll);

  it('switches to NATIVE_APP: stops chromedriver, clears proxy flags', async () => {
    const mockCd = {stop: mock.fn(async () => undefined)};
    const driver = createMockDriver();
    driver.chromedriver = mockCd;
    driver.jwpProxyActive = true;

    await contexts.setContext.call(driver, 'NATIVE_APP');

    assertCalled(mockCd.stop);
    assert.equal(driver.chromedriver, null);
    assert.equal(driver.jwpProxyActive, false);
    assert.equal(driver.proxyReqRes, null);
    assert.equal(driver.proxyCommand, null);
    assert.equal(driver.currentContext, 'NATIVE_APP');
  });

  it('switches to NATIVE_APP when null passed', async () => {
    const driver = createMockDriver();
    await contexts.setContext.call(driver, null);
    assert.equal(driver.currentContext, 'NATIVE_APP');
  });

  it('throws InvalidArgumentError when page not in page list', async () => {
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver();
    await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_nonexistent'), /Web view not found/);
  });

  it('throws InvalidArgumentError for unsupported browser type', async () => {
    const unsupportedVersionResponse = {...MOCK_VERSION_RESPONSE, Browser: 'Firefox/120.0'};
    queueResolved(mockedCdpRequest, unsupportedVersionResponse, MOCK_PAGES);
    const driver = createMockDriver();
    await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_page1'), /Unsupported browser type/);
  });

  it('throws InvalidArgumentError for invalid browser version format', async () => {
    const badVersionResponse = {...MOCK_VERSION_RESPONSE, Browser: 'Chrome/120'};
    queueResolved(mockedCdpRequest, badVersionResponse, MOCK_PAGES);
    const driver = createMockDriver();
    await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_page1'), /Invalid browser version/);
  });

  it('handles Edge browser type (Edg/ prefix)', async () => {
    const edgeVersionResponse = {...MOCK_VERSION_RESPONSE, Browser: 'Edg/120.0.0.0'};
    queueResolved(mockedCdpRequest, edgeVersionResponse, MOCK_PAGES);
    const driver = createMockDriver();
    await contexts.setContext.call(driver, 'WEBVIEW_page1');
    assert.equal(driver.jwpProxyActive, true);
  });

  it('sets jwpProxyActive to true after successful start', async () => {
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver();
    await contexts.setContext.call(driver, 'WEBVIEW_page1');
    assert.equal(driver.jwpProxyActive, true);
    assert.equal(driver.currentContext, 'WEBVIEW_page1');
  });

  it('passes correct debuggerAddress extracted from webSocketDebuggerUrl', async () => {
    const mockStart = mock.fn(async () => undefined);
    const mockCdInstance = {
      start: mockStart,
      stop: mock.fn(),
      proxyReq: mock.fn(),
      jwproxy: {command: mock.fn()},
      sessionId: mock.fn(() => 'mock-session-id'),
    };
    nextChromedriver(mockCdInstance);

    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver();
    await contexts.setContext.call(driver, 'WEBVIEW_page1');

    assertCalledWith(mockStart, {
      'ms:edgeOptions': {debuggerAddress: 'localhost:10900'},
      'goog:chromeOptions': {debuggerAddress: 'localhost:10900'},
    });
  });

  it('carries the session implicit wait over to the new Chromedriver session', async () => {
    const mockCommand = mock.fn(async () => null);
    nextChromedriver({
      start: mock.fn(async () => undefined),
      stop: mock.fn(),
      proxyReq: mock.fn(),
      jwproxy: {command: mockCommand},
      sessionId: mock.fn(() => 'mock-session-id'),
    });

    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver();
    driver.implicitWaitMs = 5000;
    await contexts.setContext.call(driver, 'WEBVIEW_page1');

    assertCalledWith(mockCommand, '/timeouts', 'POST', {implicit: 5000});
  });

  it('leaves Chromedriver timeouts alone when no implicit wait is set', async () => {
    const mockCommand = mock.fn();
    nextChromedriver({
      start: mock.fn(async () => undefined),
      stop: mock.fn(),
      proxyReq: mock.fn(),
      jwproxy: {command: mockCommand},
      sessionId: mock.fn(() => 'mock-session-id'),
    });

    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver();
    await contexts.setContext.call(driver, 'WEBVIEW_page1');

    assertNotCalled(mockCommand);
  });
});

describe('getDriverExecutable', () => {
  beforeEach(clearAll);

  const FEATURE = 'chromedriver_allow_any_executable';
  const CHROME_ENV = 'WINCORE_CHROMEDRIVER_CDN_URL';
  const EDGE_ENV = 'WINCORE_EDGEDRIVER_CDN_URL';
  const EDGE_RESPONSE = {...MOCK_VERSION_RESPONSE, Browser: 'Edg/120.0.0.0'};

  const enabled = (driver: any) => {
    driver.isFeatureEnabled = mock.fn((name: string) => name === FEATURE);
    return driver;
  };

  /** Switches to the first page, with no cached driver and the given browser response. */
  async function switchToWebview(driver: any, response = MOCK_VERSION_RESPONSE) {
    queueResolved(fs.exists, false);
    queueResolved(mockedCdpRequest, response, MOCK_PAGES);
    await contexts.setContext.call(driver, 'WEBVIEW_page1');
  }

  beforeEach(() => {
    delete process.env[CHROME_ENV];
    delete process.env[EDGE_ENV];
  });

  it('passes the resolved executable and the feature state to chromedriver', async () => {
    await switchToWebview(createMockDriver());
    const opts = calls(Chromedriver)[0][0];
    assert.match(opts.executable, /chromedrivers.*120\.0\.0\.0.*chromedriver\.exe$/);
    assert.equal(opts.allowUnverifiedExecutable, false);

    clearAll();
    await switchToWebview(enabled(createMockDriver()));
    assert.equal(calls(Chromedriver)[0][0].allowUnverifiedExecutable, true);
  });

  it('installs Chrome from the default CDN, trusting it by default', async () => {
    await switchToWebview(createMockDriver());
    const opts = calls(mockedInstall)[0][0];
    assert.equal(opts.browser, 'chrome');
    assert.equal(opts.version, '120.0.0.0');
    assert.match(opts.destination, /chromedrivers.*120\.0\.0\.0.*chromedriver\.exe$/);
    assert.equal(opts.cdnUrl, undefined);
    assert.equal(opts.trust, undefined);
    assert.equal(calls(Chromedriver)[0][0].executable, opts.destination);
  });

  it('installs Edge from the default CDN, trusting it by default', async () => {
    await switchToWebview(createMockDriver(), EDGE_RESPONSE);
    const opts = calls(mockedInstall)[0][0];
    assert.equal(opts.browser, 'edge');
    assert.match(opts.destination, /msedgedrivers.*120\.0\.0\.0.*msedgedriver\.exe$/);
    assert.equal(opts.cdnUrl, undefined);
    assert.equal(opts.trust, undefined);
  });

  it('reuses a cached driver without downloading', async () => {
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    await contexts.setContext.call(createMockDriver(), 'WEBVIEW_page1');
    assertNotCalled(mockedInstall);
    assert.match(calls(Chromedriver)[0][0].executable, /chromedriver\.exe$/);
  });

  it('uses chromedriverExecutablePath cap when set and file exists', async () => {
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver({chromedriverExecutablePath: 'C:\\drivers\\chromedriver.exe'});
    await contexts.setContext.call(driver, 'WEBVIEW_page1');
    assert.equal(calls(Chromedriver)[0][0].executable, 'C:\\drivers\\chromedriver.exe');
    assertNotCalled(mockedInstall);
  });

  it('throws when chromedriverExecutablePath cap set but file missing', async () => {
    queueResolved(fs.exists, false);
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    const driver = createMockDriver({chromedriverExecutablePath: 'C:\\drivers\\chromedriver.exe'});
    await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_page1'), /Driver executable not found at/);
  });

  it('ignores drivers cached by older versions, which have no registered checksum', async () => {
    const oldPath = path.join('/mock/root', 'chromedriver', '120.0.0.0', 'chromedriver.exe');
    fs.exists.mock.mockImplementation(async (p: string) => p === oldPath);
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    await contexts.setContext.call(createMockDriver(), 'WEBVIEW_page1');

    const opts = calls(mockedInstall)[0][0];
    assert.notEqual(opts.destination, oldPath);
    assert.equal(calls(Chromedriver)[0][0].executable, opts.destination);
    fs.exists.mock.mockImplementation(async () => true);
  });

  it('resolves the published Chrome driver version when the browser patch differs', async () => {
    resolveChromeDriverVersion.mock.mockImplementationOnce(async () => '120.0.0.9');
    await switchToWebview(createMockDriver());

    assertCalledWith(resolveChromeDriverVersion, '120.0.0.0');
    const opts = calls(mockedInstall)[0][0];
    assert.equal(opts.version, '120.0.0.9');
    assert.match(opts.destination, /120\.0\.0\.9/);
    assert.doesNotMatch(opts.destination, /120\.0\.0\.0/);
  });

  it('reuses a compatible cached Chrome driver when the version lookup fails', async () => {
    // First switch: the lookup works, so the newest published driver is downloaded
    resolveChromeDriverVersion.mock.mockImplementationOnce(async () => '120.0.0.9');
    await switchToWebview(createMockDriver());
    assert.equal(calls(mockedInstall)[0][0].version, '120.0.0.9');

    // Second switch: offline, but 120.0.0.9 is cached (other builds and older patches are ignored)
    clearAll();
    resolveChromeDriverVersion.mock.mockImplementationOnce(async () => undefined);
    fs.readdir.mock.mockImplementationOnce(async () => ['119.0.0.1', '120.0.0.3', '120.0.0.9', '120.0.1.2']);
    fs.exists.mock.mockImplementation(async (p: string) => p.includes('120.0.0.9'));
    queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
    await contexts.setContext.call(createMockDriver(), 'WEBVIEW_page1');
    fs.exists.mock.mockImplementation(async () => true);

    assertNotCalled(mockedInstall);
    assert.match(calls(Chromedriver)[0][0].executable, /120\.0\.0\.9/);
  });

  it('downloads the browser version if the lookup fails and nothing compatible is cached', async () => {
    resolveChromeDriverVersion.mock.mockImplementationOnce(async () => undefined);
    fs.readdir.mock.mockImplementationOnce(async () => ['119.0.0.1', '120.0.1.2']);
    await switchToWebview(createMockDriver());
    assert.equal(calls(mockedInstall)[0][0].version, '120.0.0.0');
  });

  describe('failed download', () => {
    const cachedPatch = async (p: string) => p.includes('120.0.0.3');

    function seedCache() {
      resolveChromeDriverVersion.mock.mockImplementationOnce(async () => '120.0.0.9');
      fs.readdir.mock.mockImplementationOnce(async () => ['119.0.0.1', '120.0.0.3']);
      fs.exists.mock.mockImplementation(cachedPatch);
    }

    afterEach(() => {
      fs.exists.mock.mockImplementation(async () => true);
    });

    it('reuses a compatible cached Chrome driver if the archive cannot be downloaded', async () => {
      seedCache();
      mockedInstall.mock.mockImplementationOnce(async () => {
        throw new Error('Cannot download the driver archive from https://x/y.zip. Original error: ECONNRESET');
      });
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
      await contexts.setContext.call(createMockDriver(), 'WEBVIEW_page1');
      assert.match(calls(Chromedriver)[0][0].executable, /120\.0\.0\.3/);
    });

    it('reuses the cached driver if the connection is lost while reading the archive', async () => {
      seedCache();
      mockedInstall.mock.mockImplementationOnce(async () => {
        throw Object.assign(new Error('aborted'), {code: 'ECONNRESET'});
      });
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
      await contexts.setContext.call(createMockDriver(), 'WEBVIEW_page1');
      assert.match(calls(Chromedriver)[0][0].executable, /120\.0\.0\.3/);
    });

    it('rethrows the download error if nothing compatible is cached', async () => {
      resolveChromeDriverVersion.mock.mockImplementationOnce(async () => '120.0.0.9');
      fs.readdir.mock.mockImplementationOnce(async () => ['119.0.0.1']);
      mockedInstall.mock.mockImplementationOnce(async () => {
        throw new Error('Cannot download the driver archive from https://x/y.zip. Original error: ECONNRESET');
      });
      await assert.rejects(switchToWebview(createMockDriver()), /Cannot download/);
    });

    it('does not fall back on checksum errors', async () => {
      seedCache();
      mockedInstall.mock.mockImplementationOnce(async () => {
        throw new Error('does not match any known Chromedriver or Edge WebDriver build');
      });
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
      await assert.rejects(contexts.setContext.call(createMockDriver(), 'WEBVIEW_page1'), /does not match/);
    });
  });

  it('does not resolve the driver version for Edge or a custom Chrome CDN', async () => {
    await switchToWebview(createMockDriver(), EDGE_RESPONSE);
    assertNotCalled(resolveChromeDriverVersion);

    clearAll();
    await switchToWebview(createMockDriver({chromedriverCdnUrl: 'https://mirror.example.com/chrome'}));
    assertNotCalled(resolveChromeDriverVersion);
  });

  describe('custom CDN', () => {
    it('does not trust a CDN capability by default', async () => {
      await switchToWebview(createMockDriver({chromedriverCdnUrl: 'https://mirror.example.com/chrome'}));
      const opts = calls(mockedInstall)[0][0];
      assert.equal(opts.cdnUrl, 'https://mirror.example.com/chrome');
      assert.equal(opts.trust, false);
    });

    it('never trusts a CDN capability, even if the insecure feature is enabled', async () => {
      await switchToWebview(
        enabled(createMockDriver({edgedriverCdnUrl: 'https://mirror.example.com/edge'})),
        EDGE_RESPONSE,
      );
      const opts = calls(mockedInstall)[0][0];
      assert.equal(opts.cdnUrl, 'https://mirror.example.com/edge');
      assert.equal(opts.trust, false);
    });

    it('trusts the server-side env vars', async () => {
      process.env[CHROME_ENV] = 'https://env.example.com/chrome';
      await switchToWebview(createMockDriver());
      assert.deepEqual(
        [calls(mockedInstall)[0][0].cdnUrl, calls(mockedInstall)[0][0].trust],
        ['https://env.example.com/chrome', true],
      );

      clearAll();
      process.env[EDGE_ENV] = 'https://env.example.com/edge';
      await switchToWebview(createMockDriver(), EDGE_RESPONSE);
      assert.deepEqual(
        [calls(mockedInstall)[0][0].cdnUrl, calls(mockedInstall)[0][0].trust],
        ['https://env.example.com/edge', true],
      );
    });

    it('lets the capability override the env var', async () => {
      process.env[CHROME_ENV] = 'https://env.example.com/chrome';
      await switchToWebview(createMockDriver({chromedriverCdnUrl: 'https://cap.example.com/chrome'}));
      const opts = calls(mockedInstall)[0][0];
      assert.equal(opts.cdnUrl, 'https://cap.example.com/chrome');
      assert.equal(opts.trust, false);
    });
  });

  describe('chromedriver lifecycle cleanup', () => {
    const makeCd = (overrides: Record<string, any> = {}) => ({
      start: mock.fn(async () => undefined),
      stop: mock.fn(async () => undefined),
      proxyReq: mock.fn(),
      jwproxy: {command: mock.fn(async () => undefined)},
      sessionId: mock.fn(() => 'mock-session-id'),
      ...overrides,
    });

    it('stops the previous Chromedriver when switching directly between two webviews', async () => {
      const driver = createMockDriver();
      const cd1 = makeCd();
      const cd2 = makeCd();

      nextChromedriver(cd1);
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
      await contexts.setContext.call(driver, 'WEBVIEW_page1');
      assert.equal(driver.chromedriver, cd1);
      assert.equal(driver.currentContext, 'WEBVIEW_page1');

      nextChromedriver(cd2);
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
      await contexts.setContext.call(driver, 'WEBVIEW_page2');

      assertCalledTimes(cd1.stop, 1);
      assert.equal(driver.chromedriver, cd2);
      assert.equal(driver.currentContext, 'WEBVIEW_page2');
      assert.equal(driver.jwpProxyActive, true);
    });

    it('stops Chromedriver and preserves clean state when start() rejects', async () => {
      const driver = createMockDriver();
      driver.currentContext = 'NATIVE_APP';
      const cd = makeCd({
        start: mock.fn(async () => {
          throw new Error('chromedriver startup failed');
        }),
      });
      nextChromedriver(cd);
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);

      await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_page1'), /chromedriver startup failed/);

      assertCalledTimes(cd.stop, 1);
      assert.equal(driver.chromedriver, null);
      assert.equal(driver.currentContext, 'NATIVE_APP');
      assert.equal(driver.jwpProxyActive, false);
      assert.equal(driver.proxyReqRes, null);
      assert.equal(driver.proxyCommand, null);
    });

    it('stops Chromedriver and preserves clean state when setting implicit wait rejects', async () => {
      const driver = createMockDriver();
      driver.currentContext = 'NATIVE_APP';
      driver.implicitWaitMs = 5000;
      const cd = makeCd({
        jwproxy: {
          command: mock.fn(async () => {
            throw new Error('timeouts failed');
          }),
        },
      });
      nextChromedriver(cd);
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);

      await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_page1'), /timeouts failed/);

      assertCalledTimes(cd.stop, 1);
      assert.equal(driver.chromedriver, null);
      assert.equal(driver.currentContext, 'NATIVE_APP');
      assert.equal(driver.jwpProxyActive, false);
      assert.equal(driver.proxyReqRes, null);
      assert.equal(driver.proxyCommand, null);
    });

    it('stops the first Chromedriver and falls back to NATIVE_APP when switching to a second webview fails', async () => {
      const driver = createMockDriver();
      const cd1 = makeCd();
      const cd2 = makeCd({
        start: mock.fn(async () => {
          throw new Error('second webview startup failed');
        }),
      });

      nextChromedriver(cd1);
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
      await contexts.setContext.call(driver, 'WEBVIEW_page1');
      assert.equal(driver.chromedriver, cd1);
      assert.equal(driver.currentContext, 'WEBVIEW_page1');

      nextChromedriver(cd2);
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);
      await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_page2'), /second webview startup failed/);

      assertCalledTimes(cd1.stop, 1);
      assertCalledTimes(cd2.stop, 1);
      assert.equal(driver.chromedriver, null);
      assert.equal(driver.currentContext, 'NATIVE_APP');
      assert.equal(driver.jwpProxyActive, false);
      assert.equal(driver.proxyReqRes, null);
      assert.equal(driver.proxyCommand, null);
    });

    it('tracks in-flight Chromedriver for teardown and stops it if the session ends during startup', async () => {
      const driver = createMockDriver();
      driver.sessionId = 'active-session';
      const cd = makeCd({
        start: mock.fn(async () => {
          // Match real deleteSession order: stopChromedriver runs while sessionId is still set
          assert.equal(driver.chromedriver, cd);
          await contexts.stopChromedriver.call(driver, null);
        }),
      });

      nextChromedriver(cd);
      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);

      await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_page1'), /terminated while starting/);

      assert.ok(cd.stop.mock.callCount() >= 1);
      assert.equal(driver.chromedriver, null);
      assert.equal(driver.currentContext, null);
      assert.equal(driver.jwpProxyActive, false);
      assert.equal(driver.proxyReqRes, null);
      assert.equal(driver.proxyCommand, null);
    });

    it('aborts Chromedriver startup when deleteSession begins before Chromedriver is created', async () => {
      const driver = createMockDriver();
      driver.sessionId = 'active-session';
      const originalGetWebViewDetails = driver.getWebViewDetails;
      driver.getWebViewDetails = async function () {
        const details = await originalGetWebViewDetails.call(this);
        // Simulate deleteSession starting while setContext is awaiting webview/driver discovery
        driver.isDeletingSession = true;
        return details;
      };

      queueResolved(mockedCdpRequest, MOCK_VERSION_RESPONSE, MOCK_PAGES);

      await assert.rejects(contexts.setContext.call(driver, 'WEBVIEW_page1'), /terminated while starting/);

      assertNotCalled(Chromedriver);
      assert.equal(driver.chromedriver, null);
      assert.equal(driver.jwpProxyActive, false);
      assert.equal(driver.proxyReqRes, null);
      assert.equal(driver.proxyCommand, null);
    });
  });
});
