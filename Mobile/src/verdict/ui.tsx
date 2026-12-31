import { StatusBar } from 'expo-status-bar';
import { useState, type ReactNode } from 'react';
import { ActivityIndicator, Platform, Pressable, RefreshControl, ScrollView, StyleSheet, Text, View, type TextProps } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { score } from '@web/format';

import type { Weight } from '@/constants/fonts';
import { floods, verdict, type Tone } from '@/constants/theme';
import { refreshNote, type Load } from '@/lib/api';
import { scoreTone } from '@/lib/describe';
import { Icon, ScreenStatus, useBack } from '@/lib/screen';
import { useSettings } from '@/lib/settings';

export const useVerdict = () => verdict[useSettings().scheme];

// `on` is the result color behind the text.
type TxtProps = TextProps & { size?: number; line?: number; weight?: Weight; color?: 'text' | 'dim' | 'ink' | 'background'; on?: Tone };

export function Txt({ size = 16, line = Math.round(size * 1.45), weight = 400, color = 'text', on, style, ...rest }: TxtProps) {
  const theme = useVerdict();
  const { font } = useSettings();
  return <Text style={[{ fontSize: size, lineHeight: line, color: on ? floods[on][1] : theme[color] }, font(weight), style]} {...rest} />;
}

// The sentence at the top of a screen.
export const Say = ({ children, on, size = 32 }: { children: string; on: Tone; size?: number }) => (
  <Txt size={size} line={Math.round(size * 1.14)} weight={700} on={on} accessibilityRole="header" style={styles.say}>
    {children}
  </Txt>
);

export function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <View style={styles.section}>
      <Txt size={20} line={26} weight={700} accessibilityRole="header">
        {title}
      </Txt>
      {children}
    </View>
  );
}

export function Square({ value, size = 44 }: { value: number | null; size?: number }) {
  const tone = scoreTone(value);
  return (
    <View style={[styles.square, { minWidth: size, minHeight: size, backgroundColor: floods[tone][0] }]}>
      <Txt size={19} line={24} weight={700} on={tone}>
        {score(value)}
      </Txt>
    </View>
  );
}

// A row that opens another screen, with something on its left such as a score.
export function LinkRow({ left, title, sub, onPress }: { left?: ReactNode; title: string; sub?: string; onPress: () => void }) {
  const theme = useVerdict();
  return (
    <Pressable accessibilityRole="button" onPress={onPress} style={({ pressed }) => [styles.link, { borderColor: theme.line }, pressed && styles.pressed]}>
      {left}
      <View style={styles.linkText}>
        <Txt line={22} weight={600}>
          {title}
        </Txt>
        {sub ? (
          <Txt size={14} line={20} color="dim">
            {sub}
          </Txt>
        ) : null}
      </View>
      <Icon name="next" size={18} color={theme.dim} />
    </Pressable>
  );
}

// A long list that opens in place, for what the screen's own sections leave out.
export function More({ label, children }: { label: string; children: ReactNode }) {
  const theme = useVerdict();
  const [open, setOpen] = useState(false);
  return (
    <View>
      <Pressable
        accessibilityRole="button"
        accessibilityState={{ expanded: open }}
        onPress={() => setOpen(!open)}
        style={({ pressed }) => [styles.more, { borderColor: theme.line }, pressed && styles.pressed]}>
        <Txt size={17} weight={600} color="ink" style={styles.grow}>
          {label}
        </Txt>
        <Icon name={open ? 'down' : 'next'} size={20} color={theme.ink} />
      </Pressable>
      {open ? children : null}
    </View>
  );
}

// `plain` is a button without a background, for secondary actions.
export function Button({ label, onPress, disabled, plain }: { label: string; onPress: () => void; disabled?: boolean; plain?: boolean }) {
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityState={{ disabled }}
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => [styles.button, !plain && { backgroundColor: floods.none[0] }, (pressed || disabled) && styles.pressed]}>
      <Txt size={17} weight={700} color="ink" on={plain ? undefined : 'none'} style={styles.center}>
        {label}
      </Txt>
    </Pressable>
  );
}

