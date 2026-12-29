/**
 * Unit tests for lib/commands/server-session.ts
 */
import assert from 'node:assert/strict';
import {afterEach, beforeEach, describe, it, mock} from 'node:test';
import type {Mock} from 'node:test';

import {createMockDriver} from '../fixtures/driver.js';
import {
  assertCalledTimes,
  assertCalledWith,
  assertNotCalled,
  clearCalls,
  mockModule,
  queueResolved,
} from '../helpers/mock.js';
import {createUser32Mock, mockUser32} from '../helpers/user32.js';

const isIEWindowHwnd = mock.fn((_hwnd: number) => false);
const user32 = createUser32Mock({isIEWindowHwnd});
const getFreePort = mock.fn(async (_opts?: unknown) => 10942);

interface ServerClientRecord {
  start: Mock<(...args: any[]) => Promise<undefined>>;
  dispose: Mock<() => Promise<undefined>>;
}
const createdClients: ServerClientRecord[] = [];

class FakeWincoreServerClient {
  start = mock.fn(async (_binaryPath?: string, _env?: NodeJS.ProcessEnv) => undefined);
  dispose = mock.fn(async () => undefined);
  constructor(_log: unknown) {
    createdClients.push(this);
  }
}

mockUser32(user32);
const realSupport = await import('appium/support.js');
mockModule('appium/support.js', {
  ...realSupport,
  net: {...realSupport.net, getFreePort},
});
mockModule(new URL('../../lib/server/client.js', import.meta.url).href, {
  WincoreServerClient: FakeWincoreServerClient,
});

const {startServerSession, terminateServerSession, tryAttachToRunningApp} =
  await import('../../lib/commands/server-session.js');

function createSessionDriver(caps: Record<string, unknown> = {}, opts: Record<string, unknown> = {}) {
  const driver = createMockDriver({caps}) as any;
  driver.opts = opts;
  driver.changeRootElement = mock.fn(async (_appOrHwnd: string | number) => undefined);
  driver.tryAttachToRunningApp = mock.fn(async (_appPath: string) => false);
  driver.attachToWindowHandles = mock.fn(async (_handles: number[]) => false);
  driver.enableIEMode = mock.fn(async (_hwnd: number) => undefined);
  return driver;
}

