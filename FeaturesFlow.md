# ChaosLab App Flow: Community / Self-Hosted Version

**Status:** updated 27 November 2026 to match PROJECT.md. Each process is tagged **[Done]** (implemented in the repository), **[Partial]**, or **[Planned]**. Items marked **[Open]** or **[Proposed]** are not decided yet; see PROJECT.md section 25.

Conventions used below:

- **Outcomes** are Pass, Degraded, Fail, Inconclusive, and Not Applicable, with severity Info, Low, Medium, High, Critical.
- **Execution is direct-first.** The runner sends requests to the target API. A supporting proxy or dependency simulator is used only when a fault cannot be produced from the request path alone.
- **Three kinds of failure** are always kept apart: the target API failed (a legitimate result), the ChaosLab runner failed (infrastructure error, never counted against the target), or the target was unreachable before the experiment (skipped with a reason, excluded from scoring).

---

## 1. End-to-end flows

### 1.1 Web flow (primary client)

Assumes the instance is already installed (see 2.0).

**First-run setup and sign-in**

1. Start the app and backend.
2. If the instance is uninitialized, the backend prints a one-hour setup link to the terminal. Open it (it points to `/install`, with the token in the URL fragment).
3. Enter name, username, email, and password to create the first SuperAdmin. The backend creates the account and role in one transaction and signs the user in.
4. On later visits, or if the instance is already initialized, show the login page. There are no default credentials and no public registration.
5. Authenticate with a username or email. The backend sets a secure session cookie.
6. If the account has a pending password change (for example an account an administrator created), redirect to the password-change page before anything else.

**Projects and setup**

7. Show the dashboard with the user's projects, recent runs, and calls to action.
8. Create a project (name, description). The creator becomes Owner.
9. Add project members and assign roles (Owner, Editor, Viewer).
10. Set the target API base URL and validate connectivity.
11. Import an OpenAPI specification (paste, upload, or URL).
12. Parse and validate the spec. Display discovered endpoints, methods, parameters, schemas, and security requirements.
13. Configure the target environment label (development, test, staging, mirror) and the target API credentials.
14. Optionally configure dependency simulation for faults that need it. **[Proposed]**
15. Validate connectivity and authentication against the target.
16. Include or exclude endpoints and mark operations that must not be tested.
17. Generate applicable scenarios and review them.
18. Optionally attach developer invariants to scenarios.

**Running a test**

19. Create a test run: choose endpoints, scenarios, and options, including concurrency (default one at a time, up to five).
20. Confirm warnings for state-changing operations and duplicate-request scenarios.
21. Start the run. Baseline requests run first where needed.
22. Execute scenarios, inject the configured failures, and observe the target.
23. Record requests, responses, timing, failures, and recovery information.
24. Evaluate behavior and produce findings (outcome, severity, category, evidence).
25. Calculate category scores and the overall Resilience Score.
26. Display results: score, evidence coverage, outcome counts, endpoint and scenario findings, failure timeline, recommendations.
27. Save the completed run and its results.
28. Optionally export a PDF report.
29. Return to the project dashboard.

**After a run**

30. The user can run another test, change API configuration, update the OpenAPI spec, review run history, manage members, or open reports.
31. Log out. The session is revoked and the user returns to the login page.

### 1.2 Mobile flow (read-only viewer, v1)

The mobile app is a **viewer only**. It cannot configure targets, import specifications, or start tests. It is an Expo (React Native) app in `Mobile/`. Test-completion push notifications are not part of the v1 decision.

1. Start the mobile app and check for an authenticated session.
2. If none exists, show the login page and sign in with the backend's bearer-token endpoint. Store tokens securely on the device and refresh them as needed.
3. Show the mobile overview (average score, failed findings, recent runs) and the list of accessible projects. The Verdict design opens on the list.
4. Select a project to see its overview: project info, API configuration summary, latest Resilience Score, and recent test runs.
5. Select a test run to see status, Resilience Score, evidence coverage, scenario results, findings, failure timeline, detected resilience behavior, and recommendations.
6. Select a scenario or finding for details.
7. View available reports.
8. Choose the design (Pulse or Verdict) and the appearance (System, Light, or Dark) on the Account screen. Both stay on the device.
9. Log out from the Account screen. Tokens are revoked and the user returns to the login page.

---

## 2. Process details

### 2.0 Installation [Done]

Decided (PROJECT.md 26, 21 November 2026). Built: the AGPL-3.0 `LICENSE`; the public site in `Website/`, with the landing page and the five docs pages, where the install block and the Installation, First-run setup, Configuration and Upgrading pages put the image steps first and the from-source steps after them, and its GitHub Pages workflow (`.github/workflows/website.yml`), which deploys to https://neil-urk12.github.io/ChaosLab/; startup migrations (`Database__MigrateOnStartup`); and the image build (`make build`), which holds the built frontend and serves it on port 8080; the release workflow (`.github/workflows/release.yml`), which publishes the image to GHCR for amd64 and arm64 on a version tag; and `compose.yaml`, with the documented `.env` commands in its header. `v0.1.0` was released on 26 November 2026. The install script is served at `/install.sh` from `Website/src/lib/install.sh`, pinned to the site's `release`, and tested against stand-in `docker` and `curl` commands (`install.test.sh`, run by the website workflow); it also stops when the `chaoslab_postgres-data` volume exists but the folder has no `.env`, because compose names the volume after the project, so a second folder would share the first install's database. The landing page's "What you get" section shows two screenshots of a finished run against a demo API on a local staging target (`Website/static/screenshots/`). Build order: the `LICENSE` file, then the public site, then the release image, then the install script. The site launches before the image exists.

