// Run with `pnpm test` (node --test). Covers the refresh-and-retry path of the API client and the server address.
import assert from 'node:assert/strict';
import { test } from 'node:test';

import { ApiError, createClient, normalizeServerUrl, probeServer, signInErrorMessage, type Tokens } from './client.ts';

function setup(handler: (url: string, token: string | null) => Response, baseUrl = () => 'http://api') {
  let tokens: Tokens | null = { accessToken: 'old', refreshToken: 'r1' };
  const calls: string[] = [];
  let signedOut = 0;
  const client = createClient(
    baseUrl,
    { get: async () => tokens, set: async (next) => void (tokens = next) },
    () => void signedOut++,
    (async (url: string, init: RequestInit) => {
      calls.push(url.replace('http://api', ''));
      const auth = (init.headers as Record<string, string>).Authorization ?? null;
      return handler(url, auth?.replace('Bearer ', '') ?? null);
    }) as typeof fetch,
  );
  return { client, calls, tokens: () => tokens, signedOut: () => signedOut };
}

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });

test('an expired access token is refreshed once and the request retried, even for concurrent requests', async () => {
  const s = setup((url, token) => {
    if (url.endsWith('/api/auth/refresh')) return json({ accessToken: 'new', refreshToken: 'r2' });
    return token === 'new' ? json({ ok: true }) : new Response(null, { status: 401 });
  });

  const results = await Promise.all([s.client.request('/api/projects'), s.client.request('/api/auth/me')]);

  assert.deepEqual(results, [{ ok: true }, { ok: true }]);
  assert.equal(s.calls.filter((path) => path === '/api/auth/refresh').length, 1);
  assert.deepEqual(s.tokens(), { accessToken: 'new', refreshToken: 'r2' });
  assert.equal(s.signedOut(), 0);
});

test('a rejected refresh clears the tokens and signs the user out', async () => {
  const s = setup(() => new Response(null, { status: 401 }));

  await assert.rejects(s.client.request('/api/projects'), (error) => error instanceof ApiError && error.status === 401);

  assert.equal(s.tokens(), null);
  assert.equal(s.signedOut(), 1);
});

test('a server error during refresh keeps the tokens, so an outage does not sign anyone out', async () => {
  const s = setup((url) => new Response(null, { status: url.endsWith('/refresh') ? 503 : 401 }));

  await assert.rejects(s.client.request('/api/projects'), (error) => error instanceof ApiError && error.status === 503);

  assert.deepEqual(s.tokens(), { accessToken: 'old', refreshToken: 'r1' });
  assert.equal(s.signedOut(), 0);
});

test('login stores the tokens, and wrong credentials store nothing', async () => {
  const s = setup((_, token) => (token === null ? json({ accessToken: 'a', refreshToken: 'r' }) : json({})));
  assert.equal(await s.client.login('admin', 'secret'), true);
  assert.deepEqual(s.tokens(), { accessToken: 'a', refreshToken: 'r' });

  const rejected = setup(() => new Response(null, { status: 401 }));
  assert.equal(await rejected.client.login('admin', 'wrong'), false);
  assert.deepEqual(rejected.tokens(), { accessToken: 'old', refreshToken: 'r1' });
});

test('each request goes to the server address current at that moment', async () => {
  let server = 'http://one:5274';
  const urls: string[] = [];
  const s = setup(
    (url) => {
      urls.push(url);
      return json({});
    },
    () => server,
  );

  await s.client.request('/api/projects');
  server = 'https://two.example';
  await s.client.request('/api/projects');
  await s.client.login('admin', 'secret');

  assert.deepEqual(urls, ['http://one:5274/api/projects', 'https://two.example/api/projects', 'https://two.example/api/auth/token']);
});