describe('server-session', () => {
  const originalEnv: Record<string, string | undefined> = {};

  beforeEach(() => {
    createdClients.length = 0;
    clearCalls(...Object.values(user32), getFreePort);
    user32.getAllWindowHandles.mock.mockImplementation(() => []);
    user32.getWindowAllHandlesForProcessIds.mock.mockImplementation(() => []);
    isIEWindowHwnd.mock.mockImplementation(() => false);
    user32.trySetForegroundWindow.mock.mockImplementation(async () => true);
  });

  afterEach(() => {
    for (const [key, val] of Object.entries(originalEnv)) {
      if (val === undefined) {
        delete process.env[key];
      } else {
        process.env[key] = val;
      }
      delete originalEnv[key];
    }
  });

  function setEnv(key: string, value: string) {
    if (!(key in originalEnv)) {
      originalEnv[key] = process.env[key];
    }
    process.env[key] = value;
  }

  describe('startServerSession', () => {
    it('sets root element to null when neither app nor appTopLevelWindow is set, or app is "none"', async () => {
      const driver1 = createSessionDriver({});
      await startServerSession.call(driver1);
      assertCalledWith(driver1.sendCommand, 'init', {perfMetrics: false});
      assertCalledWith(driver1.sendCommand, 'setRootElementNull', {});
      assertNotCalled(driver1.changeRootElement);

      const driver2 = createSessionDriver({app: 'NoNe', perfMetrics: true});
      await startServerSession.call(driver2);
      assertCalledWith(driver2.sendCommand, 'init', {perfMetrics: true});
      assertCalledWith(driver2.sendCommand, 'setRootElementNull', {});
      assertNotCalled(driver2.changeRootElement);
    });

    it('sets desktop root element when app is "root" (case-insensitive)', async () => {
      const driver = createSessionDriver({app: 'ROOT'});
      await startServerSession.call(driver);
      assertCalledWith(driver.sendCommand, 'init', {perfMetrics: false});
      assertCalledWith(driver.sendCommand, 'setRootElement', {});
      assertNotCalled(driver.changeRootElement);
    });

    it('expands environment variables in app and appWorkingDir and launches via changeRootElement', async () => {
      setEnv('WINCORE_TEST_ROOT', 'C:\\TestApps');
      setEnv('WINCORE_TEST_WORK', 'D:\\WorkDir');
      const driver = createSessionDriver({
        app: '%wincore_test_root%\\calc.exe',
        appWorkingDir: '%WINCORE_TEST_WORK%\\sub',
      });

      await startServerSession.call(driver);

      assert.equal(driver.caps.app, 'C:\\TestApps\\calc.exe');
      assert.equal(driver.caps.appWorkingDir, 'D:\\WorkDir\\sub');
      assertCalledWith(driver.changeRootElement, 'C:\\TestApps\\calc.exe');
    });

    it('passes WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS in per-session env when webviewEnabled is true', async () => {
      const before = process.env.WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS;
      const driverExplicit = createSessionDriver({app: 'none', webviewEnabled: true, webviewDevtoolsPort: 10955});
      await startServerSession.call(driverExplicit);

      assert.equal(driverExplicit.webviewDevtoolsPort, 10955);
      assertNotCalled(getFreePort);
      const explicitEnv = createdClients[0].start.mock.calls[0].arguments[1] as NodeJS.ProcessEnv;
      assert.equal(explicitEnv.WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS, '--remote-debugging-port=10955');
      assert.equal(process.env.WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS, before);

      const driverAuto = createSessionDriver({app: 'none', webviewEnabled: true});
      await startServerSession.call(driverAuto);
      assertCalledTimes(getFreePort, 1);
      assertCalledWith(getFreePort, {port: [10900, 11000]});
      assert.equal(driverAuto.webviewDevtoolsPort, 10942);
      const autoEnv = createdClients[1].start.mock.calls[0].arguments[1] as NodeJS.ProcessEnv;
      assert.equal(autoEnv.WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS, '--remote-debugging-port=10942');
    });

    it('restarts the server and retries when init fails with a COM type initializer error', async () => {
      mock.timers.enable({apis: ['setTimeout']});
      try {
        const driver = createSessionDriver({app: 'none'});
        let initCalls = 0;
        driver.sendCommand.mock.mockImplementation(async (method: string) => {
          if (method === 'init' && ++initCalls === 1) {
            throw new Error('The type initializer for UIAutomation threw an exception.');
          }
          return null;
        });

        const startPromise = startServerSession.call(driver);
        await new Promise((resolve) => setImmediate(resolve));
        mock.timers.tick(500);
        await startPromise;

        assert.equal(createdClients.length, 2);
        assertCalledTimes(createdClients[0].dispose, 1);
        assertCalledTimes(createdClients[1].start, 1);
        assertCalledWith(driver.sendCommand, 'setRootElementNull', {});
      } finally {
        mock.timers.reset();
      }
    });

    it('rethrows the COM type initializer error after exhausting MAX_INIT_RETRIES', async () => {
      mock.timers.enable({apis: ['setTimeout']});
      try {
        const driver = createSessionDriver({app: 'none'});
        driver.sendCommand.mock.mockImplementation(async (method: string) => {
          if (method === 'init') {
            throw new Error('The type initializer for UIAutomation threw an exception.');
          }
          return null;
        });

        const rejection = assert.rejects(
          startServerSession.call(driver),
          /The type initializer for UIAutomation threw an exception/,
        );
        for (let retry = 0; retry < 4; retry++) {
          await new Promise((resolve) => setImmediate(resolve));
          mock.timers.tick(500);
        }
        await rejection;

        assert.equal(createdClients.length, 5);
        for (let i = 0; i < 4; i++) {
          assertCalledTimes(createdClients[i].dispose, 1);
        }
        assertNotCalled(createdClients[4].dispose);
      } finally {
        mock.timers.reset();
      }
    });

    it('propagates non-type-initializer init errors immediately without retrying', async () => {
      const driver = createSessionDriver({app: 'none'});
      driver.sendCommand.mock.mockImplementation(async (method: string) => {
        if (method === 'init') {
          throw new Error('fatal protocol error');
        }
        return null;
      });

      await assert.rejects(startServerSession.call(driver), /fatal protocol error/);
      assert.equal(createdClients.length, 1);
    });

    it('returns early when noReset is true and attaching to a running app succeeds, or falls back to launch', async () => {
      const driverAttach = createSessionDriver({app: 'C:\\Windows\\notepad.exe'}, {noReset: true});
      driverAttach.tryAttachToRunningApp.mock.mockImplementation(async () => true);

      await startServerSession.call(driverAttach);
      assertCalledWith(driverAttach.tryAttachToRunningApp, 'C:\\Windows\\notepad.exe');
      assertNotCalled(driverAttach.changeRootElement);

      const driverFallback = createSessionDriver({app: 'C:\\Windows\\notepad.exe'}, {noReset: true});
      driverFallback.tryAttachToRunningApp.mock.mockImplementation(async () => false);

      await startServerSession.call(driverFallback);
      assertCalledWith(driverFallback.tryAttachToRunningApp, 'C:\\Windows\\notepad.exe');
      assertCalledWith(driverFallback.changeRootElement, 'C:\\Windows\\notepad.exe');
    });

    it('does not launch a running app again when noReset is true and IE mode cannot be enabled', async () => {
      const driver = createSessionDriver({app: 'C:\\Program Files\\Internet Explorer\\iexplore.exe'}, {noReset: true});
      driver.tryAttachToRunningApp = tryAttachToRunningApp.bind(driver);
      driver.enableIEMode.mock.mockImplementation(async () => {
        throw new Error('Cannot start IEBridge');
      });
      user32.getWindowAllHandlesForProcessIds.mock.mockImplementation(() => [222]);
      isIEWindowHwnd.mock.mockImplementation(() => true);
      queueResolved(driver.sendCommand, null, [4001], 'el-222', null, 'root-1', '222');

      await assert.rejects(startServerSession.call(driver), /Cannot start IEBridge/);
      assertNotCalled(driver.changeRootElement);
    });

    it('attaches via numeric appTopLevelWindow handle and rejects invalid handles', async () => {
      const driverValid = createSessionDriver({appTopLevelWindow: '0x1a2b'});
      await startServerSession.call(driverValid);
      assertCalledWith(driverValid.changeRootElement, 0x1a2b);

      const driverInvalid = createSessionDriver({appTopLevelWindow: 'not-a-handle'});
      await assert.rejects(
        startServerSession.call(driverInvalid),
        /Capability 'appTopLevelWindow' is not a valid native window handle/,
      );
    });
  });

  describe('tryAttachToRunningApp', () => {
    it('scans visible window handles for UWP AUMIDs', async () => {
      const driver = createSessionDriver();
      user32.getAllWindowHandles.mock.mockImplementation(() => [101, 202]);
      driver.attachToWindowHandles.mock.mockImplementation(async () => true);

      const attached = await tryAttachToRunningApp.call(driver, 'Microsoft.WindowsCalculator_8wekyb3d8bbwe!App');
      assert.equal(attached, true);
      assertCalledWith(driver.attachToWindowHandles, [101, 202]);
      assertNotCalled(driver.sendCommand);
    });

    it('attaches to the most recent window of a running Win32 process and enables IE mode when hwnd is IE', async () => {
      const driver = createSessionDriver();
      user32.getWindowAllHandlesForProcessIds.mock.mockImplementation(() => [111, 222]);
      isIEWindowHwnd.mock.mockImplementation((hwnd: number) => hwnd === 222);
      queueResolved(driver.sendCommand, [4001], 'el-222', null, 'root-1', '222');

      const attached = await tryAttachToRunningApp.call(driver, 'C:\\Program Files\\App\\MyApp.exe');

      assert.equal(attached, true);
      assertCalledWith(driver.sendCommand, 'getProcessIds', {processName: 'myapp'});
      assertCalledWith(driver.sendCommand, 'elementFromHandle', {handle: 222});
      assertCalledWith(driver.sendCommand, 'setRootElementFromElementId', {elementId: 'el-222'});
      assertCalledWith(driver.sendCommand, 'getProperty', {elementId: 'root-1', property: 'NativeWindowHandle'});
      assertCalledWith(user32.trySetForegroundWindow, 222);
      assertCalledWith(driver.enableIEMode, 222);
    });

    it('returns false when no process, no window handle, empty elementId, or an error occurs', async () => {
      const driverNoProc = createSessionDriver();
      queueResolved(driverNoProc.sendCommand, []);
      assert.equal(await tryAttachToRunningApp.call(driverNoProc, 'notepad'), false);

      const driverNoHandles = createSessionDriver();
      queueResolved(driverNoHandles.sendCommand, [123]);
      user32.getWindowAllHandlesForProcessIds.mock.mockImplementation(() => []);
      assert.equal(await tryAttachToRunningApp.call(driverNoHandles, 'notepad.exe'), false);

      const driverEmptyEl = createSessionDriver();
      queueResolved(driverEmptyEl.sendCommand, [123], '');
      user32.getWindowAllHandlesForProcessIds.mock.mockImplementation(() => [55]);
      assert.equal(await tryAttachToRunningApp.call(driverEmptyEl, 'notepad.exe'), false);

      const driverErr = createSessionDriver();
      driverErr.sendCommand.mock.mockImplementation(async () => {
        throw new Error('pipe closed');
      });
      assert.equal(await tryAttachToRunningApp.call(driverErr, 'notepad.exe'), false);
    });
  });

  describe('terminateServerSession', () => {
    it('no-ops when no serverClient is active and disposes active client', async () => {
      const driver = createSessionDriver();
      await terminateServerSession.call(driver);
      assert.equal(driver.serverClient, undefined);

      const client = new FakeWincoreServerClient(driver.log);
      driver.serverClient = client;
      await terminateServerSession.call(driver);
      assertCalledTimes(client.dispose, 1);
      assert.equal(driver.serverClient, undefined);
    });
  });
});