**Install paths**

- **Release image** (primary): one image holding the backend and the built frontend, published to GHCR for amd64 and arm64. A version tag (`v0.1.0`) publishes that version and moves `latest`. A `compose.yaml` at the repository root runs it with PostgreSQL under `docker compose` or `podman compose`.
- **From source**: clone the repository and run `make up` (`backend-pod.yaml`).

**Image installation**

1. Create `.env` with a generated `CREDENTIALS_KEY` (base64, 32 bytes) and `POSTGRES_PASSWORD`, by one documented command (a PowerShell variant for Windows) or by the install script. No secret is hardcoded.
2. Start the stack. The backend applies pending migrations at startup (`Database__MigrateOnStartup=true` in `compose.yaml` and the dev pod; off for the local backend).
3. The backend serves the frontend as a single-page app on one origin (port 8080); every path outside `/api` falls back to `index.html`. The setup link's base URL defaults to `http://localhost:8080`.
4. Read the setup link from the backend's logs and continue with first-run setup (2.1).
5. Upgrading: pull the new image and restart; migrations apply on start.

**Install script** (`install.sh`, served from the public site)

1. Check for `docker` or `podman`, a compose plugin, and `openssl`; stop with a clear message if one is missing.
2. Create a `chaoslab/` folder and download `compose.yaml` from the script's own release tag.
3. Write `.env` only if none exists. An existing one is kept, because a new key or password would orphan the database and every stored credential.
4. Run `compose up -d`, wait for the setup link in the backend's logs, and print it.
5. No `sudo`, no telemetry. The site shows "read the script" and "install by hand" next to the command.

**Public site** (`Website/`, SvelteKit with `adapter-static`, deployed to GitHub Pages under `/ChaosLab`)

- Published only once the `LICENSE` (AGPL-3.0) is committed. No managed service is mentioned.
- Landing page, top to bottom: hero with the install block; the non-production warning directly under it; the pipeline (Import → Discover → Generate → Execute → Observe → Evaluate → Report); the chaos primitives; screenshots of a run's results and report; footer with license, GitHub, and docs links.
- The install block shows the image steps: download the release's `compose.yaml`, create `.env`, start the stack and follow the logs for the setup link. The Installation page adds a PowerShell variant and keeps the from-source steps. The install script's one command replaced the block on the landing page; the Installation page shows the script itself and keeps the manual steps. (Before `v0.1.0`, the block showed the from-source steps.)
- Docs pages: Installation, First-run setup, Configuration, Upgrading, Safe use (non-production targets only, authorization confirmation).
- Screenshots come from a run against a non-production target the team owns, checked for hostnames, emails, and credentials. The demo API in `examples/demo-api/` gives a target anyone can reproduce them from.
- The same build can also be deployed to Cloudflare Workers as static assets (`Website/wrangler.jsonc`): run `pnpm run build` without `BASE_PATH`, then `pnpm exec wrangler deploy`, from `Website/`. It is a second copy only. GitHub Pages stays the official site and the install script's address until the project has its own domain (PROJECT.md 26, 2 December 2026).

### 2.1 First-run setup [Done]

1. Start the backend against an uninitialized database.
2. The backend creates a random 64-character token held only in memory, valid for one hour, and prints a link ending in `/install#token=...`. The base URL comes from `BootstrapSetup:PublicUrl`, which must be an absolute HTTP(S) URL.
3. The `/install` page reads the token from the URL fragment, validates its format, and replaces the history entry so Back does not return to the secret link.
4. The user enters name, username, email, and password.
5. `POST /api/auth/setup` compares the token in constant time. A missing, invalid, or expired token returns 403.
6. The backend takes a PostgreSQL advisory lock, then creates the SuperAdmin role and account in one transaction. A second simultaneous request cannot also initialize the instance.
7. The new administrator is signed in immediately and is not forced to change the password just chosen.
8. After setup the endpoint returns 409. The `SuperAdmin` role is the permanent setup marker, so deleting or disabling the administrator never reopens first-run setup.
9. Restarting an uninitialized backend issues a new link and invalidates the old one. Initialized instances print no setup link. Terminal output and container logs that contain setup links must stay restricted.

### 2.2 Login [Done]

1. Show the login page.
2. The user enters a username or email and a password. An email shared by two accounts is rejected.
3. The backend validates credentials and counts failures toward lockout.
4. On success the backend sets an HttpOnly, Secure, SameSite=Lax cookie (web).
5. If `MustChangePassword` is set, redirect to the password-change page. Until the password is replaced, only `me`, `change-password`, and `logout` are reachable.
6. Otherwise open the dashboard.

### 2.3 Required password change [Done]

1. The user opens the password-change page (reached after login for accounts with a pending change).
2. Enter current password, new password, and confirmation.
3. The backend validates through Identity and updates the account.
4. The pending-change flag is cleared and the user continues to the dashboard.

A signed-in user can also change their own password at any time on the Account page (`/account`), opened from their name in the sidebar or their initials in the top bar. It asks for the same three values. They stay signed in there, and their other browsers and the mobile app are signed out. It is the only way to change the SuperAdmin's password.

### 2.4 Logout [Done]

1. The user selects Log out.
2. The client calls the logout endpoint.
3. Web: the cookie session ends. Mobile with a bearer token: the security stamp rotates, which revokes the user's access and refresh tokens on every device.
4. Local session and user-specific application state are cleared.
5. Redirect to the login page.

### 2.5 Dashboard [Done]

