import { DarkTheme, DefaultTheme, Stack, ThemeProvider } from 'expo-router';
import * as SplashScreen from 'expo-splash-screen';
import { StatusBar } from 'expo-status-bar';

import { pulse } from '@/constants/theme';
import { SessionProvider, useSession } from '@/lib/session';
import { SettingsProvider, useSettings } from '@/lib/settings';
import { Notice } from '@/pulse/ui';

// SettingsProvider hides it once the saved look is known.
SplashScreen.preventAutoHideAsync();

export default function RootLayout() {
  return (
    <SettingsProvider>
      <SessionProvider>
        <Navigation />
      </SessionProvider>
    </SettingsProvider>
  );
}

function Navigation() {
  const { scheme } = useSettings();
  const theme = pulse[scheme];
  const base = scheme === 'dark' ? DarkTheme : DefaultTheme;
  return (
    <ThemeProvider
      value={{
        ...base,
        colors: { ...base.colors, background: theme.background, card: theme.panel, text: theme.text, border: theme.line, primary: theme.ink },
      }}>
      {/* For the messages below; every screen sets its own. */}
      <StatusBar style={scheme === 'dark' ? 'light' : 'dark'} />
      <Screens />
    </ThemeProvider>
  );
}

function Screens() {
  const { state, server, retry, signOut, changeServer } = useSession();

  if (state.status === 'loading') return <Notice />;
  if (state.status === 'unreachable')
    return (
      <Notice
        title="Can't reach ChaosLab"
        text={`No answer from ${server}. Check your connection and that the server is running.`}
        actions={[
          ['Try again', retry],
          ['Change server', changeServer],
        ]}
      />
    );
  // Every data endpoint answers 403 until the password is changed, and this viewer cannot change it.
  if (state.status === 'signedIn' && state.user.mustChangePassword)
    return (
      <Notice
        title="Password change required"
        text="Sign in to the ChaosLab web app to set a new password, then sign in here again."
        actions={[['Sign out', signOut]]}
      />
    );

  const signedIn = state.status === 'signedIn';
  // Every screen draws its own header; the native one would cover it. Swiping back still works.
  return (
    <Stack screenOptions={{ headerShown: false }}>
      <Stack.Protected guard={signedIn}>
        <Stack.Screen name="(tabs)" />
        <Stack.Screen name="projects/[id]/index" />
        <Stack.Screen name="projects/[id]/runs/[runId]/index" />
        <Stack.Screen name="projects/[id]/runs/[runId]/scenarios/[executionId]" />
        <Stack.Screen name="projects/[id]/runs/[runId]/findings/[findingId]" />
      </Stack.Protected>
      <Stack.Protected guard={state.status === 'connect'}>
        <Stack.Screen name="connect" />
      </Stack.Protected>
      <Stack.Protected guard={state.status === 'signedOut'}>
        <Stack.Screen name="login" />
      </Stack.Protected>
    </Stack>
  );
}
