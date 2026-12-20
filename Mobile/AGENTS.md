This is an Expo/React Native mobile application. Prioritize mobile-first patterns, performance, and cross-platform compatibility.

## Expo has changed — do not trust your training data

Expo ships breaking changes every SDK release. APIs you remember are likely renamed, moved, or removed. Before writing any code that touches an Expo, EAS, or React Native API:

1. Read the major version of the `expo` package in `package.json`.
2. Fetch the matching versioned docs: `https://docs.expo.dev/versions/v<major>.0.0/`
3. For anything else, fetch https://docs.expo.dev/llms.txt — an index of all Expo docs with corrections to common LLM misconceptions. Follow its links to the specific page you need; never answer from memory.

## Commands

This project uses pnpm (`pnpm-lock.yaml`).

```bash
pnpm expo install <package>  # ALWAYS use instead of pnpm add — resolves SDK-compatible versions
pnpm start                   # start the dev server
pnpm run lint                # lint
pnpm run check               # typecheck
pnpm test                    # API client tests
pnpm dlx expo-doctor         # diagnose dependency and config issues
pnpm expo install --fix      # fix incompatible package versions
```

Run lint, typecheck, and tests before declaring any task done.

## Navigation & Routing

- Use **Expo Router** for all navigation. Routes live in `src/app/` — every file there is a screen, `_layout.tsx` files define navigators. Keep non-route code (components, hooks, utils) outside `src/app/`.
- Import `Link`, `router`, and `useLocalSearchParams` from `expo-router`.
- Docs: https://docs.expo.dev/router/introduction.md

## Server address

- The app has no built-in server. It opens on the connect screen (`src/app/connect.tsx`) until an address is saved, and the sign-in and "Can't reach ChaosLab" screens offer **Change server**.
- The address is stored in `expo-secure-store` under `chaoslab.serverUrl`, next to the token keys in `src/lib/api.ts`. Don't add a native package for it: Expo Go must keep working.
- `EXPO_PUBLIC_API_URL` only pre-fills the connect screen. Never use it as a server until the user presses **Connect** (or the keyboard's Go key).
- Normalize an address with `normalizeServerUrl` (trimmed, no trailing slashes, `http://` or `https://` with a host, an optional path, and no spaces, query, or fragment) and check it with `probeServer` before saving it.
- `probeServer` takes a 401 from `/api/auth/me` as proof that ChaosLab answers there, and a 5xx or no answer as unreachable. Keep that endpoint answering 401 without a token, or the connect screen rejects every server.
- Switching to another server must drop the saved tokens and cached results (`saveServerUrl`), so one instance's credentials and data never reach another.
- `createClient` in `src/lib/client.ts` reads the base URL on every request and has no React Native imports, so it stays testable with `node --test`.

## Building with EAS

Use EAS to build, sign, and submit the app in the cloud (`eas build`, `eas submit`) and to ship over-the-air updates (`eas update`) — no local Xcode or Android Studio required. Run EAS CLI as `pnpm dlx eas-cli@latest <command>`; substitute that for bare `eas` in docs examples.
Docs: https://docs.expo.dev/eas/index.md

## Rules

- If `ios/` and `android/` directories do not exist, they are generated (Continuous Native Generation). Never create or edit them by hand — configure native behavior in `app.json` and config plugins.
- Expo Go only includes its bundled native modules. After adding a library with native code, the app needs a development build: `pnpm expo run:ios|android` locally, or `eas build --profile development`.
- Prefer recommended Expo modules over third-party libraries, and check your available skills before adding dependencies. Docs: https://docs.expo.dev/versions/latest/index.md