1. After sign-in, retrieve the projects the user belongs to (active memberships only).
2. Retrieve recent runs, score trend, current failed findings, and project summaries.
3. Display the dashboard: project count, endpoint count, recent run counts, average score with comparison to the previous period, score trend, recent runs, recent projects.
4. Calls to action, not finalized: create project, open project, configure API, import OpenAPI spec, start test run, view recent runs, view reports.
5. The selected action redirects to the matching process.

### 2.6 Project creation [Done]

1. The user selects Create Project.
2. Enter name (required, at most 200 characters) and optional description.
3. Validate. On failure, show validation errors.
4. Create the project and add the creator as Owner.
5. Show next steps: add members, configure the target API, or import an OpenAPI spec.

### 2.7 Project list and project detail [Done]

1. Retrieve the projects where the caller has an active membership, newest first.
2. Display the list. Selecting a project shows its detail: latest score, recent runs, API summary.

### 2.8 Project member management [Done]

Built as the project's Team tab. Only Owners add, remove, or change the role of members, and a project always keeps at least one Owner.

1. The user opens Project Members and sees current members and roles.
2. To add: choose a user and a role (Owner, Editor, Viewer). Validate, check the user is not already a member, create the membership, refresh the list.
3. Removing and re-adding a user changes the same membership record.
4. To remove: select a member, confirm, check the requester's permission, mark the membership removed, refresh the list.
5. The permission matrix (what each role may do) is **[Open]**.

### 2.9 API target configuration [Done]

1. Open the project and select API configuration.
2. Enter the base URL, environment label, and TLS verification setting. Validate the URL format.
3. Test reachability. If unreachable, show the failure and let the user edit the URL.
4. If reachable, show success and save the configuration.
5. Optional global headers and reusable test values can be saved here.
6. Production targets are not supported. The user must confirm that they own or are authorized to test the target.
7. Optionally enter a dependency URL: a service the target calls. Once saved, the page shows the simulator URL to put in the target's own configuration in its place (2.16).
8. Optionally enter a reset request, a method and a path on the target such as `POST /test/reset`, that puts its test data back. It must stay on the target host. Global headers scoped to that operation are sent with it (2.16).

### 2.10 OpenAPI specification import [Done]

1. Open API spec configuration.
2. Choose an import method: paste JSON or YAML, upload a file, or enter the URL of an OpenAPI document.
3. The backend receives the input and detects JSON or YAML.
4. Parse, verify the version is supported (OpenAPI 3.x; Swagger-compatible where convertible), and validate the structure.
5. On failure, return validation errors and let the user correct and re-import.
6. On success, extract metadata, servers, paths, methods, parameters, request and response schemas, status codes, and security schemes. Also warn when a required body is a file or another format ChaosLab can't send. Warn (without blocking the import) about each included endpoint whose required parameter or request body has no example and no saved test value, since its scenarios can't run until one is entered (2.11). Warn too when an unquoted YAML value for a text field lost characters, such as `0917`, which is read as 917.
7. Save the specification and its parsed endpoint information.
8. Display the discovered endpoints for review, then continue to authentication configuration.

### 2.11 Endpoint discovery and selection [Done]

1. Read each path and each supported HTTP operation.
2. Extract request requirements, parameters, request bodies, and expected response schemas and status codes.
3. Create or update endpoint records linked to the project and spec.
4. Display discovered endpoints.
5. Let the user include or exclude endpoints from testing, and flag operations that must never be tested, one at a time or for every endpoint the search and the testing and HTTP method filters match (all or nothing).
6. Show which included endpoints can't run yet, and let owners and editors save **test values** for them: path, query and required header parameters, and a JSON or form request body (PROJECT.md 26). An optional query parameter is marked as optional and sent only when a value is saved for it; left empty, it causes no warning. A form's fields are written as a JSON object and sent as a form; files and other formats can't be sent. Viewers see them read-only. **Draft from schema** fills the body editor from the body's schema for the user to review; nothing is sent until it is saved. Runs send a saved value first, then the spec's example, `const`, default, first `examples` item or enum value, as text where the schema only allows text. A body without one is built from its schema when the spec has such a value for every required property. An optional body is sent when a value is saved or the spec has values for it, and left out otherwise, without a warning. A required `Idempotency-Key` header, or one whose name ends in it such as `X-Idempotency-Key`, needs no value, because the runner sends its own key. Test values aren't credentials and are stored in plain text; authentication belongs in the environment's credentials (2.12).

### 2.12 Target API authentication configuration [Done]

1. Read the security schemes declared in the specification.
2. If none is required, continue to validation.
3. Otherwise show the required scheme and let the user choose the type: Bearer token, API key, or Basic authentication.
4. The user supplies test credentials. They cannot be derived from the specification.
5. Store them encrypted, apart from non-secret configuration. They are never shown in reports or logs.
6. Send a validation request to the target. On failure, show the error and let the user update credentials. On success, mark the configuration validated.
7. Optionally, for Authentication Expiry, add to a stored credential an expired token or key (not for Basic) and the credential of an account without access to its operations. They are stored encrypted like the credential, shown by their last 4 characters, not validated, and dropped when the credential's type changes or the target moves to another host.

### 2.13 Chaos scenario generation [Done]

1. The user selects Generate Scenarios after import and configuration.
2. Analyze each endpoint (method, request body, response types, status codes, security, idempotency expectations).
3. Decide which of the nine chaos primitives apply. Do not generate scenarios that do not apply.
4. Generate duplicate-request scenarios for suitable state-changing operations. These are behavioral scenarios, not a tenth primitive.
5. Assign default parameters, record why each scenario was generated, and save them.
6. Let the user enable or disable scenarios and adjust supported parameters.
7. The design target is 100+ applicable scenarios for sufficiently large APIs; small APIs are never padded.
8. Continue to invariants and test-run configuration.

