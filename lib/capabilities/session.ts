import type {AppiumLogger} from '@appium/types';
import {errors} from 'appium/driver.js';

import {assertSupportedEasingFunction} from '../utils/index.js';
import type {W3CWincoreDriverCaps, WincoreDriverCaps} from './types.js';

const CONFLICT_CHECKED_CAPS = ['app', 'appArguments', 'appWorkingDir', 'appTopLevelWindow'] as const;

/** Adjusts a session request in place before BaseDriver checks it against the constraints. */
export function normalizeSessionCapabilities(w3cCaps: W3CWincoreDriverCaps, log: Pick<AppiumLogger, 'warn'>): void {
  const firstMatch = Array.isArray(w3cCaps?.firstMatch) ? w3cCaps.firstMatch : [];
  for (const candidate of [w3cCaps?.alwaysMatch, ...firstMatch]) {
    if (typeof candidate?.['appium:appTopLevelWindow'] === 'number') {
      candidate['appium:appTopLevelWindow'] = String(candidate['appium:appTopLevelWindow']);
    }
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
