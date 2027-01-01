// The two device preferences on the Account screen. No React Native imports, so it runs under `node --test`.

export const designs = [
  ['pulse', 'Pulse'],
  ['verdict', 'Verdict'],
] as const;
export const appearances = [
  ['system', 'System'],
  ['light', 'Light'],
  ['dark', 'Dark'],
] as const;

export type Design = (typeof designs)[number][0];
export type Appearance = (typeof appearances)[number][0];

// The first option is the default: a missing, unknown or unreadable saved value falls back to it.
const pick = <T extends string>(options: readonly (readonly [T, string])[], saved: string | null | undefined): T =>
  options.find(([value]) => value === saved)?.[0] ?? options[0][0];

export const parseDesign = (saved: string | null | undefined): Design => pick(designs, saved);
export const parseAppearance = (saved: string | null | undefined): Appearance => pick(appearances, saved);