### 2.14 Developer invariants [Done]

Built: invariants are saved on a scenario, snapshotted per execution, and checked by the evaluator (2.18). A read-back is a GET sent right after the scenario's requests; its path may use `{{request.body.<field>}}` templates filled from the request body that was sent. An invariant with a read-back is checked on the read-back's response, any other on every faulted request. The exception is Timeout / Drop: the runner ends the faulted request itself, so an invariant without a read-back has no response to check and is reported as not evaluated. The record count is the length of a top-level JSON array, or of the only array in a top-level object. An invariant that cannot be checked (no response, body not JSON, field missing) is reported as not evaluated and does not change the outcome.

1. On a scenario, the user chooses Add invariant.
2. Pick an assertion type and fill in its parameters: status code in a set, field equals a value, field not below a value, record count after duplicate requests at most N, maximum duration, or required header present. These six are final for V1 (PROJECT.md 26, 2 December 2026).
3. Optionally define a read-back request used to verify resulting state.
4. Save the invariant on the scenario. Each execution keeps a snapshot of it.

### 2.15 Test run configuration [Done]

Built (`Backend/Features/TestRuns/GetPreflight.cs`, `CreateRun.cs`, the New Run page): the preflight checks reachability and the stored credential and lists what blocks a run, and names the included scenarios the runner will skip for a gap in the settings (no credential, no forbidden credential, no dependency URL), and the included endpoints whose request it can't build (a required value is missing, or the body can't be sent), whose scenarios will fail; the page turns both into a warning that the run won't be scored when one is selected; the page selects endpoints and scenarios (enabled defaults, per fault group, or per scenario), sets concurrency (1 to 5) and runner retries, and requires confirmation for state-changing and duplicate-request scenarios; the run stores its scoring version and configuration snapshot and is Queued.

1. The user selects Create Test Run.
2. Retrieve the project, API configuration, endpoints, and scenarios.
3. Verify connectivity and the authentication configuration. If the target is unreachable, stop here; nothing runs.
4. Display the configuration.
5. Select endpoints and scenarios.
6. Set options, including concurrency: one experiment at a time by default, up to five if the user opts in.
7. Warn about state-changing methods and duplicate-request scenarios and require confirmation. Excluded operations are skipped.
8. Validate the configuration. If invalid, show the errors.
9. Create the run with the scoring version and configuration snapshot, set status to Queued, and continue to execution.

### 2.16 Resilience test execution [Done]

Built: direct-request faults (Latency, Timeout / Drop, Duplicate Request) and baselines; a recovery request after each Timeout / Drop fault; the invariants' read-back requests; the fault injector (`Backend/Features/TestRuns/FaultInjector.cs`), which runs in process in the runner's request path; the dependency simulator (`Backend/Features/TestRuns/DependencySimulator.cs`), a backend route in the target's outbound path, used by Dependency failure and, when their `path` setting says so, by 5xx Storm, 429 Throttle, Malformed JSON and Empty Response; the run's concurrency; and runner retries. Latency, Timeout / Drop and Slow Drip are applied in the runner's path only, as PROJECT.md 10.2 places them.

**Concurrency** is one scenario at a time by default. With more, each endpoint is a lane whose scenarios run one after another in sequence order, and up to that many lanes run side by side, so scenarios on one endpoint never count each other's records. Scenarios in the dependency path wait until every lane is done and then run one at a time, because the armed simulator applies its fault to every call through the environment's route. Side by side, the target carries more load, so timings can read slower than they would alone.

**State-changing scenarios** (POST, PUT, PATCH and DELETE operations) come last in the run's order, DELETE after the other writes, and run one at a time after every lane is done, whatever the concurrency. With a **reset request** on the target (2.9), the runner sends it before the run and before each step of those scenarios: the baseline, the fault, and each recovery request. The copies of a Duplicate Request, the retries of a 5xx Storm and the requests of a Dependency failure burst are one step, so they meet the same data and a reset can't reach a circuit breaker mid-outage, and read-back requests are never preceded by a reset, so they see what the fault left behind. A reset that does not answer 2xx before the run fails the run with nothing else sent; before the baseline or the fault, it fails that scenario. After the fault the target may be what broke it, so the recovery request is sent anyway and carries the failure as `resetFailed`, and the evaluator judges it as usual. The reset should restore data only: one that also restarts the target's resilience state, such as a breaker's failure count, changes what recovery shows. Resets are not stored as observations. The run keeps the reset request in its configuration snapshot.

**Runner retries** apply only to runner failures: an error inside the runner while it executes a scenario. The scenario is tried again after one second, up to the run's limit (0 to 3), unless the run was cancelled. A target failure, an unreachable target, and a request the spec can't fill in are never retried. Requests a failed try already sent stay on record: every observation carries `runnerAttempt`, and a retry numbers its requests after the stored ones. The evaluator judges the last try only.

The injector calls the target for real and changes what the runner receives. Each observation keeps the target's own status and body next to the injected ones (outcome `ModifiedResponse`):

