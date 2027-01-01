import { useFonts } from 'expo-font';
import * as SecureStore from 'expo-secure-store';
import * as SplashScreen from 'expo-splash-screen';
import { createContext, use, useEffect, useState, type ReactNode } from 'react';
import { Appearance as NativeAppearance, Platform, useColorScheme, type TextStyle } from 'react-native';

import { families, fontFiles, type Weight } from '@/constants/fonts';

import { parseAppearance, parseDesign, type Appearance, type Design } from './preferences';

// They belong to the device, not to the account or the server, so signing out and changing server keep them.
const DESIGN = 'chaoslab.design';
const APPEARANCE = 'chaoslab.appearance';

type Settings = {
  design: Design;
  appearance: Appearance;
  // The appearance in effect, with System resolved.
  scheme: 'light' | 'dark';
  setDesign(design: Design): void;
  setAppearance(appearance: Appearance): void;
  // The current look's font at a weight, or the system font when the fonts could not be loaded.
  font(weight: Weight): TextStyle;
};

const SettingsContext = createContext<Settings | null>(null);

export const useSettings = () => use(SettingsContext)!;

const read = (key: string) => SecureStore.getItemAsync(key).catch(() => null);
// A choice that could not be saved still applies until the app closes.
const save = (key: string, value: string) => void SecureStore.setItemAsync(key, value).catch(() => {});

// Renders nothing until the saved look and the fonts are known, and keeps the splash screen up meanwhile, so no screen
// flashes in the wrong look.
export function SettingsProvider({ children }: { children: ReactNode }) {
  const [saved, setSaved] = useState<{ design: Design; appearance: Appearance } | null>(null);
  const [fontsLoaded, fontError] = useFonts(fontFiles);
  const system = useColorScheme();

  useEffect(() => {
    Promise.all([read(DESIGN), read(APPEARANCE)]).then(([design, appearance]) =>
      setSaved({ design: parseDesign(design), appearance: parseAppearance(appearance) }),
    );
  }, []);

  const ready = saved !== null && (fontsLoaded || fontError !== null);
  useEffect(() => {
    if (ready) SplashScreen.hide();
  }, [ready]);

  // Also tells the system, so the keyboard and the tab bar match.
  const appearance = saved?.appearance;
  useEffect(() => {
    if (appearance && Platform.OS !== 'web') NativeAppearance.setColorScheme(appearance === 'system' ? 'auto' : appearance);
  }, [appearance]);

  if (!saved || !ready) return null;

  const scheme = saved.appearance === 'system' ? (system === 'dark' ? 'dark' : 'light') : saved.appearance;
  const settings: Settings = {
    ...saved,
    scheme,
    setDesign(design) {
      setSaved({ ...saved, design });
      save(DESIGN, design);
    },
    setAppearance(next) {
      setSaved({ ...saved, appearance: next });
      save(APPEARANCE, next);
    },
    font: (weight) => (fontsLoaded ? { fontFamily: families[saved.design][weight] } : { fontWeight: weight }),
  };
  return <SettingsContext value={settings}>{children}</SettingsContext>;
}
