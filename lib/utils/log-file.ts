import type {WriteStream} from 'node:fs';
import {createWriteStream, mkdirSync} from 'node:fs';
import {dirname, join} from 'node:path';

import {MODULE_NAME} from '../constants.js';

type LogLike = {
  [level: string]: unknown;
};

type LogFn = (...args: unknown[]) => void;

/** Handle of an active log mirror: the file it writes to and a function to stop mirroring. */
export type LogFileMirror = {
  path: string;
  detach: () => void;
};

const MIRRORED_LEVELS = ['silly', 'verbose', 'debug', 'info', 'http', 'warn', 'error'] as const;

/** Mirrors the logger's level methods into a log file (`value`: file path, or dir with trailing slash). */
export function attachLogFileMirror(log: LogLike, value: unknown): LogFileMirror {
  const path = resolveLogPath(value);
  mkdirSync(dirname(path), {recursive: true});
  const stream = createWriteStream(path, {encoding: 'utf8', flags: 'a'});

  const restorers: Array<() => void> = [];
  for (const level of MIRRORED_LEVELS) {
    const original = log[level];
    if (typeof original !== 'function') {
      continue;
    }
    const originalFn = original as LogFn;
    const hadOwn = Object.prototype.hasOwnProperty.call(log, level);
    const wrapped: LogFn = (...args: unknown[]) => {
      writeLine(stream, level, args);
      return originalFn.apply(log, args);
    };
    log[level] = wrapped;
    restorers.push(() => {
      if (hadOwn) {
        log[level] = originalFn;
      } else {
        delete log[level];
      }
    });
  }

  writeLine(stream, 'info', [`AppiumWincoreDriver log mirror attached at ${path}`]);

  let detached = false;
  const detach = (): void => {
    if (detached) {
      return;
    }
    detached = true;
    for (const restore of restorers) {
      restore();
    }
    stream.end();
  };
  // Stays after detach: the last writes may fail later, and an unhandled 'error' event ends the Appium process
  stream.on('error', (err) => {
    detach();
    (log.warn as LogFn)(`Stopped mirroring the driver log to '${path}': ${err.message}`);
  });

  return {path, detach};
}

function resolveLogPath(value: unknown): string {
  let dir: string | undefined;
  if (typeof value === 'string' && value.length > 0) {
    if (value.endsWith('\\') || value.endsWith('/')) {
      dir = value;
    } else {
      return value;
    }
  }
  if (!dir) {
    const base =
      process.env.LOCALAPPDATA ?? join(process.env.USERPROFILE ?? process.env.HOME ?? '.', 'AppData', 'Local');
    dir = join(base, MODULE_NAME);
  }
  const timestamp = new Date().toISOString().replace(/[:.]/g, '-');
  return join(dir, `session-${timestamp}.log`);
}

function formatArg(arg: unknown): string {
  if (arg instanceof Error) {
    return arg.stack ?? `${arg.name}: ${arg.message}`;
  }
  if (typeof arg === 'string') {
    return arg;
  }
  try {
    return JSON.stringify(arg);
  } catch {
    return String(arg);
  }
}

function writeLine(stream: WriteStream, level: string, args: unknown[]): void {
  const line = `${new Date().toISOString()} [${level.toUpperCase()}] ${args.map(formatArg).join(' ')}\n`;
  stream.write(line);
}
