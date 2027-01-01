import * as SecureStore from 'expo-secure-store';
import { useCallback, useEffect, useRef, useState } from 'react';

import { ApiError, createClient, normalizeServerUrl, type Tokens } from './client';

// Two keys, not one JSON value: some iOS versions reject keychain values over 2048 bytes.
const ACCESS = 'chaoslab.accessToken';
const REFRESH = 'chaoslab.refreshToken';
const SERVER = 'chaoslab.serverUrl';

const cache = new Map<string, unknown>();
const signedOutListeners = new Set<() => void>();

let serverUrl = '';

// Only pre-fills the connect screen, so a dev build needs no typing; it is never used until it is saved.
export const defaultServerUrl = normalizeServerUrl(process.env.EXPO_PUBLIC_API_URL ?? '') ?? '';

// The saved server address, or '' before the first connection.
export async function loadServerUrl() {
  serverUrl = (await SecureStore.getItemAsync(SERVER)) ?? '';
  return serverUrl;
}

// Takes a normalized address. Switching servers drops the tokens and cached results, so one instance's
// credentials and data never reach another.
export async function saveServerUrl(url: string) {
  if (url !== serverUrl) {
    cache.clear();
    await Promise.all([SecureStore.deleteItemAsync(ACCESS), SecureStore.deleteItemAsync(REFRESH)]);
  }
  await SecureStore.setItemAsync(SERVER, url);
  serverUrl = url;
}

export const onSignedOut = (listener: () => void) => {
  signedOutListeners.add(listener);
  return () => void signedOutListeners.delete(listener);
};

export const api = createClient(
  () => serverUrl,
  {
    async get(): Promise<Tokens | null> {
      const [accessToken, refreshToken] = await Promise.all([SecureStore.getItemAsync(ACCESS), SecureStore.getItemAsync(REFRESH)]);
      return accessToken && refreshToken ? { accessToken, refreshToken } : null;
    },
    async set(tokens) {
      if (tokens) await Promise.all([SecureStore.setItemAsync(ACCESS, tokens.accessToken), SecureStore.setItemAsync(REFRESH, tokens.refreshToken)]);
      else await Promise.all([SecureStore.deleteItemAsync(ACCESS), SecureStore.deleteItemAsync(REFRESH)]);
    },
  },
  () => {
    // The next user must not see the previous user's cached results.
    cache.clear();
    signedOutListeners.forEach((listener) => listener());
  },
);

const LOAD_FAILED = 'Could not load. Pull down to try again.';

// What an error above older content says, in place of the message for a first load that failed.
export const refreshNote = (error: string) =>
  error === LOAD_FAILED ? 'Showing what loaded earlier. Pull down to try again.' : `${error} Showing what loaded earlier.`;

// What a screen needs to know about its load. `loading` means there is nothing to show yet, so with an error the first
// load failed; an error without it stands above older content.
export type Load = { loading: boolean; error: string | null; refreshing: boolean; onRefresh: () => void };

// Loads a GET resource. Cached data shows at once while a fresh copy loads, so going back to a screen or opening
// a detail of an already loaded run needs no spinner. `whenMissing` stands in for a 404 answer.
export function useLoad<T>(path: string, whenMissing?: T) {
  const [data, setData] = useState<T | undefined>(() => cache.get(path) as T | undefined);
  const [error, setError] = useState<string | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  // A pull to refresh can overlap the first load. An answer older than the last good one is dropped, so a slow
  // request that fails late can't put an error above newer content, nor an old result replace it.
  const started = useRef(0);
  const lastGood = useRef(0);

  const load = useCallback(
    () => {
      const request = ++started.current;
      const show = (value: T) => {
        lastGood.current = request;
        cache.set(path, value);
        setData(value);
        setError(null);
      };
      return api.request<T>(path).then(
        (value) => {
          if (request > lastGood.current) show(value);
        },
        (e) => {
          if (request < lastGood.current) return;
          const status = e instanceof ApiError ? e.status : 0;
          // A 404 with a stand-in is a good answer: it is cached and clears an error left by an earlier failed load.
          if (status === 404 && whenMissing !== undefined) show(whenMissing);
          else if (status === 401) return; // Signed out; the layout swaps to the login screen.
          else setError(status === 404 ? 'This no longer exists, or you no longer have access to it.' : LOAD_FAILED);
        },
      );
    },
    // whenMissing is a constant per call site; listing it would reload on every render when it is a literal.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [path],
  );

  useEffect(() => {
    load();
  }, [load]);

  const refresh = useCallback(async () => {
    setRefreshing(true);
    await load();
    setRefreshing(false);
  }, [load]);

  const state: Load = { loading: data === undefined, error, refreshing, onRefresh: refresh };
  return { data, load: state };
}
