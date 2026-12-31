import { useIsFocused, useRouter } from 'expo-router';
import { StatusBar } from 'expo-status-bar';
import Svg, { Path, Rect } from 'react-native-svg';

const icons = {
  back: 'M15 5l-7 7 7 7',
  next: 'M9 5l7 7-7 7',
  down: 'M5 9l7 7 7-7',
  user: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4.5 20c1.2-3.4 4-5 7.5-5s6.3 1.6 7.5 5',
  offline: 'M4 4l16 16M5 12.5a10 10 0 0 1 4-2.4M2 9a15 15 0 0 1 4.5-2.8M12 6c3.8 0 7.3 1.2 10 3M8.5 16a5 5 0 0 1 6 0M12 19.5h.01',
};

// Decoration: the text or button around it says what it means.
export function Icon({ name, color, size = 22 }: { name: keyof typeof icons; color: string; size?: number }) {
  return (
    <Svg width={size} height={size} viewBox="0 0 24 24" accessible={false}>
      <Path d={icons[name]} fill="none" stroke={color} strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" />
    </Svg>
  );
}

export function Logo({ size, color }: { size: number; color: string }) {
  return (
    <Svg width={size} height={size} viewBox="0 0 32 32" accessible={false}>
      <Rect width={32} height={32} rx={7} fill="#1b1d3a" />
      <Path d="M5 17h5l3-8 5 14 3-6h6" fill="none" stroke={color} strokeWidth={2.6} strokeLinecap="round" strokeLinejoin="round" />
    </Svg>
  );
}

// The tabs are all mounted at once, so only the screen in front may set the status bar.
export function ScreenStatus({ style }: { style: 'light' | 'dark' }) {
  return useIsFocused() ? <StatusBar style={style} /> : null;
}

// Back, or to the first screen when a link opened this one directly.
export function useBack() {
  const router = useRouter();
  return () => (router.canGoBack() ? router.back() : router.replace('/'));
}
