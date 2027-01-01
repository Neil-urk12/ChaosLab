import Constants from 'expo-constants';
import type { ReactNode } from 'react';
import { KeyboardAvoidingView, ScrollView, StyleSheet, TextInput, View, type TextInputProps } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { floods } from '@/constants/theme';
import type { ConnectForm, SignInForm } from '@/lib/forms';
import { Logo, ScreenStatus } from '@/lib/screen';
import { useSettings } from '@/lib/settings';

import { Button, Say, Txt, useVerdict } from './ui';

function FormPage({ title, children }: { title: string; children: ReactNode }) {
  const theme = useVerdict();
  const insets = useSafeAreaInsets();
  return (
    // On both platforms: an edge-to-edge Android window does not shrink for the keyboard either.
    <KeyboardAvoidingView behavior="padding" style={{ flex: 1, backgroundColor: theme.background }}>
      <ScreenStatus style="light" />
      {/* Keeps the color behind the status bar while the form scrolls. */}
      <View style={{ height: insets.top, backgroundColor: floods.none[0] }} />
      <ScrollView keyboardShouldPersistTaps="handled" bounces={false} contentContainerStyle={{ paddingBottom: insets.bottom + 24 }}>
        <View style={[styles.top, { backgroundColor: floods.none[0] }]}>
          <Logo size={52} color="#b1b2ff" />
          <Say on="none" size={38}>
            {title}
          </Say>
        </View>
        <View style={styles.form}>{children}</View>
      </ScrollView>
    </KeyboardAvoidingView>
  );
}

function Input({ label, ...rest }: TextInputProps & { label: string }) {
  const theme = useVerdict();
  const { font } = useSettings();
  return (
    <View style={styles.field}>
      <Txt size={15} line={20} weight={600}>
        {label}
      </Txt>
      <TextInput
        accessibilityLabel={label}
        placeholderTextColor={theme.dim}
        autoCapitalize="none"
        autoCorrect={false}
        style={[styles.input, { color: theme.text, borderColor: theme.text }, font(400)]}
        {...rest}
      />
    </View>
  );
}

// Inverted like the banner of a failed refresh: the red of the results is a background, not a text color.
function FormError({ error }: { error: string | null }) {
  const theme = useVerdict();
  return error ? (
    <View accessible accessibilityRole="alert" style={[styles.error, { backgroundColor: theme.text }]}>
      <Txt size={15} line={22} weight={500} color="background">
        {error}
      </Txt>
    </View>
  ) : null;
}

export function Connect({ form }: { form: ConnectForm }) {
  return (
    <FormPage title="Welcome to ChaosLab.">
      <Txt>Connect to your ChaosLab server to get started.</Txt>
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
      <Txt size={14} color="dim" style={styles.center}>
        {`v${Constants.expoConfig?.version}`}
      </Txt>
    </FormPage>
  );
}

export function SignIn({ form }: { form: SignInForm }) {
  return (
    <FormPage title="What breaks when things go wrong?">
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
      <Button plain label="Change server" onPress={form.changeServer} disabled={form.busy} />
      <Txt size={14} color="dim" style={styles.center}>
        {form.server}
      </Txt>
    </FormPage>
  );
}

const styles = StyleSheet.create({
  top: { gap: 24, paddingHorizontal: 24, paddingTop: 48, paddingBottom: 36 },
  form: { gap: 16, paddingHorizontal: 24, paddingTop: 28 },
  field: { gap: 6 },
  input: { minHeight: 52, borderWidth: 2, borderRadius: 6, paddingHorizontal: 14, fontSize: 16 },
  error: { borderRadius: 6, paddingHorizontal: 14, paddingVertical: 12 },
  center: { textAlign: 'center' },
});
