import { useState } from 'react';

import { defaultServerUrl } from './api';
import { useSession } from './session';

// Runs a submit once at a time and keeps its error message. On success the layout replaces the screen, so there is
// nothing left to update.
function useSubmit(send: () => Promise<string | null>) {
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit() {
    if (busy) return;
    setBusy(true);
    const problem = await send();
    if (problem) {
      setError(problem);
      setBusy(false);
    }
  }
  return { error, busy, submit };
}

export function useConnectForm() {
  const session = useSession();
  const [server, setServer] = useState(session.server || defaultServerUrl);
  return {
    server,
    setServer,
    ...useSubmit(() => session.connect(server)),
    // Only when changing an existing server: going back keeps it.
    cancel: session.server ? session.retry : null,
  };
}

export function useSignInForm() {
  const session = useSession();
  const [identifier, setIdentifier] = useState('');
  const [password, setPassword] = useState('');
  const complete = Boolean(identifier.trim() && password);
  const { submit, ...state } = useSubmit(() => session.signIn(identifier, password));
  return {
    server: session.server,
    identifier,
    setIdentifier,
    password,
    setPassword,
    complete,
    submit: () => void (complete && submit()),
    changeServer: session.changeServer,
    ...state,
  };
}

export type ConnectForm = ReturnType<typeof useConnectForm>;
export type SignInForm = ReturnType<typeof useSignInForm>;
