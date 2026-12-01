import { DarkTheme, DefaultTheme, Stack, ThemeProvider } from 'expo-router';
import { useColorScheme } from 'react-native';

import { useTheme } from '@/constants/theme';
import { SessionProvider, useSession } from '@/lib/session';
import { Notice } from '@/lib/ui';

export default function RootLayout() {
  const theme = useTheme();
  const base = useColorScheme() === 'dark' ? DarkTheme : DefaultTheme;
  return (
    <ThemeProvider
      value={{
        ...base,
        colors: { ...base.colors, background: theme.background, card: theme.card, text: theme.text, border: theme.border, primary: theme.accent },
      }}>
      <SessionProvider>
        <Screens />
      </SessionProvider>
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
  return (
    <Stack screenOptions={{ headerBackButtonDisplayMode: 'minimal' }}>
      <Stack.Protected guard={signedIn}>
        <Stack.Screen name="index" options={{ title: 'Projects' }} />
        <Stack.Screen name="projects/[id]/index" options={{ title: 'Project' }} />
        <Stack.Screen name="projects/[id]/runs/[runId]/index" options={{ title: 'Run' }} />
        <Stack.Screen name="projects/[id]/runs/[runId]/scenarios/[executionId]" options={{ title: 'Scenario' }} />
        <Stack.Screen name="projects/[id]/runs/[runId]/findings/[findingId]" options={{ title: 'Finding' }} />
      </Stack.Protected>
      <Stack.Protected guard={state.status === 'connect'}>
        <Stack.Screen name="connect" options={{ headerShown: false }} />
      </Stack.Protected>
      <Stack.Protected guard={state.status === 'signedOut'}>
        <Stack.Screen name="login" options={{ headerShown: false }} />
      </Stack.Protected>
    </Stack>
  );
}