function Skeleton() {
  const { line, panel } = useVerdict();
  const bar = (width: number | `${number}%`, height: number) => <View style={{ width, height, borderRadius: 4, backgroundColor: line }} />;
  return (
    <View accessible accessibilityRole="progressbar" accessibilityLabel="Loading">
      <View style={[styles.flood, { backgroundColor: panel }]}>
        {bar(150, 92)}
        {bar('92%', 26)}
        {bar('70%', 26)}
      </View>
      <View style={[styles.body, styles.skeleton]}>
        {bar(130, 22)}
        {[0, 1, 2, 3].map((row) => (
          <View key={row} style={styles.skeletonRow}>
            {bar(190, 16)}
            {bar(40, 40)}
          </View>
        ))}
      </View>
    </View>
  );
}

type PageProps = {
  // The result that colors the top of the screen; without one the top is plain.
  tone?: Tone;
  nav: string;
  // What stands in the color, under the navigation row.
  head?: ReactNode;
  // null on the first screen, which has nothing to go back to.
  onBack?: (() => void) | null;
  right?: ReactNode;
  load?: Load;
  children?: ReactNode;
  // The children fill the screen without margins.
  bleed?: boolean;
  // False where something below the page keeps clear of the bottom edge: the tab navigator, or the pager's buttons.
  inset?: boolean;
  // False for a page beside the one in view, which must not set the status bar.
  front?: boolean;
};

// A screen: its navigation row, then the content with pull-to-refresh. Shows placeholders until the first data
// arrives, and the error instead when there is nothing to show.
export function Page({ tone, nav, head, onBack, right, load, children, bleed, inset = true, front = true }: PageProps) {
  const theme = useVerdict();
  const { scheme } = useSettings();
  const insets = useSafeAreaInsets();
  const goBack = useBack();
  const back = onBack === undefined ? goBack : onBack;

  const failed = load?.loading && load.error;
  const shown = failed ? 'none' : load?.loading ? undefined : tone;
  const [background, text] = shown ? floods[shown] : [load?.loading ? theme.panel : theme.background, theme.text];
  // Dark icons on the yellow, light ones on the other colors.
  const status = shown ? (shown === 'warn' ? 'dark' : 'light') : scheme === 'dark' ? 'light' : 'dark';
  const flood = (content: ReactNode) => (
    <View style={[styles.flood, { backgroundColor: background }]}>
      {/* Keeps the color when the list is pulled down past its top. */}
      <View style={[styles.above, { backgroundColor: background }]} />
      {content}
    </View>
  );

  return (
    <View collapsable={false} style={[styles.screen, { backgroundColor: theme.background }]}>
      {front ? <ScreenStatus style={status} /> : null}
      <View style={[styles.nav, { backgroundColor: background, paddingTop: insets.top + 4 }]}>
        {back ? (
          <Pressable accessibilityRole="button" accessibilityLabel="Back" onPress={back} style={styles.back}>
            <Icon name="back" size={24} color={text} />
          </Pressable>
        ) : null}
        {/* On a plain page the row holds the title itself. */}
        <Txt
          size={tone ? 15 : 28}
          line={tone ? 21 : 34}
          weight={tone ? 600 : 800}
          on={shown}
          accessibilityRole={tone ? undefined : 'header'}
          style={[styles.grow, !back && styles.navStart]}>
          {nav}
        </Txt>
        {right}
      </View>
      <ScrollView
        // iOS keeps the content clear of the home indicator; Android does so only inside the tab navigator.
        contentInsetAdjustmentBehavior="automatic"
        contentContainerStyle={[bleed && styles.fill, { paddingBottom: Platform.OS === 'android' && inset ? insets.bottom : 0 }]}
        refreshControl={
          load ? (
            // On iOS the zIndex keeps the spinner in front of the color above the content.
            <RefreshControl refreshing={load.refreshing} onRefresh={load.onRefresh} tintColor={text} colors={[floods.none[0]]} style={styles.spinner} />
          ) : undefined
        }>
        {failed ? (
          <>
            {flood(<Say on="none">{"Couldn't load this."}</Say>)}
            <View style={styles.body}>
              <Txt accessibilityRole="alert">{failed}</Txt>
              <Button label="Try again" onPress={load.onRefresh} disabled={load.refreshing} />
            </View>
          </>
        ) : load?.loading ? (
          <Skeleton />
        ) : (
          <>
            {head ? flood(head) : null}
            {load?.error ? (
              <View accessible accessibilityRole="alert" style={[styles.banner, { backgroundColor: theme.text }]}>
                <Txt size={15} line={22} weight={500} color="background">
                  {`Couldn't refresh. ${refreshNote(load.error)}`}
                </Txt>
              </View>
            ) : null}
            {bleed ? children : <View style={styles.body}>{children}</View>}
          </>
        )}
      </ScrollView>
    </View>
  );
}

