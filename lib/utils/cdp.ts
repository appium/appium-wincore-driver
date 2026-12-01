import http from 'node:http';

import type {AppiumWincoreDriver} from '../driver.js';

/**
 * Sends a GET request to a Chrome DevTools Protocol HTTP endpoint and parses the JSON response.
 * Rejects on connection errors, timeouts and invalid JSON. Call with `this` bound to the driver to log.
 */
export async function cdpRequest<T = unknown>(
  this: AppiumWincoreDriver | undefined,
  {host, port, endpoint, timeout},
): Promise<T> {
  if (this?.log) {
    this.log.debug(`Sending request to ${host}:${port}${endpoint}`);
  }

  return new Promise<T>((resolve, reject) => {
    const options = {
      hostname: host,
      port,
      path: endpoint,
      method: 'GET',
      agent: new http.Agent({keepAlive: false}),
      timeout,
    };

    const req = http.request(options, (res) => {
      let data = '';

      res.on('data', (chunk) => {
        data += chunk;
      });

      res.on('end', () => {
        try {
          resolve(JSON.parse(data));
        } catch (err) {
          reject(err);
        }
      });
    });

    req.on('error', reject);

    req.on('timeout', () => {
      req.destroy(new Error('Request timed out'));
    });

    req.end();
  });
}
