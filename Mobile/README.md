# ChaosLab mobile viewer

A read-only viewer for ChaosLab results, built with Expo (React Native, TypeScript). It signs in with the
backend's bearer-token endpoints and only reads: an overview of all projects, a project's overview, and a run's score,
findings, scenario results, and failure timelines. Targets, specifications, scenarios, and runs are managed in the web app.

## Run it

```sh
pnpm install
pnpm start                   # scan the QR code with Expo Go, or press a for an Android emulator
```

The first screen asks where the backend is. Enter its address, such as `http://192.168.1.10:5274`, and press
**Connect**. The app checks that ChaosLab answers there, saves the address on the device, and moves on to sign-in.
To change it later, choose **Change server** on the sign-in screen or on the "Can't reach ChaosLab" screen.
Connecting to another server signs you out of the old one.

To skip the typing in local development, `cp .env.example .env.local` and set `EXPO_PUBLIC_API_URL`. It only
pre-fills the connect screen; builds work without it.

The phone has to reach the backend. `dotnet run` listens on localhost only, so for a real phone start the
backend on every interface instead:

```sh
cd ../Backend && dotnet run --urls http://0.0.0.0:5274
```

Standalone Android builds block plain HTTP. Put the instance behind HTTPS before building one.

## Looks

The Account screen has two settings, kept on the device:

- **Design**: Pulse (the default), with tabs and drawings, or Verdict, with one colored answer per screen and no tabs.
- **Appearance**: System, Light, or Dark. Both designs have both.

## Check it

```sh
pnpm test        # API client, saved settings, and the logic behind the drawings and sentences
pnpm run check   # typecheck
pnpm run lint
```

## Layout

- `src/app/` holds the routes (Expo Router): connect, login, the overview, projects, and account tabs, project, run,
  and scenario and finding detail. A route loads its data once and passes it to the chosen look.
- `src/pulse/` and `src/verdict/` hold the two looks: their building blocks (`ui.tsx`) and one file per screen.
- `src/constants/` holds the colors and fonts of both.
- `src/lib/settings.tsx` loads, applies, and saves the two settings.
- `src/lib/results.ts`, `pulse.ts`, and `verdict.ts` hold the wording, the geometry of the drawings, and the rules
  behind Verdict's sentences. They import nothing from React Native, so `node --test` covers them.
- `src/lib/client.ts` is the HTTP client. It refreshes the access token once on a 401 and retries.
- `src/lib/api.ts` binds the client to the device's secure storage and provides `useLoad`;
  `src/lib/run.ts` builds a run and its findings on it.
- `@web/*` imports come from `../Frontend/src/lib`. The response types and the label, format, and scoring
  helpers are shared with the web app, not copied.
