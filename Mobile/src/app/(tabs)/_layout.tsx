import { NativeTabs } from 'expo-router/native-tabs';

import { pulse } from '@/constants/theme';
import { useSettings } from '@/lib/settings';

export default function TabsLayout() {
  const { design, scheme } = useSettings();
  const theme = pulse[scheme];
  return (
    // Verdict has no tab bar. Hiding the bar keeps the tabs mounted; hiding a tab would reset them.
    <NativeTabs
      hidden={design === 'verdict'}
      disableHiddenAnimation
      backBehavior="initialRoute"
      disableTransparentOnScrollEdge
      backgroundColor={theme.panel}
      indicatorColor={theme.tint}
      tintColor={theme.ink}
      iconColor={{ default: theme.dim, selected: theme.ink }}
      labelStyle={{ default: { color: theme.dim }, selected: { color: theme.ink } }}>
      <NativeTabs.Trigger name="index">
        <NativeTabs.Trigger.Label>Overview</NativeTabs.Trigger.Label>
        <NativeTabs.Trigger.Icon sf="waveform.path.ecg" md="timeline" />
      </NativeTabs.Trigger>
      <NativeTabs.Trigger name="projects">
        <NativeTabs.Trigger.Label>Projects</NativeTabs.Trigger.Label>
        <NativeTabs.Trigger.Icon sf="square.stack.3d.up" md="layers" />
      </NativeTabs.Trigger>
      <NativeTabs.Trigger name="account">
        <NativeTabs.Trigger.Label>Account</NativeTabs.Trigger.Label>
        <NativeTabs.Trigger.Icon sf="person" md="person" />
      </NativeTabs.Trigger>
    </NativeTabs>
  );
}
