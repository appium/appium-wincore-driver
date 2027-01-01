import type {AppiumLogger} from '@appium/types';
import {errors} from 'appium/driver.js';

import {assertSupportedEasingFunction} from '../utils/index.js';
import type {W3CWincoreDriverCaps, WincoreDriverCaps} from './types.js';

const CONFLICT_CHECKED_CAPS = ['app', 'appArguments', 'appWorkingDir', 'appTopLevelWindow'] as const;

/** Adjusts a session request in place before BaseDriver checks it against the constraints. */
export function normalizeSessionCapabilities(w3cCaps: W3CWincoreDriverCaps, log: Pick<AppiumLogger, 'warn'>): void {
  if (typeof w3cCaps?.alwaysMatch?.['appium:appTopLevelWindow'] === 'number') {
    w3cCaps.alwaysMatch['appium:appTopLevelWindow'] = String(w3cCaps.alwaysMatch['appium:appTopLevelWindow']);
  }

  if (typeof w3cCaps?.firstMatch?.some['appium:appTopLevelWindow'] === 'number') {
    w3cCaps.firstMatch['appium:appTopLevelWindow'] = w3cCaps.firstMatch['appium:appTopLevelWindow'].map(String);
  }

  const alwaysMatch = w3cCaps?.alwaysMatch as Record<string, unknown> | undefined;
  if (!alwaysMatch) {
    return;
  }
  for (const cap of CONFLICT_CHECKED_CAPS) {
    const unprefixed = alwaysMatch[cap];
    const prefixed = alwaysMatch[`appium:${cap}`];
    if (unprefixed !== undefined && prefixed !== undefined && unprefixed !== prefixed) {
      log.warn(
        `Conflicting values for '${cap}': unprefixed='${capToString(unprefixed)}', appium:${cap}='${capToString(prefixed)}'. The appium:-prefixed value takes precedence.`,
      );
    }
  }
}

/** Runs the checks that the constraints cannot express, on capabilities without vendor prefixes. */
export function validateSessionCapabilities(caps: WincoreDriverCaps, log: Pick<AppiumLogger, 'info'>): void {
  if (caps.smoothPointerMove) {
    assertSupportedEasingFunction(caps.smoothPointerMove);
  }
  if (caps.app && caps.appTopLevelWindow) {
    throw new errors.InvalidArgumentError('Invalid capabilities. Specify either app or appTopLevelWindow.');
  }
  if (caps.systemPort) {
    log.info(`systemPort capability (${caps.systemPort}) is ignored. AppiumWincoreDriver uses stdin/stdout IPC.`);
  }
}

function capToString(value: unknown): string {
  return typeof value === 'string' ? value : JSON.stringify(value);
}
