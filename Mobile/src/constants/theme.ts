import { useColorScheme } from 'react-native';

// The colors of the two looks. Text colors keep at least 4.5:1 on the backgrounds they are used on; `idle` and the
// line colors are for drawings and borders only.
export const pulse = {
  dark: {
    background: '#07090e',
    panel: '#0e121b',
    line: '#1e2433',
    strong: '#2a3142',
    text: '#f1f5f9',
    dim: '#94a3b8',
    accent: '#7b7dfb',
    ink: '#a5a6fd',
    tint: '#1b1d3a',
    selected: '#2a3142',
    onAccent: '#0b0d1a',
    good: '#34d399',
    warn: '#fbbf24',
    bad: '#fb7185',
    idle: '#64748b',
  },
  light: {
    background: '#f3f4f8',
    panel: '#ffffff',
    line: '#d7dbe5',
    strong: '#bcc2cf',
    text: '#121624',
    dim: '#4f586b',
    accent: '#4f50d6',
    ink: '#4546c4',
    tint: '#e7e7fb',
    selected: '#e7e7fb',
    onAccent: '#ffffff',
    good: '#047857',
    warn: '#a15005',
    bad: '#be123c',
    idle: '#7b8496',
  },
} as const;

export const verdict = {
  dark: { background: '#14111f', text: '#f3f0fa', dim: '#aba5c0', line: '#2f2a40', panel: '#211c30', ink: '#b1b2ff' },
  light: { background: '#ffffff', text: '#171327', dim: '#5b5670', line: '#e4e1ec', panel: '#f4f2f8', ink: '#4546c4' },
} as const;

// Verdict's result colors, the same in light and dark: [background, text on it].
export const floods = {
  good: ['#0c6b4f', '#ffffff'],
  warn: ['#ffbe3d', '#2b1c00'],
  bad: ['#b3123f', '#ffffff'],
  none: ['#34359e', '#ffffff'],
} as const;

export type Tone = keyof typeof floods;

// Same slate neutrals and emerald/amber/rose status colors as the web app.
export const Colors = {
  light: {
    text: '#0f172a',
    dim: '#55627a',
    background: '#f4f6f9',
    card: '#ffffff',
    border: '#d5dbe5',
    accent: '#047857',
    good: '#047857',
    warn: '#a65a07',
    bad: '#be123c',
  },
  dark: {
    text: '#e6ebf4',
    dim: '#9aa7bd',
    background: '#0b1220',
    card: '#121b2e',
    border: '#2a3752',
    accent: '#34d399',
    good: '#34d399',
    warn: '#fbbf24',
    bad: '#fb7185',
  },
} as const;

export type Theme = (typeof Colors)['light' | 'dark'];

export const useTheme = (): Theme => Colors[useColorScheme() === 'dark' ? 'dark' : 'light'];
