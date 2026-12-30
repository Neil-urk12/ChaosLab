// Bearer-token HTTP client for the ChaosLab API. No React Native imports, so it runs under `node --test`.

export type Tokens = { accessToken: string; refreshToken: string };
export type TokenStore = { get(): Promise<Tokens | null>; set(tokens: Tokens | null): Promise<void> };

export class ApiError extends Error {
  status: number;
  constructor(status: number) {
    super(`HTTP ${status}`);
    this.status = status;
  }
}

// The server address as typed, trimmed and without trailing slashes; null unless it is an http(s) URL with a host.
export function normalizeServerUrl(input: string): string | null {
  const url = input.trim().replace(/\/+$/, '');
  return /^https?:\/\/[^\s/?#]+(\/[^\s?#]*)?$/i.test(url) ? url : null;
}

// Whether a ChaosLab server answers at a normalized address: its /api/auth/me answers 401 without a token. A 5xx comes
// from a reverse proxy whose backend is down, so it counts as no answer. Times out because a request to a wrong LAN
// address can hang for a minute.
export async function probeServer(baseUrl: string, fetcher: typeof fetch = fetch, timeoutMs = 10_000) {
  const abort = new AbortController();
  const timer = setTimeout(() => abort.abort(), timeoutMs);
  try {
    const res = await fetcher(baseUrl + '/api/auth/me', { signal: abort.signal });
    return res.status === 401 ? 'ok' : res.status >= 500 ? 'unreachable' : 'notChaosLab';
  } catch {
    return 'unreachable';
  } finally {
    clearTimeout(timer);
  }
}

// Whether ChaosLab itself answered with an error. A 502, 503 or 504 from a reverse proxy, or a 520 to 530 from
// Cloudflare, means the backend behind it is down, and a 511 comes from a captive Wi-Fi login page, so they count as
// no answer rather than as a server error.
export function isServerError(status: number) {
  const fromProxy = (status >= 502 && status <= 504) || status === 511 || (status >= 520 && status <= 530);
  return status >= 500 && status < 600 && !fromProxy;
}

// Message for a sign-in whose login request threw: a server error names its status, anything else may be the connection.
export function signInErrorMessage(error: unknown) {
  return error instanceof ApiError && isServerError(error.status)
    ? `The server hit an error (HTTP ${error.status}). Try again or check its logs.`
    : 'Could not reach the server. Check your connection and try again.';
}

// `baseUrl` is read on every request, so a server change takes effect without a new client. Requests time out like the
// probe: a saved address that drops packets would otherwise hang for a minute or two before the phone gives up.
export function createClient(
  baseUrl: () => string,
  store: TokenStore,
  onSignedOut: () => void,
  fetcher: typeof fetch = fetch,
  timeoutMs = 15_000,
) {
  let refreshing: Promise<Tokens | null> | null = null;

  const send = (path: string, method: string, token?: string, body?: unknown) =>
    fetcher(baseUrl() + path, {
      method,
      headers: {
        ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: AbortSignal.timeout(timeoutMs),
    });

  // Saves the tokens of a successful /token or /refresh answer; null means the credentials were rejected.
  async function tokensFrom(res: Response): Promise<Tokens | null> {
    if (res.status === 401) return null;
    if (!res.ok) throw new ApiError(res.status);
    const { accessToken, refreshToken } = await res.json();
    const tokens = { accessToken, refreshToken };
    await store.set(tokens);
    return tokens;
  }

  // Requests that hit a 401 together share one refresh instead of each spending the refresh token.
  const refresh = (refreshToken: string) =>
    (refreshing ??= send('/api/auth/refresh', 'POST', undefined, { refreshToken })
      .then(tokensFrom)
      .finally(() => (refreshing = null)));

  async function signedOut(): Promise<never> {
    await store.set(null);
    onSignedOut();
    throw new ApiError(401);
  }

  // An authenticated request: on a 401 it refreshes once and retries; a rejected refresh signs the user out.
  // A network failure throws without touching the stored tokens, so being offline never signs anyone out.
  async function request<T = void>(path: string, method = 'GET'): Promise<T> {
    let tokens = await store.get();
    if (!tokens) return signedOut();
    let res = await send(path, method, tokens.accessToken);
    if (res.status === 401) {
      tokens = await refresh(tokens.refreshToken);
      if (!tokens) return signedOut();
      res = await send(path, method, tokens.accessToken);
      if (res.status === 401) return signedOut();
    }
    if (!res.ok) throw new ApiError(res.status);
    return (res.status === 204 || res.headers.get('content-length') === '0' ? undefined : await res.json()) as T;
  }

  // False when the server rejects the credentials (wrong password, unknown or locked account).
  const login = async (identifier: string, password: string) =>
    (await tokensFrom(await send('/api/auth/token', 'POST', undefined, { identifier, password }))) !== null;

  // The server call revokes this user's refresh tokens on every device; the local tokens go even if it fails.
  async function logout() {
    await request('/api/auth/logout', 'POST').catch(() => {});
    await store.set(null);
    onSignedOut();
  }

  return { request, login, logout };
}
