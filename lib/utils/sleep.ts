import {sleep} from 'asyncbox';

/**
 * Sleep for user-supplied delays: null, numeric strings and negatives are coerced instead of throwing.
 * TODO: replace with asyncbox's strict `sleep` once the execute-method defaults are valid.
 */
export function lenientSleep(ms: unknown): Promise<void> {
  const delay = Number(ms);
  return sleep(Number.isFinite(delay) ? Math.max(delay, 0) : 0);
}
