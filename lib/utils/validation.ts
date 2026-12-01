import {errors} from 'appium/driver.js';

const SupportedEasingFunctions = Object.freeze(['linear', 'ease', 'ease-in', 'ease-out', 'ease-in-out']);
const CUBIC_BEZIER_REGEX =
  /^cubic-bezier\(\s*(0|1|0?\.\d+|\d+(\.\d+)?)\s*,\s*(-?0|-?1|-?0?\.\d+|-?\d+(\.\d+)?)\s*,\s*(0|1|0?\.\d+|\d+(\.\d+)?)\s*,\s*(-?0|-?1|-?0?\.\d+|-?\d+(\.\d+)?)\s*\)$/;

/** Throws `InvalidArgumentError` unless the value is a CSS easing keyword or a `cubic-bezier(x1,y1,x2,y2)`. */
export function assertSupportedEasingFunction(value: string): void {
  if (!SupportedEasingFunctions.includes(value) && !CUBIC_BEZIER_REGEX.test(value)) {
    throw new errors.InvalidArgumentError(
      `Unsupported or invalid easing function '${value}' in appium:smoothPointerMove capability. ` +
        `Supported functions are [${SupportedEasingFunctions.join(', ')}, cubic-bezier(x1,y1,x2,y2)].`,
    );
  }
}

/** Throws `InvalidArgumentError` unless the capability value is an integer >= `min`. */
export function assertIntegerCap(capName: string, value: number, min: number): void {
  if (!Number.isInteger(value) || value < min) {
    throw new errors.InvalidArgumentError(
      `Invalid capability '${capName}': must be an integer >= ${min} (got ${value}).`,
    );
  }
}
