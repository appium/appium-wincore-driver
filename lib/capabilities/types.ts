import type {DriverCaps, W3CDriverCaps} from '@appium/types';

import type {WincoreDriverConstraints} from './constraints.js';

/** Session capabilities without vendor prefixes */
export type WincoreDriverCaps = DriverCaps<WincoreDriverConstraints>;
/** Capabilities of a W3C session request */
export type W3CWincoreDriverCaps = W3CDriverCaps<WincoreDriverConstraints>;