- **5xx Storm**: `count` attempts in a row, each answered with the configured status at the configured probability, all sharing one idempotency key, then a request that gets through.
- **429 Throttle**: one request answered with 429 and `Retry-After`, a wait of that long (capped at the request timeout), then a normal request.
- **Malformed JSON** and **Empty Response**: one request whose body reaches the runner corrupted (truncated, invalid syntax, or wrong types) or empty.
- **Slow Drip**: one request whose body is read a few bytes per interval, then a normal request. The target only faces a slow reader when the body is larger than the socket buffers.
- **Authentication Expiry**: a request-side fault. The stored credential is left out (`missing`), replaced with an invalid one (`invalid`), replaced with the credential's stored expired token (`expired`; without one an invalid one stands in, since ChaosLab can't make an expired one), or replaced with the stored credential of an account without access (`forbidden`; skipped with a reason without one). A request with the valid credential follows. An operation with no stored credential is skipped with a reason. The observation's `sent` says what was actually sent (PROJECT.md section 26, expired and forbidden credentials).

In the runner's path, 5xx Storm, 429 Throttle, Malformed JSON, and Empty Response change only the runner's view (PROJECT.md 10.2); they show that the fault is reproduced, not how the target behaves. Their `path` setting (`runner`, the default, or `dependency`; owners and editors change it as **Injected in** on the scenario) moves them into the target's dependency path instead, through the simulator described below. The runner then sends one faulted request as usual and a recovery request after it, and the simulator applies the fault to the target's calls during the faulted request:

- **5xx Storm**: the first `count` calls are answered with the configured status, each at the configured probability; later calls reach the dependency.
- **429 Throttle**: the first call is answered with 429 and `Retry-After`; later calls reach the dependency, whenever they come.
- **Malformed JSON** and **Empty Response**: every call reaches the dependency, and its answer comes back corrupted or empty, with its status kept. The simulator asks the dependency for an uncompressed answer (`Accept-Encoding: identity`) so it can change it. An answer that can carry no body (204, 205, 304, or an answer to HEAD) and one compressed anyway are passed on unchanged.

Every call is logged on arrival as for Dependency failure, each marked `injected` when the fault changed what the target got. A call still running when the faulted request ends counts toward the log but is not marked.

**Dependency failure** uses the simulator instead. The target's dependency URL is pointed at `/api/simulator/{token}` on the ChaosLab backend, which forwards every call to the environment's dependency URL. The token is random, shown only to owners and editors, and replaced when the dependency URL changes, when an owner or editor is removed or made a viewer, when the SuperAdmin disables or deletes an owner's or editor's account, or when an owner or editor chooses **Replace token** in Settings because it leaked. For the faulted request the runner arms the simulator, which then cuts the target's calls and logs them on the observation as `dependencyCalls`: `total`, and `calls` with the first 100 (time, method, path cut to 256 characters); a recovery request follows once it is disarmed. A Dependency failure with `requests` above 1 (1 to 20; generated scenarios have 5, stored ones without it have 1) sends that many faulted requests one after another, each with its own call log, to look for a circuit breaker; when one of them was answered without a dependency call and the baseline did not fail, the recovery request is repeated every 5 seconds, for up to 60 seconds, until the target answers normally (without a baseline, with any status below 500), so the breaker has closed before the next scenario. `unresolvable` closes the connection at once; `unreachable` stays silent until the target hangs up or the fault is disarmed. Neither is a real DNS failure or a refused connection: the target sees a closed connection. The scenario is skipped with a reason when the environment has no dependency URL, or when the target made no call through the simulator during the faulted request. Both apply to every scenario in the dependency path.

1. The user clicks Execute Tests. Set status to Running.
2. For each endpoint and scenario combination: build the request, apply credentials, and send baseline requests when needed: three for a read, and for a write three when the target has a reset request and one otherwise.
3. Apply the configured failure. Most faults are applied through direct requests or the injector in the request path. Dependency faults use the simulator in the target's outbound path.
4. Observe the target's behavior and capture request, response, status, timing, errors, timeout information, repeated attempts, and recovery behavior.
5. Store the scenario execution result with a snapshot of its configuration, including the endpoint's test values when the run was created, so later edits don't change what a past run sent.
6. Classify any problem as a target failure, a runner failure, or an unreachable target (skipped with a reason). Runner failures may be retried a limited number of times automatically.
7. When no scenarios remain, set the run status to Completed, PartiallyCompleted, or Failed.
8. Continue to evaluation.

### 2.17 Cancelling a run [Done]

1. The user selects Cancel on a queued or running test.
2. The runner stops starting new scenarios and lets in-flight requests finish or time out. It marks the scenario executions that never started as Skipped.
3. Set the run status to Cancelled and keep the evidence collected so far.
4. Partial runs are not scored as complete. **[Open]**: how a cancelled run is shown in history.

### 2.18 Resilience pattern evaluation [Done]

Built (`Backend/Features/TestRuns/Evaluator.cs`): the runner evaluates each completed scenario into its findings, linked to the run, endpoint, and scenario execution, with evidence (expected, observed, per-request facts, interpretation, invariant results). Each finding stores its own scoring category. A Dependency failure yields up to four findings, a 5xx Storm in the dependency path up to two; every other fault yields one. The scenario's outcome is its worst finding, and a judged finding outranks an Inconclusive or Not Applicable one. Skipped and runner-failed scenarios get no finding. The direct-request faults have rules with the thresholds decided in PROJECT.md 12.3, decision 11:

- **Latency** (Timeout): the runner only delays its own request before sending it, so the target never meets the fault. Like the runner's-path faults below, the finding is Fail when the target's own answer was a 5xx or missing, and Inconclusive otherwise.
- **Timeout / Drop** (Timeout): the recovery request after a dropped or held one is compared with the baseline: the slowest of a read's three samples, or one that failed. Answered normally is Pass; a body cut short, or slower than three times the baseline and by more than one second, is Degraded; a 5xx, no response, or a 4xx after a successful baseline is Fail; a failed baseline, or a 4xx with no baseline, is Inconclusive.
- **Duplicate Request** (Idempotency): no copy accepted (each a 4xx, a 5xx or no response) is Inconclusive, since without a baseline the request may fail even when sent once; otherwise any copy with a 5xx or no response is Fail. With the same key or no key, exactly one accepted copy is Pass. With the same key, several accepted copies are judged by the top-level `id` in each stored response body: the same `id` in all of them is Pass (the first result was replayed), different ids are Degraded (likely a record per copy, but the id may be a request id). Otherwise, and always without a key, several accepted copies are Inconclusive. A held record-count invariant makes Degraded or Inconclusive a Pass, and a violated one makes any outcome a Fail. With different keys, all accepted is Pass and some rejected is Degraded.

The injector's and the simulator's faults have rules with the thresholds decided in PROJECT.md 12.3. Each rule also sends a recovery request's result through the baseline comparison above: a recovery that fails makes the finding Fail, a slow one lowers a Pass to Degraded, and a baseline that did not succeed makes it Inconclusive.

- **Authentication Expiry** (Authentication Failure): 401 or 403 is Pass; a 3xx (redirects are not followed) or another 4xx is Degraded; a 5xx or no response is Fail; a 2xx is Fail with Critical severity, and for an account without access its recommendation is to check access on every operation rather than to fail closed on a bad credential.
- **Slow Drip** (Timeout): the target closing the connection during the slow read is Pass; a body of 64 KB or more delivered in full, or still arriving at the request timeout, is Degraded; a smaller body is Inconclusive; a response with no body is Not Applicable.
- **Dependency failure**, up to four findings, judged on the first faulted request and the last recovery request:
  - Dependency Failure: an answer with a 2xx, 3xx, 502, 503, or 504 is Pass; any other status is Degraded; no response is Fail.
  - Retry, from the simulator's call log, per dependency method and path: more than 5 calls is Fail; 2 to 5 calls at least 100 ms apart is Pass; a gap under 100 ms is Degraded; one call is Inconclusive. The worst operation decides.
  - Graceful Degradation (pattern Fallback): a 2xx or 3xx while the dependency is down is Pass; a 502, 503, or 504 is Degraded; anything else is Fail.
  - Circuit Breaker (category Dependency Failure), only when several requests were sent: when one after the first was answered without a dependency call, the breaker opened, and a target answering normally once the dependency is back is Pass, while one still failing after 60 seconds is Degraded. Calling the dependency on every request is Inconclusive: the breaker may open after more failures. Once a breaker opened, recovery is judged by this finding alone: the Dependency Failure finding keeps the faulted request's verdict, so a breaker stuck open is not also a Fail.
  - When the baseline did not succeed, only the Dependency Failure finding is produced, as Inconclusive.
- **5xx Storm** (Retry), **429 Throttle** (Rate-Limit), **Malformed JSON** and **Empty Response** (Response Validation) in the runner's path: only the runner sees these faults, so the finding is Fail when the target's own answer was a 5xx or missing on any request of the scenario, and Inconclusive otherwise. Empty Response on a body that is already empty, and Malformed JSON on a response that is not JSON, are Not Applicable.
- **5xx Storm** in the dependency path, two findings: Retry, from the call log, with the Dependency failure rule above; and Graceful Degradation, with the Dependency failure rule above, on the target's answer. When the baseline did not succeed, only the Retry finding is produced, as Inconclusive.
- **429 Throttle** in the dependency path (Rate-Limit): more than 5 calls to one operation is Fail; a 5xx other than 502, 503, or 504, or no response, is Fail; the throttled operation called again sooner than `Retry-After` is Degraded; anything else is Pass, including no second call.
- **Malformed JSON** and **Empty Response** in the dependency path (Response Validation): a 2xx, 502, 503, or 504 is Pass; a 3xx or 4xx is Degraded; any other 5xx, or no response, is Fail. When the fault changed none of the dependency's answers (already empty, or nothing to corrupt), it is Not Applicable.
- A violated invariant makes the finding Fail; for a Dependency failure that is the Dependency Failure finding, and for a 5xx Storm in the dependency path the Retry finding. Fail is High severity, Degraded is Medium, everything else is Info.

1. Retrieve the observations for the run.
2. Evaluate behavior under each injected failure and each duplicate-request scenario.
3. Look for evidence of retry, backoff, timeout enforcement, rate-limit handling, circuit-breaker behavior, fallback and graceful degradation, authentication failure handling, response validation, dependency-failure handling, and idempotency.
4. Evaluate developer invariants. A violated invariant makes the finding Fail.
5. Compare expected behavior with observed behavior. Classify each finding as Pass, Degraded, Fail, Inconclusive (not enough observable evidence), or Not Applicable, with a severity.
6. Use cautious wording: state what was observed, what it suggests, and what is not proven. Never claim an implementation detail that cannot be observed.
7. Tag each finding with one scoring category, link it to the run, endpoint, and scenario execution, and attach evidence.
8. Send the findings to scoring.

### 2.19 Resilience Score calculation [Done]

Built: when a run ends with every scenario run (status Completed), the runner scores its findings and saves the overall score, evidence coverage, and category scores on the run, plus one endpoint score per endpoint that has scored findings. Partially completed, failed, and cancelled runs are not scored. Each finding is scored under the category stored on it; a finding saved before categories were stored takes the category of its scenario's fault. Rate-Limit and Response Validation can only score 0 or stay unscored until their faults run in the dependency path (2.18). Runs that finished before scoring existed are not backfilled. The run results page and run history show these stored numbers; a run without them is shown as not scored.

