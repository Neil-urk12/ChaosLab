import type { ReactNode } from 'react';
import { ActivityIndicator, Platform, Pressable, RefreshControl, ScrollView, StyleSheet, Text, View, type TextProps } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import Svg, { Path } from 'react-native-svg';

import type { Weight } from '@/constants/fonts';
import { pulse, type Tone } from '@/constants/theme';
import { refreshNote, type Load } from '@/lib/api';
import { Icon, ScreenStatus, useBack } from '@/lib/screen';
import { useSettings } from '@/lib/settings';

export const usePulse = () => pulse[useSettings().scheme];

// The color of a result in a drawing; text uses Txt's color, which is stronger for "none".
export const toneColor = (theme: ReturnType<typeof usePulse>, tone: Tone) => (tone === 'none' ? theme.idle : theme[tone]);

type Color = Tone | 'text' | 'dim' | 'ink' | 'onAccent';

type TxtProps = TextProps & { size?: number; line?: number; weight?: Weight; color?: Color };

export function Txt({ size = 15, line = Math.round(size * 1.4), weight = 400, color = 'text', style, ...rest }: TxtProps) {
  const theme = usePulse();
  const { font } = useSettings();
  return <Text style={[{ fontSize: size, lineHeight: line, color: color === 'none' ? theme.dim : theme[color] }, font(weight), style]} {...rest} />;
}

// A block of content inside the side margins; the drawings between blocks run edge to edge.
export const Block = ({ children, gap = 8 }: { children: ReactNode; gap?: number }) => <View style={[styles.block, { gap }]}>{children}</View>;

export function Heading({ children, right }: { children: string; right?: string | number }) {
  return (
    <View style={styles.heading}>
      <Txt size={17} line={24} weight={600} accessibilityRole="header" style={styles.shrink}>
        {children}
      </Txt>
      {right === undefined ? null : (
        <Txt size={13} color="dim">
          {right}
        </Txt>
      )}
    </View>
  );
}

// A large score with its label and a note beside it.
export function BigScore({ value, label, tone, note }: { value: string; label: string; tone: Tone; note?: string | null }) {
  return (
    <View style={styles.big}>
      <Txt size={56} line={60} weight={700} maxFontSizeMultiplier={1.5} style={styles.bigValue}>
        {value}
      </Txt>
      <View style={styles.bigText}>
        <Txt size={17} line={22} weight={600} color={tone}>
          {label}
        </Txt>
        {note ? (
          <Txt size={13} line={18} color="dim">
            {note}
          </Txt>
        ) : null}
      </View>
    </View>
  );
}

// A row of a list. The dot only repeats what the words say. `note` is free text, cut to two lines.
export function Item({ tone, title, note, sub, value, onPress, last }: { tone: Tone; title: string; note?: string | null; sub: string; value?: string; onPress?: () => void; last?: boolean }) {
  const theme = usePulse();
  const style = [styles.item, !last && { borderBottomWidth: 1, borderColor: theme.line }];
  const content = (
    <>
      <View style={[styles.dot, { backgroundColor: toneColor(theme, tone) }]} />
      <View style={styles.itemText}>
        <Txt line={20} weight={500}>
          {title}
        </Txt>
        {note ? (
          <Txt size={13} line={18} color="dim" numberOfLines={2}>
            {note}
          </Txt>
        ) : null}
        <Txt size={13} line={18} color="dim">
          {sub}
        </Txt>
      </View>
      {value === undefined ? null : (
        <Txt size={20} line={24} weight={700} color={tone}>
          {value}
        </Txt>
      )}
      {value === undefined && onPress ? <Icon name="next" size={18} color={theme.idle} /> : null}
    </>
  );
  if (!onPress)
    return (
      <View accessible style={style}>
        {content}
      </View>
    );
  return (
    <Pressable accessibilityRole="button" onPress={onPress} style={({ pressed }) => [style, pressed && styles.pressed]}>
      {content}
    </Pressable>
  );
}

