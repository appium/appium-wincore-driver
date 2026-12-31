import type {ChildProcessWithoutNullStreams} from 'node:child_process';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import type {WriteStream} from 'node:fs';
import {createWriteStream} from 'node:fs';
import {dirname, join} from 'node:path';
import {fileURLToPath} from 'node:url';

import {errors} from 'appium/driver.js';

import type {ServerRequest, ServerResponse} from './protocol.js';

const SERVER_EXE_NAME = 'WincoreServer.exe';
const DISPOSE_TIMEOUT_MS = 2000;

export class WincoreServerClient {
  private process?: ChildProcessWithoutNullStreams;
  private requestId = 0;
  private buffer = '';
  private pendingRequests = new Map<
    number,
    {
      resolve: (value: unknown) => void;
      reject: (reason: Error) => void;
      method: string;
      startTime: number;
    }
  >();
  private log: {
    info: (...args: unknown[]) => void;
    debug: (...args: unknown[]) => void;
    warn: (...args: unknown[]) => void;
    error: (...args: unknown[]) => void;
  };
  private recordingStream?: WriteStream;

  constructor(log: WincoreServerClient['log'], recordingPath?: string) {
    this.log = log;
    if (recordingPath) {
      this.recordingStream = createWriteStream(recordingPath, {encoding: 'utf8'});
    }
  }

  private getServerPath(): string {
    // Allow overriding the server exe path via environment variable
    if (process.env.WINCORE_SERVER_PATH) {
      return process.env.WINCORE_SERVER_PATH;
    }
    // module dir at runtime is build/lib/server/, so go up 3 levels to project root
    return join(dirname(fileURLToPath(import.meta.url)), '..', '..', '..', 'native', 'win-x64', SERVER_EXE_NAME);
  }

  async start(recordingPath?: string, env?: NodeJS.ProcessEnv): Promise<void> {
    const serverPath = this.getServerPath();
    this.log.info(`Starting WincoreServer from: ${serverPath}`);

    const args: string[] = [];
    if (recordingPath) {
      args.push('--record', recordingPath);
    }

    let server: ChildProcessWithoutNullStreams;
    try {
      server = spawn(serverPath, args, env ? {env} : undefined);
      await once(server, 'spawn');
    } catch (e) {
      this.closeRecordingStream();
      throw new errors.UnknownError(`Cannot start WincoreServer from '${serverPath}': ${(e as Error).message}`);
    }

    this.process = server;
    this.process.stdout.setEncoding('utf8');
    this.process.stderr.setEncoding('utf8');

    this.process.stdout.on('data', (chunk: string) => {
      this.buffer += chunk;
      this.processBuffer();
    });

    this.process.stderr.on('data', (chunk: string) => {
      // Server logs go to stderr - forward to driver log
      const lines = chunk.split('\n').filter(Boolean);
      for (const line of lines) {
        this.log.debug(`[server] ${line}`);
      }
    });

    this.process.on('exit', (code) => {
      this.log.info(`WincoreServer exited with code ${code}`);
      // Reject all pending requests
      for (const [id, pending] of this.pendingRequests) {
        pending.reject(
          new errors.UnknownError(`Server process exited while waiting for response to ${pending.method} (id=${id})`),
        );
      }
      this.pendingRequests.clear();
      this.process = undefined;
    });

    // An 'error' event without a listener would end the whole Appium process
    this.process.on('error', (e) => this.log.warn(`WincoreServer process error: ${e.message}`));
    this.process.stdin.on('error', (e) => this.log.warn(`WincoreServer input error: ${e.message}`));

    // Wait a moment for the server to start
    await new Promise<void>((resolve) => setTimeout(resolve, 100));

    // Verify the server is running with a ping
    try {
      const result = await this.sendCommand('debug:ping', {});
      this.log.info(`WincoreServer started: ${JSON.stringify(result)}`);
    } catch (e) {
      await this.dispose().catch((disposeErr) => {
        this.log.warn(`Failed to dispose WincoreServer after startup ping error: ${(disposeErr as Error).message}`);
      });
      throw e;
    }
  }

