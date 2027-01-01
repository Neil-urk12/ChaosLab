import { useRouter } from 'expo-router';
import { Pressable, StyleSheet, View } from 'react-native';

import { floods } from '@/constants/theme';
import { appearances, designs } from '@/lib/preferences';
import { useSession, useUser } from '@/lib/session';
import { useSettings } from '@/lib/settings';

import { Button, Page, Section, Txt, useVerdict } from './ui';

export function Account() {
  const router = useRouter();
  const { server, signOut } = useSession();
  const user = useUser();
  const { design, setDesign, appearance, setAppearance } = useSettings();
  return (
    // Account is a tab, and this look hides the tab bar, so the way back is to the first tab.
    <Page nav="Account" inset={false} onBack={() => router.navigate('/')}>
      <Section title={`Signed in as ${user?.displayName}`}>
        <Txt size={15} line={22} color="dim">
          {[user?.userName, user?.email].filter(Boolean).join(', ')}
        </Txt>
        <Txt size={15} line={22} color="dim">
          {server}
        </Txt>
      </Section>
      <Section title="Design">
        <Choices label="Design" options={designs} value={design} onChange={setDesign} />
      </Section>
      <Section title="Appearance">
        <Choices label="Appearance" options={appearances} value={appearance} onChange={setAppearance} />
        <Txt size={14} line={21} color="dim">
          System follows the phone. Both settings are kept on this device.
        </Txt>
      </Section>
      <Button plain label="Sign out" onPress={signOut} />
    </Page>
  );
}

function Choices<T extends string>({ label, options, value, onChange }: { label: string; options: readonly (readonly [T, string])[]; value: T; onChange: (value: T) => void }) {
  const theme = useVerdict();
  return (
    <View accessibilityRole="radiogroup" accessibilityLabel={label}>
      {options.map(([option, name]) => {
        const selected = option === value;
        return (
          <Pressable
            key={option}
            accessibilityRole="radio"
            accessibilityState={{ selected, checked: selected }}
            onPress={() => onChange(option)}
            style={({ pressed }) => [styles.option, { borderColor: theme.line }, selected && { backgroundColor: floods.none[0] }, pressed && styles.pressed]}>
            <Txt size={17} line={24} weight={selected ? 700 : 400} on={selected ? 'none' : undefined} style={styles.grow}>
              {name}
            </Txt>
            {selected ? (
              <Txt size={14} line={20} weight={600} on="none">
                Selected
              </Txt>
            ) : null}
          </Pressable>
        );
      })}
    </View>
  );
}

const styles = StyleSheet.create({
  option: { flexDirection: 'row', alignItems: 'center', gap: 12, minHeight: 54, paddingHorizontal: 16, borderRadius: 6, borderBottomWidth: 1 },
  pressed: { opacity: 0.6 },
  grow: { flex: 1 },
});