export function Fields({ rows }: { rows: [string, string][] }) {
  const theme = usePulse();
  return (
    <View>
      {rows.map(([label, value], index) => (
        <View key={index} accessible style={[styles.field, { borderColor: theme.line }]}>
          <Txt size={14} line={20} color="dim">
            {label}
          </Txt>
          <Txt size={14} line={20} style={styles.fieldValue}>
            {value}
          </Txt>
        </View>
      ))}
    </View>
  );
}

// `plain` is a button without a background, for secondary actions.
export function Button({ label, onPress, disabled, plain }: { label: string; onPress: () => void; disabled?: boolean; plain?: boolean }) {
  const theme = usePulse();
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityState={{ disabled }}
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => [styles.button, !plain && { backgroundColor: theme.accent }, (pressed || disabled) && styles.pressed]}>
      <Txt size={16} weight={600} color={plain ? 'ink' : 'onAccent'} style={styles.center}>
        {label}
      </Txt>
    </Pressable>
  );
}

export function LinkRow({ label, onPress }: { label: string; onPress: () => void }) {
  const theme = usePulse();
  return (
    <Pressable accessibilityRole="button" onPress={onPress} style={({ pressed }) => [styles.link, { borderColor: theme.line }, pressed && styles.pressed]}>
      <Txt weight={600} color="ink" style={styles.grow}>
        {label}
      </Txt>
      <Icon name="next" size={18} color={theme.ink} />
    </Pressable>
  );
}

// `role` is "tab" for the parts of a screen and "radio" for a setting.
export function Segments<T extends string>(props: {
  role: 'tab' | 'radio';
  label: string;
  options: readonly (readonly [T, string])[];
  value: T;
  onChange: (value: T) => void;
}) {
  const theme = usePulse();
  return (
    <View
      accessibilityRole={props.role === 'tab' ? 'tablist' : 'radiogroup'}
      accessibilityLabel={props.label}
      style={[styles.segments, { backgroundColor: theme.panel, borderColor: theme.line }]}>
      {props.options.map(([value, label]) => {
        const selected = value === props.value;
        return (
          <Pressable
            key={value}
            accessibilityRole={props.role}
            accessibilityState={props.role === 'tab' ? { selected } : { selected, checked: selected }}
            onPress={() => props.onChange(value)}
            style={[styles.segment, selected && { backgroundColor: theme.selected }]}>
            {/* Larger text would not fit "Scenarios" in a third of a 320 pt screen. */}
            <Txt size={14} line={20} weight={600} color={selected ? 'text' : 'dim'} maxFontSizeMultiplier={1.2} numberOfLines={1} style={styles.center}>
              {label}
            </Txt>
          </Pressable>
        );
      })}
    </View>
  );
}

// The still line of the empty, loading and error screens. `broken` is a line that stops halfway.
export function Line({ kind }: { kind: 'flat' | 'dotted' | 'beat' | 'broken' }) {
  const theme = usePulse();
  const still = kind === 'flat' || kind === 'dotted';
  const paths = {
    flat: 'M0 90H390',
    dotted: 'M0 90H390',
    beat: 'M0 90H120l26-66 44 116 26-50H390',
    broken: 'M0 80H110l22-54 26 92M172 80h0.1M195 80h0.1M232 80H390',
  };
  return (
    <Svg width="100%" height={150} viewBox="0 0 390 150" preserveAspectRatio="xMidYMid slice" accessible={false}>
      <Path
        d={paths[kind]}
        fill="none"
        stroke={kind === 'beat' ? theme.accent : kind === 'broken' ? theme.idle : theme.strong}
        strokeWidth={still ? 3 : 5}
        strokeDasharray={kind === 'dotted' ? [2, 10] : undefined}
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </Svg>
  );
}

export function EmptyState({ title, text }: { title: string; text: string }) {
  return (
    <View style={styles.empty}>
      <Line kind="dotted" />
      <Block>
        <Txt size={24} line={30} weight={700} accessibilityRole="header">
          {title}
        </Txt>
        <Txt size={16} line={24} color="dim">
          {text}
        </Txt>
      </Block>
    </View>
  );
}

