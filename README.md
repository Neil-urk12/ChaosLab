# ChaosLab

> **Automated API Resilience, Failure Testing, and Assurance Platform**

ChaosLab is an automated resilience testing platform designed to evaluate how RESTful APIs and their host applications behave under controlled failure conditions before deployment. 

By importing an **OpenAPI 3.x / Swagger specification**, ChaosLab discovers endpoints and schemas, generates context-aware failure scenarios, executes them against a running API in non-production environments, observes behavior, and delivers evidence-backed resilience scores, actionable findings, and exportable reports.

---

## Table of Contents

- [The Problem](#the-problem)
- [How It Works](#how-it-works)
- [Core Capabilities](#core-capabilities)
  - [The 9 Chaos Primitives](#the-9-chaos-primitives)
  - [Idempotency & Duplicate Testing](#idempotency--duplicate-testing)
  - [Resilience Patterns Evaluated](#resilience-patterns-evaluated)
- [System Architecture](#system-architecture)
- [Tech Stack](#tech-stack)
- [Repository Structure](#repository-structure)
- [Getting Started](#getting-started)
  - [Prerequisites](#prerequisites)
  - [Environment Configuration](#environment-configuration)
  - [Running with Podman (Recommended)](#running-with-podman-recommended)
  - [Running Services Locally](#running-services-locally)
- [Makefile Commands](#makefile-commands)
- [Safety & Testing Scope](#safety--testing-scope)
- [Project Documentation](#project-documentation)

---

## The Problem

Traditional API functional testing verifies whether an endpoint works under ideal conditions:
- *Does `POST /orders` create an order and return 201?*
- *Does `GET /users/{id}` match the schema?*

However, production failures usually stem from operational degradation:
- What happens when a downstream dependency experiences high latency?
- Does the client or upstream service retry boundedly with exponential backoff, or trigger a retry storm?
- Does the service respect `429 Too Many Requests` and honor `Retry-After` headers?
- Are timeouts enforced, or do hanging operations exhaust connection pools?
- How does the application handle empty or malformed JSON payloads?
- Can duplicate requests create accidental duplicate transactions?

**ChaosLab bridges the gap** by systematically applying controlled failures to running APIs and measuring observable resilience behavior.

---

## How It Works

```text
OpenAPI Specification (JSON / YAML)
              │
              ▼
        API Discovery
   (Endpoints, Schemas, Auth)
              │
              ▼
     Scenario Generation
 (Method & Parameter-aware Tests)
              │
              ▼
   Chaos / Failure Injection
   (ChaosLab Proxy / Runner)
              │
              ▼
     Target Running API
   (Dev / Staging / Non-Prod)
              │
              ▼
 Observation & Evidence Collection
    (Timing, Status Codes, Drops)
              │
              ▼
    Resilience Evaluation
  (Scores, Findings, Violations)
              │
              ▼
     Reports & Remediation
 (Interactive Dashboard & Export)
```

1. **Import & Discover**: Upload an OpenAPI 3.x specification to automatically parse endpoints, HTTP methods, request/response schemas, and authentication schemes.
2. **Generate Scenarios**: ChaosLab generates applicable resilience tests based on endpoint semantics and characteristics.
3. **Execute & Inject**: Test traffic is routed through the failure injection engine against the target service.
4. **Observe & Evaluate**: Network timing, HTTP responses, retries, and errors are recorded and evaluated against resilience heuristics.
5. **Score & Report**: ChaosLab computes a transparent 0–100 Resilience Score and provides recommendations for remediation.

---

## Core Capabilities

### The 9 Chaos Primitives

ChaosLab V1 incorporates nine primary failure injection primitives:

| Primitive | Description | Resilience Focus |
|:---|:---|:---|
| **Latency** | Artificially inject delays into request/response paths | Timeout enforcement, slow dependency handling, retry behavior |
| **5xx Storm** | Inject repeated server failures (`500`, `502`, `503`) | Bounded retries, backoff, circuit breaking, fallback |
| **429 Throttle** | Return rate limit status codes with `Retry-After` | Rate-limit compliance, backoff timing |
| **Timeout / Drop** | Drop connections or sever responses mid-flight | Deadlines, cancellation token propagation, resource cleanup |
| **Malformed JSON** | Return corrupted, incomplete, or invalid JSON syntax | Parser resilience, error boundaries, schema assumptions |
| **Empty Response** | Return successful HTTP status with an empty body | Null handling, missing payload assumptions |
| **Slow Drip** | Stream payload bytes at an extremely slow rate | Read timeouts, connection pool exhaustion |
| **Auth Expiry** | Simulate `401 Unauthorized` and `403 Forbidden` | Token refresh flows, credential recovery |
| **DNS / Dependency Failure**| Emulate unresolvable or offline downstream targets | Graceful degradation, error bubbling |

### Idempotency & Duplicate Testing

Separately from the chaos primitives, ChaosLab generates duplicate request scenarios (such as concurrent or sequential identical `POST` payloads) to evaluate side-effect deduplication and idempotency safeguards.

### Resilience Patterns Evaluated

ChaosLab adheres to an **observable evidence philosophy**—evaluating black-box behavior rather than assuming internal code implementations:
- **Retry Logic & Backoff**: Evaluates retry counts, intervals, and exponential backoff spacing.
- **Timeout Enforcement**: Verifies operations terminate within configured execution budgets.
- **Circuit Breaking**: Detects cessation of outbound requests following repeated target failures.
- **Graceful Fallbacks**: Assesses whether degraded alternative responses are returned during failures.

---

## System Architecture

ChaosLab is structured as a **modular monolith** with clean module separation:

```text
                  ┌───────────────────────────────┐
                  │      Frontend (SvelteKit)     │
                  │   UI Dashboard, Config, Docs  │
                  └───────────────┬───────────────┘
                                  │ HTTP / REST
                                  ▼
┌─────────────────────────────────────────────────────────────────┐
│                    ChaosLab Backend (.NET 10)                   │
├────────────────────────────────┬────────────────────────────────┤
│ • Auth & User Management       │ • Scenario Generator           │
│ • Project & API Catalog        │ • Chaos Proxy & Runner         │
│ • OpenAPI Discovery & Parser   │ • Observation & Evidence Store │
│ • Target Environment Config    │ • Evaluation & Scoring Engine  │
└────────────────────────────────┬────────────────────────────────┘
                                 │
           ┌─────────────────────┴─────────────────────┐
           ▼                                           ▼
┌──────────────────────┐                    ┌─────────────────────┐
│  PostgreSQL Database │                    │   Target Test API   │
│ Persistence & Scores │                    │  (Non-Prod Server)  │
└──────────────────────┘                    └─────────────────────┘
```

---

## Tech Stack

- **Frontend**: [SvelteKit](https://svelte.dev/) (Svelte 5), TypeScript, [Tailwind CSS v4](https://tailwindcss.com/), Vite, Vitest, Playwright.
- **Backend**: [ASP.NET Core (.NET 10)](https://learn.microsoft.com/en-us/dotnet/core/), Entity Framework Core, Scalar OpenAPI documentation.
- **Database**: [PostgreSQL 17](https://www.postgresql.org/).
- **Containerization & Tooling**: [Podman](https://podman.io/) (with `podman play kube`), Make.

---

## Repository Structure

```text
chaos/
├── Backend/                 # ASP.NET Core Web API (.NET 10)
│   ├── Domain/              # Domain entities, enums, and interfaces
│   │   ├── Entities/        # Users, Projects, ApiSpecs, TestRuns, etc.
│   │   └── Enums/           # Scenarios, AuthType, TestRunStatus, etc.
│   ├── Features/            # Vertical feature slices: endpoints, DTOs, query/command handlers
│   ├── Infrastructure/      # Data access, EF Core ApplicationDbContext
│   ├── Properties/          # Launch profiles & settings
│   ├── Dockerfile           # Backend container build specification
│   ├── Backend.csproj       # Project dependencies & .NET target
│   └── Program.cs           # Application entry point & middleware pipeline
├── Frontend/                # SvelteKit web application
│   ├── src/                 # Application routes, components, and libraries
│   │   ├── routes/          # SvelteKit page routes
│   │   └── lib/             # Shared UI components and utilities
│   ├── static/              # Static public assets
│   ├── package.json         # Frontend dependencies and scripts
│   └── vite.config.ts       # Vite configuration
├── Backend.Tests/           # Backend tests (PostgreSQL in Testcontainers)
├── Mobile/                  # Expo app for viewing results (read-only)
├── Website/                 # Landing page and docs site
├── docs/                    # Implementation walkthrough and system reference (HTML)
├── k6/                      # k6 happy-path test
├── examples/demo-api/       # FastAPI demo target with deliberate weak spots, for a first run
├── compose.yaml             # Runs the release image with PostgreSQL (Docker or Podman Compose)
├── backend-pod.yaml         # Kubernetes/Podman pod definition for dev stack
├── secret.yaml.example      # Example secrets for database and credentials
├── Makefile                 # Developer automation commands
├── PROJECT.md               # Full architecture design & project specification
├── FeaturesFlow.md          # End-to-end user experience and feature flow
├── CHANGELOG.md             # Changes in each release
└── README.md                # Project overview and quickstart guide
```

---

## Getting Started

To use ChaosLab without working on its code, install the release image as the
[Installation page](https://neil-urk12.github.io/ChaosLab/docs/installation) describes. The steps below run it from
source.

### Prerequisites

Ensure you have the following installed on your machine:
- **[Podman](https://podman.io/)** (or Docker with podman-compatible CLI)
- **`envsubst`** (typically available via `gettext` package)
- **Make**
- **Node.js** (v20+) & **[pnpm](https://pnpm.io/)** (for frontend development)
- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)** and **`dotnet-ef`** (for database migrations and local backend runs):
  `dotnet tool install --global dotnet-ef --version 10.0.12`

---

### Environment Configuration

1. Initialize your local secrets file from the provided example:
   ```bash
   make secret-init
   ```
2. (Optional) Adjust database credentials in `secret.yaml` if needed:
   ```yaml
   apiVersion: v1
   kind: Secret
   metadata:
     name: chaoslab-secret
   type: Opaque
   stringData:
     postgres-password: your_secure_password
     connection-string: "Host=localhost;Port=5432;Database=chaos_db;Username=postgres;Password=your_secure_password"
   ```

The backend includes `ConnectionStrings:DefaultConnection` placeholders in
`Backend/appsettings.{Environment}.json` for `Development`, `Testing`, `Staging`,
and `Production`. Leave these values `null`; supply each environment's connection
string through `ConnectionStrings__DefaultConnection` using local environment
variables or deployment secrets. Never commit real credentials.

For local use, copy the template to `Backend/.env.local` (gitignored) and replace
the placeholders. The backend loads that file at startup, and `make migrate` uses
it too; exported variables and the pod secret take precedence over it:

```bash
cp Backend/.env.example Backend/.env.local
# Set the database password and credentials key from secret.yaml.
```

Select the environment with `ASPNETCORE_ENVIRONMENT` (for example, `Staging`).
For local runs outside Development, use `dotnet run --no-launch-profile` so the
Development launch profile does not override it. Integration tests select
`Testing` and inject their own isolated Testcontainers database connection.

### First-run SuperAdmin setup

After applying the database migrations, start the backend and frontend. On an
uninitialized database, the backend prints a secret setup link in its terminal
(or `make logs-backend` for the container stack). Open that complete link and
enter your name, username, email, and password to create the first SuperAdmin
and sign in. No initial password environment variables are required, and the
login page never publishes administrator credentials.

The link defaults to `http://localhost:5173/install#token=...` when the backend
runs from source, and to `http://localhost:8080/install#token=...` in the container
image, which serves the web app itself. Set
`BootstrapSetup__PublicUrl` to the externally reachable frontend base URL when
using another address; it must be an absolute HTTP(S) URL without credentials,
query parameters, or a fragment. Production deployments must use HTTPS. The web
app and `/api` must share one origin: the image serves both, and the development
server proxies `/api` to the backend.

Treat the terminal link and container logs as secrets. The random token expires
one hour after generation and is kept only in backend memory. Restart an
uninitialized backend to obtain a new link; its previous link stops working.
With multiple backend instances, send setup to the instance that printed the
link (or run one instance until setup is complete). Do not enable request-body
logging for auth endpoints: the setup token and password are sent in the POST body.

Setup creates the account and `SuperAdmin` role in one database transaction and
allows only one successful initialization, even for simultaneous requests.
The role is the durable initialization marker: do not delete it to reset setup.
Restarting, deleting, or disabling an administrator does not reopen registration.
Existing installations retain their accounts and any required password-change
flow; obsolete `BootstrapAdmin__*` secrets can be removed. Account recovery is
an operator responsibility, not public registration.

---

### Running with Podman (Recommended)

1. **Build the Backend Container Image**:
   ```bash
   make build
   ```
2. **Start the Pod Stack** (PostgreSQL + Backend API). The backend applies the image's
   pending database migrations when it starts, so after pulling new migrations, run
   `make build` and `make restart`:
   ```bash
   make up
   ```
3. **Check Running Containers**:
   ```bash
   make ps
   ```
4. **Follow Logs**:
   ```bash
   make logs          # All containers
   make logs-backend  # Backend only
   make logs-db       # Postgres only
   ```
5. **Open the Web App**: the image serves it with the API at
   [http://localhost:8080](http://localhost:8080). To work on the frontend with live
   reload, use `make start` instead, which runs a local backend on :5274 for the
   development server. It stops the pod's backend first, because two backends on one
   database would both pick up queued runs; `make restart` brings it back. The local
   backend does not migrate the database, so wait until `make logs-backend` shows
   "Application started" first, and run `make migrate` when your code has migrations the
   image doesn't (this needs `Backend/.env.local` and `dotnet-ef`).

6. **Tear Down the Stack**:
   ```bash
   make down
   ```
   *Note: Database data and the backend's login keys are kept in volumes across `make down`, so sign-ins survive `make restart`. To wipe the database volume, run `make clean-data`.*

---

### Running Services Locally

#### Backend
```bash
cd Backend
dotnet restore
dotnet run
```
API endpoints and Scalar documentation will be accessible at `http://localhost:5274`, where the frontend's development server forwards `/api`.

#### Frontend
```bash
cd Frontend
pnpm install
pnpm run dev
```

#### Demo target
For a first run without an API of your own, start the bundled demo API and point a project at it. It has a few weak spots
left in on purpose, so the run has something to find. See [`examples/demo-api/README.md`](examples/demo-api/README.md).

---

## Makefile Commands

| Command | Description |
|:---|:---|
| `make help` | Display available commands |
| `make secret-init` | Generate `secret.yaml` from `secret.yaml.example` if missing |
| `make build` | Build the backend container image (`localhost/backend:latest`) |
| `make up` | Start the Podman pod stack (`chaoslab-stack`) |
| `make down` | Stop and delete the pod stack (keeps database data) |
| `make restart` | Restart the pod stack (`make down && make up`) |
| `make start` | Run the backend and the frontend development server from source, against the pod's database |
| `make dev-be` | Run only the backend from source, on port 5274 |
| `make dev-fe` | Launch the SvelteKit frontend development server |
| `make dev-mobile` | Run the mobile viewer's Expo development server |
| `make migrate` | Apply database migrations to the database in `Backend/.env.local` |
| `make ps` | List status of active pods and containers |
| `make logs` | Stream logs for all containers in `chaoslab-stack` |
| `make logs-backend`| Stream logs specifically from the backend container |
| `make logs-db` | Stream logs specifically from the PostgreSQL container |
| `make clean-data` | Stop the stack and delete its PostgreSQL data and PDF reports |

---

## Safety & Testing Scope

> [!WARNING]
> **Controlled Environments Only**: ChaosLab is engineered strictly for authorized testing against development, staging, or dedicated non-production environments.
> 
> Never execute failure injection or duplicate request tests against production systems or third-party APIs without explicit consent and safeguards.

---

## Project Documentation

For in-depth specifications and design details:
- [PROJECT.md](PROJECT.md): Full project specification, design decisions, primitives, resilience scoring, and long-term roadmap.
- [FeaturesFlow.md](FeaturesFlow.md): Detailed user flows, system interactions, and web/mobile journey specifications.
