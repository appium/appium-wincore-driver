/**
 * A server process that cannot start or that ends must only fail the commands of its own session.
 */
import assert from 'node:assert/strict';
import * as childProcess from 'node:child_process';
import {writeFileSync} from 'node:fs';
import {mkdtemp, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {describe, it, mock} from 'node:test';

import {mockModule} from '../helpers/mock.js';

const MISSING_EXE = 'no-such-dir/server.exe';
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
mockModule('node:child_process', {
  ...childProcess,
  spawn: (_file: string, _args: string[], opts: childProcess.SpawnOptions = {}) => childProcess.spawn(...command, opts),
});
const {WincoreServerClient} = await import('../../lib/server/client.js');
const {IESession} = await import('../../lib/ie/session.js');
const {ScreenRecorder} = await import('../../lib/commands/screen-recorder.js');

const log = {info: mock.fn(), debug: mock.fn(), warn: mock.fn(), error: mock.fn()};
const longText = 'x'.repeat(5_000_000);

describe('WincoreServerClient process errors', () => {
  it('fails to start if the server cannot be started', async () => {
    command = [MISSING_EXE, []];
    const client = new WincoreServerClient(log);

    await assert.rejects(client.start(), /Cannot start WincoreServer from .*ENOENT/);
    await assert.rejects(client.sendCommand('debug:ping', {}), /WincoreServer is not running/);
  });

  it('fails the command if the server ends while it reads the command', async () => {
    command = [process.execPath, ['-e', SERVER_THAT_ENDS]];
    const client = new WincoreServerClient(log);
    await client.start();

    await assert.rejects(client.sendCommand('setClipboardText', {b64Content: longText}), /setClipboardText/);
  });
});

describe('IESession process errors', () => {
  it('ends the session if the bridge cannot be started', async () => {
    command = [MISSING_EXE, []];
    const reason = await new Promise<string>((resolve) => new IESession(1, resolve));

    assert.match(reason, /ENOENT/);
  });

  it('fails the command if the bridge ends while it reads the command', async () => {
    command = [process.execPath, ['-e', SERVER_THAT_ENDS]];
    const session = new IESession(1);
    await session.click('1');

    await assert.rejects(session.setValue('1', longText), /IEBridge/);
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