1. Retrieve the scored findings. Exclude Not Applicable and Inconclusive.
2. Convert outcomes to points: Pass 100, Degraded 50, Fail 0 (locked with scoring version 1.0).
3. A category score is the mean of its findings, so many easy scenarios in one category cannot dominate.
4. Apply the locked weights (scoring version 1.0): Timeout 20, Retry 15, Graceful Degradation 15, Rate-Limit 10, Idempotency 10, Authentication Failure 10, Response Validation 10, Dependency Failure 10.
5. Omit any category with no scored findings and redistribute its weight proportionally.
6. The overall score is the weighted mean of the remaining categories, from 0 to 100. Endpoint scores use the same method per endpoint.
7. Calculate evidence coverage: scored findings versus scored plus Inconclusive findings. Not Applicable findings are left out.
8. Save category scores, the overall score, evidence coverage, and the scoring version to the run, then send them to the dashboard.

### 2.20 Viewing test results [Done]

Built: the run results page and API, showing the score with the failed and degraded findings per severity beside it (the score leaves severity out, PROJECT.md 26), evidence coverage, category and endpoint breakdowns, findings, recommendations, failure timelines of failing scenarios, and a scenarios table of every execution in run order. Choosing an endpoint (from its score or the table's picker) narrows the table to its scenarios, and each scenario opens its own page (`GetScenario`), passing or not, with its fault, invariants, findings and recommendations, and its whole request timeline with each request's stored evidence. Runs executed before recommendations existed (2.22) show none.

1. The user opens a completed run.
2. Retrieve run information, scenario executions, findings, scores, and recommendations.
3. Display: overall score and evidence coverage, run status, category breakdown, counts of Pass / Degraded / Fail / Inconclusive / N/A, tested endpoints, executed scenarios, findings with severity, response and timing information, detected resilience behavior, failure timeline, and recommendations.
4. The user may open an individual endpoint or scenario to see detailed observations, then return to the run.

### 2.21 Failure timeline [Done]

Built (`GetRun.cs`, the run results page and the PDF report): the request timelines of up to 20 scenarios with a Fail or Degraded finding, worst first, each request in order with its attempt, status or outcome, and a scenario-complete event. Each request is labelled with its step: Baseline, Fault phase starts (the first request of the fault phase, which a storm below probability 1 may let through unfaulted), During fault, Recovery, or Read-back; requests recorded without a step show no label. A Fail or Degraded finding's "View in timeline" button opens the run results at its scenario's timeline, which the run query also serves when it falls outside the worst 20. Each request on the results page opens its stored evidence (`GetObservation.cs`) below the timeline: when it started and finished, its duration, the target's status and the status the runner was made to see, the bytes sent and received, the scenario's own details (such as the copy and idempotency key of a duplicate request, or the injected delay), the calls the target made to its dependency, and the target's response headers and body (the first 16 KB, secrets redacted and cookies dropped when stored), with the headers and body a fault replaced them with. The PDF report keeps the timeline summary only.

1. Retrieve the execution events of the run and order them chronologically.
2. Identify failure-injection start, requests sent, errors and responses received, repeated attempts, timeout events, recovery events, and scenario completion.
3. Build and display the timeline. The user can inspect individual events.

### 2.22 Recommendation generation [Done]

Built: every Fail and Degraded finding is saved with one recommendation, in the same step that saves the finding. The evaluator names the problem behind the finding, because one scoring category holds different problems (a retry storm, retries without a pause, and a target that fails without any fault are all Retry findings), and a fixed rule per problem gives the title and the fix. The results page, the findings page, and the findings export show it. Honoring `Retry-After` and validating a dependency's malformed or empty response have their rules, from the dependency-path findings (2.18), and a circuit breaker that opens but does not close again has its rule from the Circuit Breaker finding.

Decided: "weak" findings are not a separate kind; only Fail and Degraded findings get a recommendation, since an Inconclusive finding proves nothing about the API. A finding gets exactly one recommendation. Runs executed before this existed are not backfilled.

1. Take each Fail and Degraded finding as it is evaluated.
2. Identify the type of problem (the evaluator does this when it decides the outcome).
3. Map it to a deterministic, rule-based recommendation (for example bounded retries with exponential backoff and jitter, idempotency keys, explicit timeout budgets).
4. Attach the recommendation to the endpoint, scenario, finding, category, and severity.
5. Save, display in the results, and include in reports. ChaosLab does not change source code.

### 2.23 Test run history [Done]

Built: the paged history with filters, date, status, score and its change from the previous comparable run, evidence coverage, endpoints tested (the distinct endpoints among the run's scenarios), and scenarios executed; each run opens its results; owners and editors rerun a finished run's failed or degraded scenarios from its results page ("Rerun failed"), which opens the new run page with those scenarios selected, so the preflight and the state-changing confirmation still apply; scenarios no longer in the active spec's included endpoints are left out, and the page says how many. Two finished runs (not Queued or Running) on the same environment and scoring version open side by side, from the history selection or a run's "Compare with" button: their stored scores and the change, category and endpoint scores, and the findings that got worse, got better, still fail, or failed before but were not judged again. Findings are matched by endpoint, fault and pattern, since scenario IDs change with each spec version.

1. The user opens Test History for a project.
2. Show previous runs with date, status, score, evidence coverage, endpoints tested, and scenarios executed.
3. Selecting a run opens its results.
4. A run can be compared with the previous one. Failed or degraded scenarios can be rerun manually.

### 2.24 PDF report generation [Done]

Built (`Backend/Features/Reports/`): owners and editors generate a report for any finished run (Completed, Partially completed, Failed, or Cancelled) from the run results page; every member can list and download a run's reports. Owners and editors can delete any version, which removes its row and then its file; deleting the latest version frees its number, so the next report reuses it. Each generation stores a new version: the PDF goes to `Reports:Path` (a pod volume) and a `Reports` row keeps its file name and storage key. The content comes from the results page's own queries and the run's configuration snapshot, including the failed and degraded findings per severity beside the score, never from request headers, bodies, or credentials. The comparison with the previous run is its score change; side-by-side comparison is part of 2.23. An unscored run's report says why under limitations. The PDF is rendered with QuestPDF under its Community license, which covers most organisations that deploy ChaosLab; a publicly traded company or a government agency needs its own (PROJECT.md section 26, QuestPDF license). Reports are kept until someone deletes them; there is no automatic retention rule (decided 30 November 2026, PROJECT.md section 26).

1. The user opens a finished run and selects Generate Report.
2. Retrieve project and API information (sensitive values redacted), test configuration, results, scores, failure timeline, findings, recommendations, invariant results, limitations, and the comparison with the previous run when available.
3. Generate the PDF, store report metadata with a storage reference, and let the user view or download it.

### 2.25 Updating an OpenAPI specification [Done]

Built as Re-import on the specification page. A re-import saves a new spec version and retires the old one; there is no preview before saving, and re-importing the old document undoes it.

1. Open API specification settings and select Update / Re-import.
2. Provide the new document. Parse and validate it. A document identical to the active spec changes nothing.
3. Compare it with the stored spec and identify added, removed, and modified endpoints.
4. Update endpoint records. Testing choices and saved test values carry over by path and method.
5. Decide which existing scenarios still apply and regenerate where needed: when the old spec had scenarios, the generation rules re-run on the new endpoints and edits carry over by path, method, and fault. Past runs keep their execution-time snapshots.
6. Save the new specification and display the updated structure.

### 2.26 Mobile login and viewing [Done]

Built: everything below, in `Mobile/`. Not built: viewing reports (flow 1.2 step 7). An account that must change its password is sent to the web app. A running run is refreshed by pulling down; there is no polling. The app has two designs, Pulse (the default, with Overview, Projects, and Account tabs) and Verdict (no tabs; it opens on the projects), each in light and dark. Both show the same projects, runs, and findings; only Pulse has the overview.

Mobile login

1. Open the app and check for a valid session. If one exists, open the dashboard.
2. Otherwise show the login page, send credentials to the backend, and show an error if they are invalid.
3. On success, receive bearer and refresh tokens, store them securely, load the user's permissions, and open the dashboard.

Mobile project viewing

1. In Pulse, show the overview of all accessible projects: average score and its line, failed findings, recent runs, and the newest projects.
2. Retrieve accessible projects and display them.
3. Selecting a project shows project info, API configuration summary, recent runs, and latest score.

Mobile test result viewing

1. Selecting a run requests its results from the backend.
2. Display status, score, evidence coverage, scenario results, failure timeline, findings, and recommendations.
3. Selecting a scenario or finding shows detail. The user can return to the run summary or the project. In Verdict, the failed and degraded findings are stepped through sideways, worst first.

Mobile account

1. The Account screen shows who is signed in, the server address, the Design and Appearance settings, and Sign out.
2. The settings are saved on the device. Signing out or connecting to another server keeps them.

### 2.27 Creating and managing user accounts [Done]

Built as the workspace Team page (`/team`). Only the SuperAdmin creates and manages accounts; there is no public registration.

1. The SuperAdmin opens Team and enters first name, last name, username, email, and a temporary password.
2. Validate the fields. A username or email already in use is rejected.
3. Create the account with a pending password change and show a confirmation. The SuperAdmin shares the temporary password with the person.
4. At first sign-in the user must change the password (section 2.3) before anything else.
5. A project Owner can then add the account to a project (section 2.8).
6. Team lists every account with its status. The SuperAdmin can edit an account's name and email (not its username), reset its password to a new temporary one, disable or enable it, and delete it.
7. A password reset, disable, or delete ends the person's existing sessions: bearer tokens on their next request, a web cookie within a minute. A disabled account can't sign in but keeps its project memberships, and can't open those projects even from a session that hasn't ended yet; disabling it rotates the simulator token of any project where it could see it, and enabling it again doesn't change the token. A deleted account is removed from every project, rotating the simulator token of any project where it could see it, and its username and email stay reserved.
8. The SuperAdmin account can't be reset, disabled, or deleted here, and an account that is a project's only owner can't be deleted until someone else is made an owner.

---

## 3. What changed from the earlier version of this document

- Removed the default-SuperAdmin-credentials flow. Setup now uses the one-time setup link, and the user chooses their own credentials.
- Added a username to setup, and a separate required password-change flow.
- Execution is described as direct-first with an optional supporting injector, instead of always routing through a proxy.
- Replaced pass/fail language with the five outcomes and severity, and added the three failure kinds.
- Invariants are structured assertions, not free text.
- Scoring now follows the locked categories and rules, including evidence coverage.
- Added concurrency (default one, up to five), safety confirmations, run cancellation, and partial-run handling.
- Mobile is a read-only viewer. Member lists and test-completion notifications were removed from the mobile flow.
- Completed the empty "Initial Super Admin setup" and "Importing of OpenAPI Spec" sections and merged the duplicate import sections.
- Added status tags so the flow shows what exists today.
