import type {AppiumLogger} from '@appium/types';
import {errors} from 'appium/driver.js';

import {assertSupportedEasingFunction} from '../utils/index.js';
import type {WincoreDriverCaps} from './types.js';

/** Runs the checks that the constraints cannot express, on capabilities without vendor prefixes. */
export function validateSessionCapabilities(caps: WincoreDriverCaps, log: Pick<AppiumLogger, 'info'>): void {
  if (caps.smoothPointerMove) {
    assertSupportedEasingFunction(caps.smoothPointerMove);
  }
  const handle: unknown = caps.appTopLevelWindow;
  // 0 is rejected: it is no window handle, and later truthiness checks would skip it
  if (handle !== undefined && typeof handle !== 'string' && !(typeof handle === 'number' && handle)) {
    throw new errors.InvalidArgumentError(`'appTopLevelWindow' must be a string or a non-zero number`);
  }
  if (caps.app && caps.appTopLevelWindow) {
    throw new errors.InvalidArgumentError('Invalid capabilities. Specify either app or appTopLevelWindow.');
  }
  if (caps.systemPort) {
    log.info(`systemPort capability (${caps.systemPort}) is ignored. AppiumWincoreDriver uses stdin/stdout IPC.`);
  }
}
