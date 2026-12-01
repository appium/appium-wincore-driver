import path from 'node:path';

import {fs, node, util} from 'appium/support.js';

import {MODULE_NAME} from '../constants.js';

/**
 * Resolves the driver version from the module's package.json (read once, then cached).
 * Falls back to `'unknown'` if the read fails, as version stamping must not block session creation.
 */
export const getDriverVersion = util.memoize(async function getDriverVersion(): Promise<string> {
  try {
    const root = node.getModuleRootSync(MODULE_NAME, import.meta.filename);
    if (!root) {
      return 'unknown';
    }
    const pkg = JSON.parse(await fs.readFile(path.join(root, 'package.json'), 'utf8')) as {version?: string};
    return pkg.version ?? 'unknown';
  } catch {
    return 'unknown';
  }
});
