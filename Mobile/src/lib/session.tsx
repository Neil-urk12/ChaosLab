import { createContext, use, useCallback, useEffect, useState, type ReactNode } from 'react';

import { api, loadServerUrl, onSignedOut, saveServerUrl } from './api';
import { ApiError, normalizeServerUrl, probeServer, signInErrorMessage } from './client';

// GET /api/auth/me
export type Me = { id: string; userName: string; displayName: string; email: string | null; mustChangePassword: boolean; roles: string[] };

// 'connect' shows the connect screen: on first launch, and when the user asks to change the server.
type State = { status: 'loading' | 'connect' | 'signedOut' | 'unreachable' } | { status: 'signedIn'; user: Me };

type Session = {
  state: State;
  // The saved server address, '' before the first connection.
  server: string;
  // Checks that ChaosLab answers at the typed address, then saves it. Resolves to an error message, or null.
  connect(input: string): Promise<string | null>;
  // Resolves to an error message, or null once signed in.
  signIn(identifier: string, password: string): Promise<string | null>;
  signOut(): Promise<void>;
  // Checks the saved session again; also leaves the connect screen without changing the server.
  retry(): void;
  changeServer(): void;
};

const SessionContext = createContext<Session | null>(null);

export const useSession = () => use(SessionContext)!;

// The signed-in user; null while signed out.
export function useUser() {
  const { state } = useSession();
  return state.status === 'signedIn' ? state.user : null;
}

export function SessionProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<State>({ status: 'loading' });
  const [server, setServer] = useState('');

  // Stored tokens are only trusted once the server has answered for them.
  const loadUser = useCallback(
    () =>
      api.request<Me>('/api/auth/me').then(
        (user) => setState({ status: 'signedIn', user }),
        (e) => setState({ status: e instanceof ApiError && e.status === 401 ? 'signedOut' : 'unreachable' }),
      ),
    [],
  );

  useEffect(() => {
    loadServerUrl().then(
      (url) => {
        setServer(url);
        if (url) loadUser();
        else setState({ status: 'connect' });
      },
      () => setState({ status: 'connect' }),
    );
    return onSignedOut(() => setState({ status: 'signedOut' }));
  }, [loadUser]);

  const retry = useCallback(() => {
    setState({ status: 'loading' });
    loadUser();
  }, [loadUser]);

  const connect = useCallback(
    async (input: string) => {
      const url = normalizeServerUrl(input);
      if (!url)
        return input.trim() ? 'Enter a full address starting with http:// or https://, such as http://192.168.1.10:5274.' : 'Enter the address of your ChaosLab server.';
      const probe = await probeServer(url);
      if (probe === 'unreachable') return `No answer from ${url}. Check the address, your connection, and that the server is running.`;
      if (probe === 'notChaosLab') return `${url} answered, but it is not a ChaosLab server. Check the address and port.`;
      try {
        await saveServerUrl(url);
      } catch {
        return 'Could not save the address on this device. Try again.';
      }
      setServer(url);
      // Same server: its saved tokens still sign the user in. Another server: they were dropped, so this lands on login.
      retry();
      return null;
    },
    [retry],
  );

  const signIn = useCallback(
    async (identifier: string, password: string) => {
      try {
        // One message for every rejection: the server does not say whether the account exists or is locked.
        if (!(await api.login(identifier.trim(), password))) return 'Wrong username or password, or the account is temporarily locked.';
      } catch (e) {
        return signInErrorMessage(e);
      }
      await loadUser();
      return null;
    },
    [loadUser],
  );

  const changeServer = useCallback(() => setState({ status: 'connect' }), []);

  return <SessionContext value={{ state, server, connect, signIn, signOut: api.logout, retry, changeServer }}>{children}</SessionContext>;
}
