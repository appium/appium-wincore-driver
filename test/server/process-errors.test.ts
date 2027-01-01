/**
 * A server process that cannot start or that ends must only fail the commands of its own session.
 */
import assert from 'node:assert/strict';
import * as childProcess from 'node:child_process';
import {once} from 'node:events';
import {writeFileSync} from 'node:fs';
import {mkdtemp, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {describe, it, mock} from 'node:test';

import {mockModule} from '../helpers/mock.js';
import {createUser32Mock, mockUser32} from '../helpers/user32.js';

const MISSING_EXE = 'no-such-dir/server.exe';
// spawn() throws at once if the command line is too long
const TOO_LONG_COMMAND: [string, string[]] = [process.execPath, ['x'.repeat(5_000_000)]];
// Answers each request, and ends without an answer in the middle of a long one
const SERVER_THAT_ENDS = `
  let input = '';
  process.stdin.setEncoding('utf8').on('data', (chunk) => {
    input += chunk;
    if (input.length > 100000) process.kill(process.pid, 'SIGKILL');
    const lines = input.split('\\n');
    input = lines.pop();
    for (const line of lines) {
      const {id, seq} = JSON.parse(line);
      console.log(JSON.stringify({id, seq, ok: true, result: 'pong', duration_ms: 0}));
    }
  });`;

let command: [string, string[]];
let lastProcess: childProcess.ChildProcess;
mockModule('node:child_process', {
  ...childProcess,
  spawn: (_file: string, _args: string[], opts: childProcess.SpawnOptions = {}) =>
    (lastProcess = childProcess.spawn(...command, opts)),
});
mockUser32(createUser32Mock());
const {WincoreServerClient} = await import('../../lib/server/client.js');
const {IESession} = await import('../../lib/ie/session.js');
const {ScreenRecorder} = await import('../../lib/commands/screen-recorder.js');
const {enableIEMode, terminateIEMode} = await import('../../lib/commands/ie-session.js');

const log = {info: mock.fn(), debug: mock.fn(), warn: mock.fn(), error: mock.fn()};
const longText = 'x'.repeat(5_000_000);

describe('WincoreServerClient process errors', () => {
  it('fails to start if the server cannot be started', async () => {
    command = [MISSING_EXE, []];
    const client = new WincoreServerClient(log);

    await assert.rejects(client.start(), /Cannot start WincoreServer from .*ENOENT/);
    await assert.rejects(client.sendCommand('debug:ping', {}), /WincoreServer is not running/);
  });

  it('names the server if spawn() throws', async () => {
    command = TOO_LONG_COMMAND;

    await assert.rejects(
      new WincoreServerClient(log).start(),
      /Cannot start WincoreServer from .*(E2BIG|ENAMETOOLONG)/,
    );
  });

  it('fails the command if the server ends while it reads the command', async () => {
    command = [process.execPath, ['-e', SERVER_THAT_ENDS]];
    const client = new WincoreServerClient(log);
    await client.start();

    await assert.rejects(client.sendCommand('setClipboardText', {b64Content: longText}), /setClipboardText/);
  });

  it('closes the recording stream when spawn fails or dispose runs after exit', async (t) => {
    const dir = await mkdtemp(join(tmpdir(), 'wincore-rec-'));
    const streamsToClose: Array<NodeJS.EventEmitter & {closed?: boolean}> = [];
    t.after(async () => {
      for (const s of streamsToClose) {
        if (!s.closed) {
          (s as {end?: () => void}).end?.();
          await once(s, 'close');
        }
      }
      await rm(dir, {recursive: true, force: true});
    });

    command = [MISSING_EXE, []];
    const failStartClient = new WincoreServerClient(log, join(dir, 'start-fail.jsonl'));
    const failStartStream = (failStartClient as any).recordingStream;
    streamsToClose.push(failStartStream);
    await assert.rejects(failStartClient.start(), /Cannot start WincoreServer/);
    assert.equal(failStartStream.writableEnded, true);

    command = [process.execPath, ['-e', SERVER_THAT_ENDS]];
    const exitedClient = new WincoreServerClient(log, join(dir, 'after-exit.jsonl'));
    const exitedStream = (exitedClient as any).recordingStream;
    streamsToClose.push(exitedStream);
    await exitedClient.start();
    const exitedProc = lastProcess;
    const exited = once(exitedProc, 'exit');
    exitedProc.kill('SIGKILL');
    await exited;
    await exitedClient.dispose();
    assert.equal(exitedStream.writableEnded, true);
  });

  it('does not wait for the dispose timeout when the server exits without replying to dispose', async (t) => {
    const exitOnDispose = `
      let input = '';
      process.stdin.setEncoding('utf8').on('data', (chunk) => {
        input += chunk;
        const lines = input.split('\\n');
        input = lines.pop();
        for (const line of lines) {
          if (!line) continue;
          const {id, method} = JSON.parse(line);
          if (method === 'dispose') {
            process.exit(0);
          }
          console.log(JSON.stringify({id, ok: true, result: 'pong', duration_ms: 0}));
        }
      });`;
    const dir = await mkdtemp(join(tmpdir(), 'wincore-dispose-'));
    command = [process.execPath, ['-e', exitOnDispose]];
    const client = new WincoreServerClient(log, join(dir, 'dispose.jsonl'));
    const stream = (client as any).recordingStream;
    t.after(async () => {
      if (lastProcess && lastProcess.exitCode === null && lastProcess.signalCode === null) {
        lastProcess.kill();
      }
      if (!stream.closed) {
        stream.end();
        await once(stream, 'close');
      }
      await rm(dir, {recursive: true, force: true});
    });
    await client.start();

    const start = performance.now();
    await client.dispose();
    const elapsed = performance.now() - start;
    assert.ok(elapsed < 1000, `Expected dispose() to return promptly, took ${Math.round(elapsed)}ms`);
    assert.equal(stream.writableEnded, true);
  });

  it('disposes the spawned server and recording stream if the startup ping fails', async (t) => {
    const failPing = `
      let input = '';
      process.stdin.setEncoding('utf8').on('data', (chunk) => {
        input += chunk;
        const lines = input.split('\\n');
        input = lines.pop();
        for (const line of lines) {
          if (!line) continue;
          const {id, method} = JSON.parse(line);
          if (method === 'debug:ping') {
            console.log(JSON.stringify({id, error: {code: 'InternalError', message: 'ping failed'}, duration_ms: 0}));
          } else {
            console.log(JSON.stringify({id, ok: true, result: 'ok', duration_ms: 0}));
            if (method === 'dispose') {
              process.exit(0);
            }
          }
        }
      });`;
    const dir = await mkdtemp(join(tmpdir(), 'wincore-ping-'));
    command = [process.execPath, ['-e', failPing]];
    const client = new WincoreServerClient(log, join(dir, 'ping-fail.jsonl'));
    const stream = (client as any).recordingStream;
    t.after(async () => {
      if (lastProcess && lastProcess.exitCode === null && lastProcess.signalCode === null) {
        lastProcess.kill();
      }
      if (!stream.closed) {
        stream.end();
        await once(stream, 'close');
      }
      await rm(dir, {recursive: true, force: true});
    });

    await assert.rejects(client.start(), /ping failed/);
    const server = lastProcess;
    assert.equal(stream.writableEnded, true);
    assert.equal((client as any).process, undefined);
    assert.ok(server.exitCode !== null || server.signalCode !== null);
  });

  it('kills the server and rejects start() if startup ping fails and dispose is ignored', async (t) => {
    const hangOnDispose = `
      let input = '';
      process.stdin.setEncoding('utf8').on('data', (chunk) => {
        input += chunk;
        const lines = input.split('\\n');
        input = lines.pop();
        for (const line of lines) {
          if (!line) continue;
          const {id, method} = JSON.parse(line);
          if (method === 'debug:ping') {
            console.log(JSON.stringify({id, error: {code: 'InternalError', message: 'ping failed'}, duration_ms: 0}));
          }
          // Intentionally ignore 'dispose' and stay alive
        }
      });`;
    const dir = await mkdtemp(join(tmpdir(), 'wincore-ping-hang-'));
    command = [process.execPath, ['-e', hangOnDispose]];
    const client = new WincoreServerClient(log, join(dir, 'ping-hang.jsonl'));
    const stream = (client as any).recordingStream;
    t.after(async () => {
      if (lastProcess && lastProcess.exitCode === null && lastProcess.signalCode === null) {
        lastProcess.kill();
      }
      if (!stream.closed) {
        stream.end();
        await once(stream, 'close');
      }
      await rm(dir, {recursive: true, force: true});
    });

    await assert.rejects(client.start(), /ping failed/);
    const server = lastProcess;
    assert.equal(stream.writableEnded, true);
    assert.equal((client as any).process, undefined);
    assert.equal(server.killed, true);
    if (server.exitCode === null && server.signalCode === null) {
      await once(server, 'exit');
    }
  });

  it('rejects other in-flight commands with disposed error when dispose times out', async (t) => {
    const ignoreCommands = `
      let input = '';
      process.stdin.setEncoding('utf8').on('data', (chunk) => {
        input += chunk;
        const lines = input.split('\\n');
        input = lines.pop();
        for (const line of lines) {
          if (!line) continue;
          const {id, method} = JSON.parse(line);
          if (method === 'debug:ping') {
            console.log(JSON.stringify({id, ok: true, result: 'pong', duration_ms: 0}));
          }
          // Intentionally ignore other commands and 'dispose'
        }
      });`;
    command = [process.execPath, ['-e', ignoreCommands]];
    const client = new WincoreServerClient(log);
    t.after(() => {
      if (lastProcess && lastProcess.exitCode === null && lastProcess.signalCode === null) {
        lastProcess.kill();
      }
    });

    await client.start();
    const server = lastProcess;
    const inflight = client.sendCommand('getTitle', {});
    await client.dispose();
    await assert.rejects(inflight, /Server process disposed/);
    assert.equal((client as any).process, undefined);
    if (server.exitCode === null && server.signalCode === null) {
      await once(server, 'exit');
    }
  });
});

describe('IESession process errors', () => {
  it('fails the command if the bridge ends while it reads the command', async () => {
    command = [process.execPath, ['-e', SERVER_THAT_ENDS]];
    const session = new IESession(1);
    await session.start();
    await session.click('1');

    await assert.rejects(session.setValue('1', longText), /IEBridge/);
  });
});

describe('enableIEMode', () => {
  const newDriver = () => ({log, sessionId: '1', ieSession: null, ieContext: false}) as any;

  it('keeps the new bridge if the replaced one ends later', async (t) => {
    command = [process.execPath, ['-e', SERVER_THAT_ENDS]];
    const driver = newDriver();
    t.after(() => terminateIEMode.call(driver));
    await enableIEMode.call(driver, 1);
    const replaced = lastProcess;
    await enableIEMode.call(driver, 2);
    await once(replaced, 'exit');

    assert.equal(driver.ieContext, true);
    await driver.ieSession.click('1');
  });

  it('fails and keeps the current bridge if the new one cannot start', async (t) => {
    command = [process.execPath, ['-e', SERVER_THAT_ENDS]];
    const driver = newDriver();
    t.after(() => terminateIEMode.call(driver));
    await enableIEMode.call(driver, 1);

    for (const failing of [TOO_LONG_COMMAND, [MISSING_EXE, []]] as [string, string[]][]) {
      command = failing;
      await assert.rejects(enableIEMode.call(driver, 2), /Cannot start IEBridge from .*(ENOENT|E2BIG|ENAMETOOLONG)/);
    }

    assert.equal(driver.ieHwnd, 1);
    await driver.ieSession.click('1');
  });
});

describe('ScreenRecorder process errors', () => {
  it('returns the video if ffmpeg has just ended', async (t) => {
    const dir = await mkdtemp(join(tmpdir(), 'wincore-'));
    t.after(() => rm(dir, {recursive: true, force: true}));
    const video = join(dir, 'video.mp4');
    const endOfRecording = join(dir, 'end');
    const recordUntilEnd = `
      const fs = require('node:fs');
      fs.writeFileSync(${JSON.stringify(video)}, 'video');
      setInterval(() => fs.existsSync(${JSON.stringify(endOfRecording)}) && process.exit(0), 10);`;
    command = [process.execPath, ['-e', recordUntilEnd]];
    const recorder = new ScreenRecorder(video, {log, caps: {ffmpegExecutablePath: process.execPath}} as any);
    await recorder.start();

    writeFileSync(endOfRecording, '');
    // Blocks the event loop, so that 'exit' is not handled before stop()
    Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 500);
    assert.equal(await recorder.stop(), video);
  });
});