  async sendCommand(method: string, params: Record<string, unknown>): Promise<unknown> {
    if (!this.process) {
      throw new errors.UnknownError('WincoreServer is not running.');
    }

    const process = this.process;
    const id = ++this.requestId;
    const request: ServerRequest = {id, method, params};
    const json = JSON.stringify(request);

    if (this.recordingStream) {
      this.recordingStream.write(
        JSON.stringify({
          ts: new Date().toISOString(),
          direction: 'request',
          ...request,
        }) + '\n',
      );
    }

    return new Promise<unknown>((resolve, reject) => {
      this.pendingRequests.set(id, {resolve, reject, method, startTime: Date.now()});
      process.stdin.write(json + '\n', (e) => {
        if (e && this.pendingRequests.delete(id)) {
          reject(new errors.UnknownError(`Cannot send ${method} to WincoreServer: ${e.message}`));
        }
      });
    });
  }

  private processBuffer(): void {
    const lines = this.buffer.split('\n');
    // Keep the last partial line in the buffer
    this.buffer = lines.pop() ?? '';

    for (const line of lines) {
      if (!line.trim()) {
        continue;
      }

      try {
        const response: ServerResponse = JSON.parse(line);
        const pending = this.pendingRequests.get(response.id);

        if (!pending) {
          this.log.warn(`Received response for unknown request id=${response.id}`);
          continue;
        }

        this.pendingRequests.delete(response.id);

        if (response.warning) {
          this.log.warn(response.warning);
        }

        if (this.recordingStream) {
          this.recordingStream.write(
            JSON.stringify({
              ts: new Date().toISOString(),
              direction: 'response',
              id: response.id,
              result: response.result,
              warning: response.warning,
              error: response.error,
              duration_ms: response.duration_ms,
            }) + '\n',
          );
        }

        const elapsed = Date.now() - pending.startTime;
        if (elapsed > 500) {
          this.log.warn(`SLOW command: ${pending.method} took ${elapsed}ms (server: ${response.duration_ms}ms)`);
        }

        if (response.error) {
          const errorMessage = `${response.error.code}: ${response.error.message}`;
          switch (response.error.code) {
            case 'ElementNotFound':
              pending.reject(new errors.NoSuchElementError(errorMessage));
              break;
            case 'InvalidArgument':
            case 'InvalidCondition':
              pending.reject(new errors.InvalidArgumentError(errorMessage));
              break;
            case 'InvalidSelector':
              pending.reject(new errors.InvalidSelectorError(errorMessage));
              break;
            case 'PatternNotSupported':
              pending.reject(new errors.UnknownError(errorMessage));
              break;
            case 'InvalidElementState':
              pending.reject(new errors.InvalidElementStateError(errorMessage));
              break;
            case 'ElementNotInteractable':
              pending.reject(new errors.ElementNotInteractableError(errorMessage));
              break;
            case 'NoSuchWindow':
              pending.reject(new errors.NoSuchWindowError(errorMessage));
              break;
            case 'ElementNotAvailable':
              pending.reject(new errors.StaleElementReferenceError(errorMessage));
              break;
            default:
              pending.reject(new errors.UnknownError(errorMessage));
          }
        } else {
          pending.resolve(response.result);
        }
      } catch {
        this.log.warn(`Failed to parse server response: ${line}`);
      }
    }
  }

  async dispose(): Promise<void> {
    const proc = this.process;
    if (!proc) {
      this.closeRecordingStream();
      return;
    }

    // Do not wait indefinitely for a 'dispose' reply; a server that failed
    // startup ping may stay alive without answering further requests.
    const waitForExit =
      proc.exitCode != null || proc.signalCode != null || this.process !== proc
        ? Promise.resolve()
        : new Promise<void>((resolve) => {
            const onExit = () => {
              clearTimeout(timeout);
              resolve();
            };
            const timeout = setTimeout(() => {
              proc.off('exit', onExit);
              proc.kill();
              resolve();
            }, DISPOSE_TIMEOUT_MS);

            proc.once('exit', onExit);
          });

    try {
      await Promise.race([this.sendCommand('dispose', {}), waitForExit]);
    } catch {
      // ignore - server may already be shutting down
    }
    await waitForExit;

    if (this.process === proc) {
      for (const [id, pending] of this.pendingRequests) {
        pending.reject(
          new errors.UnknownError(`Server process disposed while waiting for response to ${pending.method} (id=${id})`),
        );
      }
      this.pendingRequests.clear();
      this.closeRecordingStream();
      this.process = undefined;
    } else if (!this.process) {
      this.closeRecordingStream();
    }
  }

  private closeRecordingStream(): void {
    this.recordingStream?.end();
    this.recordingStream = undefined;
  }
}