function Skeleton() {
  const { line } = usePulse();
  const bar = (width: number | `${number}%`, height: number) => <View style={{ width, height, borderRadius: 4, backgroundColor: line }} />;
  return (
    <View accessible accessibilityRole="progressbar" accessibilityLabel="Loading" style={styles.content}>
      <View style={[styles.block, styles.big]}>
        {bar(80, 52)}
        <View style={{ gap: 8 }}>
          {bar(60, 18)}
          {bar(130, 14)}
        </View>
      </View>
      <Line kind="flat" />
      <Block gap={18}>
        {bar(150, 18)}
        {(['46%', '58%', '40%', '52%', '64%', '44%'] as const).map((width) => (
          <View key={width} style={{ gap: 8 }}>
            {bar(width, 14)}
            {bar('100%', 6)}
          </View>
        ))}
      </Block>
    </View>
  );
}

function RefreshFailed({ error }: { error: string }) {
  const theme = usePulse();
  return (
    <View accessible accessibilityRole="alert" style={[styles.banner, { backgroundColor: theme.panel, borderColor: theme.strong }]}>
      <Icon name="offline" size={20} color={theme.warn} />
      <View style={styles.itemText}>
        <Txt size={14} weight={600}>
          {"Couldn't refresh"}
        </Txt>
        <Txt size={13} line={18} color="dim">
          {refreshNote(error)}
        </Txt>
      </View>
    </View>
  );
}

type PageProps = {
  title: string;
  sub?: string;
  right?: ReactNode;
  // A screen of a tab: a large title, no back button, and the tab bar takes care of the bottom inset.
  tab?: boolean;
  load?: Load;
  children: ReactNode;
};

// A screen: its header, then the content with pull-to-refresh. Shows placeholders until the first data arrives, and
// the error instead when there is nothing to show.
export function Page({ title, sub, right, tab, load, children }: PageProps) {
  const theme = usePulse();
  const { scheme } = useSettings();
  const insets = useSafeAreaInsets();
  const back = useBack();
  return (
    <View collapsable={false} style={[styles.screen, { backgroundColor: theme.background }]}>
      <ScreenStatus style={scheme === 'dark' ? 'light' : 'dark'} />
      <View style={[styles.header, tab && styles.tabHeader, { paddingTop: insets.top + 8 }]}>
        {tab ? null : (
          <Pressable accessibilityRole="button" accessibilityLabel="Back" onPress={back} style={styles.back}>
            <Icon name="back" size={24} color={theme.ink} />
          </Pressable>
        )}
        <View style={styles.itemText}>
          <Txt size={tab ? 28 : 17} line={tab ? 34 : 24} weight={tab ? 700 : 600} accessibilityRole="header">
            {title}
          </Txt>
          {sub ? (
            <Txt size={13} line={18} color="dim">
              {sub}
            </Txt>
          ) : null}
        </View>
        {right}
      </View>
      <ScrollView
        // iOS keeps the content clear of the tab bar and the home indicator; Android does so only for the tab bar.
        contentInsetAdjustmentBehavior="automatic"
        contentContainerStyle={{ paddingBottom: Platform.OS === 'android' && !tab ? insets.bottom : 0 }}
        refreshControl={
          load ? (
            <RefreshControl refreshing={load.refreshing} onRefresh={load.onRefresh} tintColor={theme.dim} colors={[theme.accent]} progressBackgroundColor={theme.panel} />
          ) : undefined
        }>
        {!load?.loading ? (
          <View style={styles.content}>
            {load?.error ? <RefreshFailed error={load.error} /> : null}
            {children}
          </View>
        ) : load.error ? (
          <View style={styles.empty}>
            <Line kind="broken" />
            <Block gap={16}>
              <Txt size={24} line={30} weight={700} accessibilityRole="header">
                {"Couldn't load this"}
              </Txt>
              <Txt size={16} line={24} color="dim" accessibilityRole="alert">
                {load.error}
              </Txt>
              <Button label="Try again" onPress={load.onRefresh} disabled={load.refreshing} />
            </Block>
          </View>
        ) : (
          <Skeleton />
        )}
      </ScrollView>
    </View>
  );
}