// A full-screen message, used before the navigator exists; without a title it is the loading screen.
export function Notice({ title, text, actions = [] }: { title?: string; text?: string; actions?: [string, () => void][] }) {
  const theme = useVerdict();
  if (!title)
    return (
      <View accessible accessibilityRole="progressbar" accessibilityLabel="Loading" style={[styles.screen, styles.middle, { backgroundColor: theme.background }]}>
        <ActivityIndicator color={theme.dim} />
      </View>
    );
  return (
    <ScrollView style={{ backgroundColor: theme.background }}>
      <StatusBar style="light" />
      <View style={[styles.notice, { backgroundColor: floods.none[0] }]}>
        <Say on="none" size={44}>
          {`${title}.`}
        </Say>
      </View>
      <View style={[styles.body, styles.noticeBody]}>
        <Txt size={17}>{text}</Txt>
        {actions.map(([label, onPress], index) => (
          <Button key={label} label={label} onPress={onPress} plain={index > 0} />
        ))}
      </View>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  screen: { flex: 1 },
  fill: { flexGrow: 1 },
  middle: { justifyContent: 'center' },
  center: { textAlign: 'center' },
  grow: { flex: 1 },
  pressed: { opacity: 0.6 },
  say: { letterSpacing: -0.6 },
  section: { gap: 6 },
  square: { borderRadius: 6, padding: 4, alignItems: 'center', justifyContent: 'center' },
  link: { flexDirection: 'row', alignItems: 'center', gap: 14, minHeight: 64, paddingVertical: 10, borderBottomWidth: 1 },
  linkText: { flex: 1, gap: 2 },
  more: { flexDirection: 'row', alignItems: 'center', gap: 12, minHeight: 52, borderTopWidth: 1 },
  button: { minHeight: 54, borderRadius: 6, paddingHorizontal: 16, paddingVertical: 8, alignItems: 'center', justifyContent: 'center' },
  nav: { flexDirection: 'row', alignItems: 'center', minHeight: 48, paddingLeft: 12, paddingRight: 16 },
  navStart: { paddingLeft: 12, paddingVertical: 8 },
  // 44pt minimum touch target, like every control here.
  back: { width: 44, minHeight: 48, alignItems: 'center', justifyContent: 'center' },
  flood: { gap: 14, paddingHorizontal: 24, paddingTop: 4, paddingBottom: 28 },
  above: { position: 'absolute', left: 0, right: 0, top: -1000, height: 1000 },
  spinner: { zIndex: 1 },
  banner: { paddingHorizontal: 24, paddingVertical: 14 },
  body: { gap: 30, paddingHorizontal: 24, paddingTop: 28, paddingBottom: 40 },
  skeleton: { gap: 20 },
  skeletonRow: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between' },
  notice: { paddingHorizontal: 24, paddingTop: 200, paddingBottom: 40 },
  noticeBody: { gap: 14 },
});
