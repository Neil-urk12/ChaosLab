import Constants from 'expo-constants';
import type { ReactNode } from 'react';
import { KeyboardAvoidingView, ScrollView, StyleSheet, TextInput, View, type TextInputProps } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import type { ConnectForm, SignInForm } from '@/lib/forms';
import { ScreenStatus } from '@/lib/screen';
import { useSettings } from '@/lib/settings';

import { Button, Line, Txt, usePulse } from './ui';

function FormPage({ title, text, children }: { title: string; text: string; children: ReactNode }) {
  const theme = usePulse();
  const { scheme } = useSettings();
  const insets = useSafeAreaInsets();
  return (
    // On both platforms: an edge-to-edge Android window does not shrink for the keyboard either.
    <KeyboardAvoidingView behavior="padding" style={{ flex: 1, backgroundColor: theme.background }}>
      <ScreenStatus style={scheme === 'dark' ? 'light' : 'dark'} />
      <ScrollView keyboardShouldPersistTaps="handled" contentContainerStyle={[styles.page, { paddingTop: insets.top, paddingBottom: insets.bottom + 24 }]}>
        <Line kind="beat" />
        <View style={styles.form}>
          <Txt size={32} line={38} weight={700} accessibilityRole="header">
            {title}
          </Txt>
          <Txt size={16} line={23} color="dim">
            {text}
          </Txt>
          {children}
        </View>
      </ScrollView>
    </KeyboardAvoidingView>
  );
}

function Input({ label, ...rest }: TextInputProps & { label: string }) {
  const theme = usePulse();
  const { font } = useSettings();
  return (
    <View style={styles.field}>
      <Txt size={13} line={18} weight={600}>
        {label}
      </Txt>
      <TextInput
        accessibilityLabel={label}
        placeholderTextColor={theme.dim}
        autoCapitalize="none"
        autoCorrect={false}
        style={[styles.input, { color: theme.text, borderColor: theme.idle, backgroundColor: theme.panel }, font(400)]}
        {...rest}
      />
    </View>
  );
}

const FormError = ({ error }: { error: string | null }) =>
  error ? (
    <Txt size={14} line={20} color="bad" accessibilityRole="alert">
      {error}
    </Txt>
  ) : null;

export function Connect({ form }: { form: ConnectForm }) {
  return (
    <FormPage title="Welcome to ChaosLab" text="Connect to your ChaosLab server to get started.">
      <Input
        label="Server URL"
        placeholder="http://192.168.1.10:5274"
        keyboardType="url"
        textContentType="URL"
        returnKeyType="go"
        value={form.server}
        onChangeText={form.setServer}
        onSubmitEditing={form.submit}
      />
      <FormError error={form.error} />
      <Button label={form.busy ? 'Connecting…' : 'Connect'} onPress={form.submit} disabled={form.busy} />
      {form.cancel ? <Button plain label="Cancel" onPress={form.cancel} disabled={form.busy} /> : null}
      <Txt size={13} color="dim" style={styles.center}>
        {`v${Constants.expoConfig?.version}`}
      </Txt>
    </FormPage>
  );
}

export function SignIn({ form }: { form: SignInForm }) {
  return (
    <FormPage title="ChaosLab" text="Sign in to view your projects and test results.">
      <Input
        label="Username or email"
        autoComplete="username"
        textContentType="username"
        returnKeyType="next"
        value={form.identifier}
        onChangeText={form.setIdentifier}
      />
      <Input
        label="Password"
        secureTextEntry
        autoComplete="current-password"
        textContentType="password"
        returnKeyType="go"
        value={form.password}
        onChangeText={form.setPassword}
        onSubmitEditing={form.submit}
      />
      <FormError error={form.error} />
      <Button label={form.busy ? 'Signing in…' : 'Sign in'} onPress={form.submit} disabled={form.busy || !form.complete} />
      <View style={styles.server}>
        <Txt size={13} color="dim" style={styles.serverText}>
          {`Server: ${form.server}`}
        </Txt>
        <Button plain label="Change server" onPress={form.changeServer} disabled={form.busy} />
      </View>
    </FormPage>
  );
}

const styles = StyleSheet.create({
  page: { flexGrow: 1, justifyContent: 'center' },
  form: { gap: 16, paddingHorizontal: 24, paddingTop: 24 },
  field: { gap: 6 },
  input: { minHeight: 48, borderWidth: 1, borderRadius: 8, paddingHorizontal: 14, fontSize: 16 },
  center: { textAlign: 'center' },
  server: { flexDirection: 'row', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between' },
  serverText: { flexShrink: 1 },
});
