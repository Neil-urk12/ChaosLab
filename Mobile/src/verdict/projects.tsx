import { useRouter } from 'expo-router';
import { Pressable, StyleSheet, View } from 'react-native';

import type { ProjectListRow } from '@web/api';
import { score, scoreLabel } from '@web/format';

import { floods } from '@/constants/theme';
import type { Load } from '@/lib/api';
import { lastScored, scoreTone } from '@/lib/describe';
import { Icon } from '@/lib/screen';
import { useSession, useUser } from '@/lib/session';

import { Button, Page, Say, Section, Txt, useVerdict } from './ui';

// The first screen of this look.
export function Projects({ data, load }: { data?: ProjectListRow[]; load: Load }) {
  const router = useRouter();
  const theme = useVerdict();
  const { server, signOut } = useSession();
  const user = useUser();
  const empty = data?.length === 0;
  const account = (color: string) => (
    <Pressable accessibilityRole="button" accessibilityLabel="Account" onPress={() => router.navigate('/account')} style={styles.account}>
      <Icon name="user" size={24} color={color} />
    </Pressable>
  );

  if (empty)
    return (
      <Page
        tone="none"
        nav="Projects"
        onBack={null}
        inset={false}
        right={account(floods.none[1])}
        load={load}
        head={
          <>
            <Say on="none" size={40}>
              No projects yet.
            </Say>
            <Txt size={18} line={26} on="none">
              Projects you are a member of appear here. Ask an owner to add you in the web app.
            </Txt>
          </>
        }>
        <Section title={`Signed in as ${user?.displayName}`}>
          <Txt size={15} color="dim">
            {server}
          </Txt>
          <Button label="Check again" onPress={load.onRefresh} disabled={load.refreshing} />
          <Button plain label="Sign out" onPress={signOut} />
        </Section>
      </Page>
    );

  return (
    <Page bleed nav="Projects" onBack={null} inset={false} right={account(load.loading && load.error ? floods.none[1] : theme.text)} load={load}>
      {data?.map((project) => {
        const tone = scoreTone(project.latestScore);
        const [background, text] = floods[tone];
        return (
          <Pressable
            key={project.id}
            accessibilityRole="button"
            onPress={() => router.push(`/projects/${project.id}`)}
            style={({ pressed }) => [styles.slab, { backgroundColor: background }, pressed && styles.pressed]}>
            <View style={styles.row}>
              <Txt size={22} line={27} weight={700} on={tone} style={styles.grow}>
                {project.name}
              </Txt>
              <Icon name="next" size={20} color={text} />
            </View>
            <View style={styles.result}>
              <Txt size={88} line={88} weight={800} on={tone} maxFontSizeMultiplier={1.3} style={styles.score}>
                {score(project.latestScore)}
              </Txt>
              <View style={styles.words}>
                <Txt size={20} line={26} weight={700} on={tone}>
                  {project.latestScore == null ? lastScored(null) : scoreLabel(project.latestScore)}
                </Txt>
                {project.latestScore == null ? null : (
                  <Txt size={15} line={21} on={tone}>
                    {lastScored(project.lastRunAt)}
                  </Txt>
                )}
              </View>
            </View>
          </Pressable>
        );
      })}
    </Page>
  );
}

const styles = StyleSheet.create({
  account: { width: 48, height: 48, alignItems: 'center', justifyContent: 'center' },
  slab: { flexGrow: 1, minHeight: 208, justifyContent: 'space-between', gap: 16, paddingHorizontal: 24, paddingTop: 22, paddingBottom: 24 },
  pressed: { opacity: 0.8 },
  row: { flexDirection: 'row', alignItems: 'center', gap: 12 },
  grow: { flex: 1 },
  result: { flexDirection: 'row', flexWrap: 'wrap', alignItems: 'flex-end', gap: 16 },
  score: { letterSpacing: -4 },
  words: { flexGrow: 1, flexShrink: 1, flexBasis: 150, paddingBottom: 12 },
});