test('a request, a refresh and a sign-in give up on a server that never answers, and keep the tokens', async () => {
  const saved: Tokens = { accessToken: 'old', refreshToken: 'r1' };
  // Answers 401 to the paths in `answering`, so the request moves on to a refresh, and hangs on every other path.
  const hangingClient = (answering: string[] = []) => {
    const state = { tokens: saved as Tokens | null, signedOut: 0, hung: [] as string[] };
    const fetcher = ((url: string, init: RequestInit) => {
      const path = url.replace('http://api', '');
      if (answering.includes(path)) return Promise.resolve(new Response(null, { status: 401 }));
      state.hung.push(path);
      // Node's timeout timer does not keep the process alive, unlike a real pending request, so this one does.
      const alive = setTimeout(() => {}, 5_000);
      return new Promise((_, reject) =>
        init.signal!.addEventListener('abort', () => {
          clearTimeout(alive);
          reject(init.signal!.reason);
        }),
      );
    }) as unknown as typeof fetch;
    const store = { get: async () => state.tokens, set: async (next: Tokens | null) => void (state.tokens = next) };
    return { state, client: createClient(() => 'http://api', store, () => void state.signedOut++, fetcher, 10) };
  };

  const request = hangingClient();
  await assert.rejects(request.client.request('/api/auth/me'), { name: 'TimeoutError' });
  assert.deepEqual(request.state, { tokens: saved, signedOut: 0, hung: ['/api/auth/me'] });

  const refresh = hangingClient(['/api/auth/me']);
  await assert.rejects(refresh.client.request('/api/auth/me'), { name: 'TimeoutError' });
  assert.deepEqual(refresh.state, { tokens: saved, signedOut: 0, hung: ['/api/auth/refresh'] });

  const login = hangingClient();
  const message = await login.client.login('admin', 'secret').then(String, signInErrorMessage);
  assert.equal(message, 'Could not reach the server. Check your connection and try again.');
  assert.deepEqual(login.state, { tokens: saved, signedOut: 0, hung: ['/api/auth/token'] });
});

test('a server address is trimmed, loses trailing slashes, and must be http or https', () => {
  assert.equal(normalizeServerUrl('  http://192.168.1.10:5274/// '), 'http://192.168.1.10:5274');
  assert.equal(normalizeServerUrl('HTTPS://chaos.example/base/'), 'HTTPS://chaos.example/base');
  for (const bad of ['', '   ', '192.168.1.10:5274', 'ftp://host', 'http://', 'http:///path', 'http://two words', 'http://host?x=1'])
    assert.equal(normalizeServerUrl(bad), null, bad);
});

test('probing a server tells ChaosLab, another server, and no answer apart', async () => {
  const answering = (status: number) => (async () => new Response(null, { status })) as unknown as typeof fetch;
  assert.equal(await probeServer('http://api', answering(401)), 'ok');
  assert.equal(await probeServer('http://api', answering(200)), 'notChaosLab');
  assert.equal(await probeServer('http://api', answering(404)), 'notChaosLab');
  // A reverse proxy whose ChaosLab backend is down: the address is right, the server is not running.
  assert.equal(await probeServer('http://api', answering(502)), 'unreachable');
  assert.equal(await probeServer('http://api', (async () => Promise.reject(new TypeError('Network request failed'))) as typeof fetch), 'unreachable');

  // A wrong LAN address can leave the request hanging; the probe gives up instead of waiting.
  const hanging = ((_: string, init: RequestInit) =>
    new Promise((_, reject) => init.signal!.addEventListener('abort', () => reject(new Error('aborted'))))) as unknown as typeof fetch;
  assert.equal(await probeServer('http://api', hanging, 10), 'unreachable');
});

test('a failed sign-in names a server error, and keeps the connection message for a proxy or no answer', async () => {
  const unreachable = 'Could not reach the server. Check your connection and try again.';
  // What the sign-in screen shows for each answer to POST /api/auth/token: null for credentials it rejects.
  const shown = async (answer: () => Response) => {
    const s = setup(answer);
    try {
      return (await s.client.login('admin', 'secret')) ? 'signed in' : null;
    } catch (e) {
      return signInErrorMessage(e);
    }
  };

  assert.equal(await shown(() => new Response(null, { status: 401 })), null);
  assert.equal(await shown(() => new Response(null, { status: 500 })), 'The server hit an error (HTTP 500). Try again or check its logs.');
  assert.equal(await shown(() => new Response(null, { status: 531 })), 'The server hit an error (HTTP 531). Try again or check its logs.');
  for (const status of [502, 503, 504, 511, 520, 521, 522, 524, 530]) assert.equal(await shown(() => new Response(null, { status })), unreachable, String(status));
  assert.equal(
    await shown(() => {
      throw new TypeError('Network request failed');
    }),
    unreachable,
  );
});