// A full-screen message, used before the navigator exists; without a title it is the loading screen.
export function Notice({ title, text, actions = [] }: { title?: string; text?: string; actions?: [string, () => void][] }) {
  const theme = usePulse();
  if (!title)
    return (
      <View accessible accessibilityRole="progressbar" accessibilityLabel="Loading" style={[styles.screen, styles.middle, { backgroundColor: theme.background }]}>
        <ActivityIndicator color={theme.dim} />
      </View>
    );
  return (
    <ScrollView style={{ backgroundColor: theme.background }} contentContainerStyle={[styles.middle, styles.notice]}>
      <Line kind="broken" />
      <View style={styles.noticeText}>
        <Txt size={28} line={34} weight={700} accessibilityRole="header">
          {title}
        </Txt>
        <Txt size={16} line={24} color="dim" style={styles.noticeBody}>
          {text}
        </Txt>
        {actions.map(([label, onPress], index) => (
          <Button key={label} label={label} onPress={onPress} plain={index > 0} />
        ))}
      </View>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  screen: { flex: 1 },
  middle: { justifyContent: 'center' },
  center: { textAlign: 'center' },
  grow: { flex: 1 },
  shrink: { flexShrink: 1 },
  pressed: { opacity: 0.6 },
  header: { flexDirection: 'row', alignItems: 'center', gap: 4, paddingLeft: 8, paddingRight: 20, paddingBottom: 8 },
  tabHeader: { paddingLeft: 20 },
  // 44pt minimum touch target, like every control here.
  back: { width: 44, minHeight: 48, alignItems: 'center', justifyContent: 'center' },
  content: { gap: 24, paddingTop: 12, paddingBottom: 28 },
  block: { paddingHorizontal: 20 },
  heading: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', gap: 12 },
  big: { flexDirection: 'row', alignItems: 'center', flexWrap: 'wrap', gap: 14 },
  bigValue: { letterSpacing: -2, fontVariant: ['tabular-nums'] },
  bigText: { flexShrink: 1, flexGrow: 1, flexBasis: 160 },
  item: { flexDirection: 'row', alignItems: 'center', gap: 12, minHeight: 48, paddingVertical: 12 },
  itemText: { flex: 1, gap: 2 },
  dot: { width: 10, height: 10, borderRadius: 5, alignSelf: 'flex-start', marginTop: 5 },
  field: { flexDirection: 'row', flexWrap: 'wrap', justifyContent: 'space-between', columnGap: 16, paddingVertical: 12, borderBottomWidth: 1 },
  fieldValue: { flexShrink: 1 },
  button: { minHeight: 50, borderRadius: 8, paddingHorizontal: 16, paddingVertical: 8, alignItems: 'center', justifyContent: 'center' },
  link: { flexDirection: 'row', alignItems: 'center', gap: 12, minHeight: 48, borderTopWidth: 1 },
  segments: { flexDirection: 'row', padding: 4, borderRadius: 9, borderWidth: 1 },
  segment: { flex: 1, minHeight: 44, borderRadius: 6, alignItems: 'center', justifyContent: 'center', paddingHorizontal: 4, paddingVertical: 8 },
  empty: { gap: 24, paddingVertical: 12 },
  banner: { flexDirection: 'row', alignItems: 'center', gap: 12, marginHorizontal: 20, paddingHorizontal: 14, paddingVertical: 12, borderRadius: 8, borderWidth: 1 },
  notice: { flexGrow: 1, paddingVertical: 40 },
  noticeText: { gap: 10, paddingHorizontal: 24, paddingTop: 16 },
  noticeBody: { marginBottom: 8 },
});
