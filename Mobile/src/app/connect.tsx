import Constants from 'expo-constants';
import { useState } from 'react';
import { KeyboardAvoidingView, Platform, StyleSheet, TextInput, View } from 'react-native';

import { useTheme } from '@/constants/theme';
import { defaultServerUrl } from '@/lib/api';
import { useSession } from '@/lib/session';
import { Button, Txt, inputStyle } from '@/lib/ui';

// The first screen on a new device: where the ChaosLab backend is.
export default function Connect() {
  const theme = useTheme();
  const session = useSession();
  const [server, setServer] = useState(session.server || defaultServerUrl);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit() {
    if (busy) return;
    setBusy(true);
    const problem = await session.connect(server);
    // On success the layout replaces this screen, so there is nothing left to update.
    if (problem) {
      setError(problem);
      setBusy(false);
    }
  }

  return (
    <KeyboardAvoidingView behavior={Platform.OS === 'ios' ? 'padding' : undefined} style={[styles.screen, { backgroundColor: theme.background }]}>
      <View style={styles.body}>
        <View style={styles.welcome}>
          <Txt variant="title" accessibilityRole="header">
            Welcome to ChaosLab
          </Txt>
          <Txt tone="dim" style={styles.center}>
            Connect to your ChaosLab server to get started.
          </Txt>
        </View>
        <TextInput
          accessibilityLabel="Server URL"
          placeholder="http://192.168.1.10:5274"
          placeholderTextColor={theme.dim}
          autoCapitalize="none"
          autoCorrect={false}
          keyboardType="url"
          textContentType="URL"
          returnKeyType="go"
          value={server}
          onChangeText={setServer}
          onSubmitEditing={submit}
          style={inputStyle(theme)}
        />
        {error ? (
          <Txt variant="small" tone="bad" accessibilityRole="alert">
            {error}
          </Txt>
        ) : null}
        <Button label={busy ? 'Connecting…' : 'Connect'} onPress={submit} disabled={busy} />
        {/* Only when changing an existing server: going back keeps it. */}
        {session.server ? <Button plain label="Cancel" onPress={session.retry} disabled={busy} /> : null}
      </View>
      <Txt variant="small" tone="dim" style={[styles.center, styles.version]}>
        v{Constants.expoConfig?.version}
      </Txt>
    </KeyboardAvoidingView>
  );
}

const styles = StyleSheet.create({
  screen: { flex: 1 },
  body: { flex: 1, justifyContent: 'center', padding: 24, gap: 12 },
  welcome: { alignItems: 'center', gap: 6, marginBottom: 24 },
  center: { textAlign: 'center' },
  version: { paddingBottom: 24 },
});
