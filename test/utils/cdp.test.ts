/**
 * Unit tests for lib/utils/cdp.ts
 */
import assert from 'node:assert/strict';
import http from 'node:http';
import type {AddressInfo} from 'node:net';
import {describe, it, mock} from 'node:test';

import {cdpRequest} from '../../lib/utils/cdp.js';

function startServer(handler: http.RequestListener): Promise<{server: http.Server; port: number}> {
  return new Promise((resolve, reject) => {
    const server = http.createServer(handler);
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const addr = server.address() as AddressInfo;
      resolve({server, port: addr.port});
    });
  });
}

function closeServer(server: http.Server): Promise<void> {
  return new Promise((resolve) => {
    server.closeAllConnections();
    server.close(() => resolve());
  });
}

describe('cdpRequest', () => {
  it('fetches and parses JSON from the CDP endpoint and logs when bound to a driver', async () => {
    let capturedMethod: string | undefined;
    let capturedUrl: string | undefined;
    const {server, port} = await startServer((req, res) => {
      capturedMethod = req.method;
      capturedUrl = req.url;
      res.writeHead(200, {'Content-Type': 'application/json'});
      res.end(JSON.stringify({Browser: 'Edg/124.0', 'Protocol-Version': '1.3'}));
    });

    try {
      const debug = mock.fn();
      const result = await cdpRequest.call({log: {debug}} as any, {
        host: '127.0.0.1',
        port,
        endpoint: '/json/version',
        timeout: 2000,
      });

      assert.equal(capturedMethod, 'GET');
      assert.equal(capturedUrl, '/json/version');
      assert.deepEqual(result, {Browser: 'Edg/124.0', 'Protocol-Version': '1.3'});
      assert.equal(debug.mock.callCount(), 1);
      assert.match(String(debug.mock.calls[0].arguments[0]), /127\.0\.0\.1:\d+\/json\/version/);
    } finally {
      await closeServer(server);
    }
  });

  it('works without a bound driver context', async () => {
    const {server, port} = await startServer((_req, res) => {
      res.writeHead(200, {'Content-Type': 'application/json'});
      res.end(JSON.stringify([{id: 'target-1'}]));
    });

    try {
      const result = await cdpRequest.call(undefined, {
        host: '127.0.0.1',
        port,
        endpoint: '/json/list',
        timeout: 2000,
      });
      assert.deepEqual(result, [{id: 'target-1'}]);
    } finally {
      await closeServer(server);
    }
  });

  it('rejects when the endpoint returns invalid JSON', async () => {
    const {server, port} = await startServer((_req, res) => {
      res.writeHead(200, {'Content-Type': 'text/plain'});
      res.end('not json');
    });

    try {
      await assert.rejects(
        cdpRequest.call(undefined, {
          host: '127.0.0.1',
          port,
          endpoint: '/json/version',
          timeout: 2000,
        }),
        SyntaxError,
      );
    } finally {
      await closeServer(server);
    }
  });

  it('rejects on request timeout', async () => {
    const {server, port} = await startServer((_req, _res) => {
      // Intentionally never respond so the client timeout triggers.
    });

    try {
      await assert.rejects(
        cdpRequest.call(undefined, {
          host: '127.0.0.1',
          port,
          endpoint: '/json/version',
          timeout: 50,
        }),
        /Request timed out/,
      );
    } finally {
      await closeServer(server);
    }
  });

  it('rejects when the connection fails', async () => {
    const {server, port} = await startServer((_req, res) => res.end('{}'));
    await closeServer(server);

    await assert.rejects(
      cdpRequest.call(undefined, {
        host: '127.0.0.1',
        port,
        endpoint: '/json/version',
        timeout: 2000,
      }),
    );
  });
});
