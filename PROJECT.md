# ChaosLab

> Automated API Resilience, Failure Testing, and Assurance Platform

**Document status:** updated 8 November 2026. This version merges the earlier PROJECT.md, the ChaosLab Context Export, and the current state of the repository. Where they disagreed, the decisions in section 26 apply. Items still undecided are collected in section 25 and marked **[Open]** or **[Proposed]** where they appear.

---

# 1. Project Overview

**ChaosLab** is a developer-facing resilience testing and assurance platform that evaluates how RESTful APIs and their host applications behave under controlled failure conditions before deployment.

The platform imports an **OpenAPI 3.x / Swagger specification**, discovers endpoints and their requirements, generates applicable resilience-testing scenarios, executes them against a running API in a controlled non-production environment, observes the resulting behavior, and produces evidence-backed findings, an explainable Resilience Score, recommendations, and reports.

ChaosLab is primarily intended for:

- Backend Developers
- DevOps Engineers
- DevSecOps Engineers
- Site Reliability Engineers
- Infrastructure Engineers
- Software QA / Test Engineers

DevSecOps users are included because they own pre-deployment quality gates. ChaosLab is **not** a security scanner (see section 17): it evaluates failure handling, not vulnerabilities.

The project is developed as an academic capstone (ACLC College of Mandaue, BS Computer Science), while keeping the architecture suitable for later growth into an open-source tool and possibly a hosted platform.

**Naming:** "ChaosLab" and "ChaosAPI Lab" refer to the same project. Use **ChaosLab** in formal documents. The latest working title is *ChaosLab: Automated API Resilience and Failure Testing and Assurance Platform*. "Assurance" means an evidence-backed assessment, not a guarantee or certification.

---

# 2. Problem

Traditional API testing verifies that an API behaves correctly when everything works:

- Does `POST /orders` create an order?
- Does `GET /users/{id}` return the expected schema?
- Does invalid input return the right validation error?
- Does authentication protect an endpoint?

These tests do not answer resilience questions such as:

- What happens when a dependency becomes slow?
- Does the application retry failed requests, and are retries bounded?
- Does the client respect `429 Too Many Requests` and `Retry-After`?
- Does a timeout actually terminate the operation?
- What happens when a service returns malformed or empty JSON?
- Does the application fall back gracefully?
- Can duplicate requests create duplicate records?
- Does a circuit breaker activate during repeated failures?
- Does the system recover after a temporary outage?

Existing chaos-engineering tools can be powerful, but many target infrastructure or Kubernetes, need specialist setup, or require every experiment to be configured by hand. ChaosLab focuses on an accessible, OpenAPI-driven workflow for REST APIs.

---

# 3. Core Concept

```text
OpenAPI Specification
        │
        ▼
API Discovery
        │
        ▼
Scenario Generation
        │
        ▼
Controlled Execution against the Target API / Application
(direct requests; supporting proxy or simulator where a fault needs it)
        │
        ▼
Observation & Evidence Collection
        │
        ▼
Resilience Evaluation (built-in rules + developer invariants)
        │
        ▼
Findings, Resilience Score, Recommendations, Report
```

ChaosLab does **not** test an OpenAPI document by itself. The document describes the API; resilience testing requires a **running target API/application**.

---

# 4. Version 1 Goals

V1 must prove this workflow end to end:

1. Create a project.
2. Import an OpenAPI specification.
3. Parse endpoints, parameters, schemas, and authentication requirements.
4. Configure the target environment and test credentials.
5. Validate connectivity and run baseline requests.
6. Generate applicable resilience scenarios.
7. Select scenarios and endpoints to test.
8. Execute controlled experiments within the safety limits.
9. Capture observations and evidence.
10. Evaluate behavior with built-in rules and developer invariants.
11. Classify results (Pass, Degraded, Fail, Inconclusive, N/A) with severity.
12. Calculate the explainable Resilience Score.
13. Display endpoint-level and scenario-level findings and recommendations.
14. Export a PDF report and keep basic run history for comparison.

The capstone prioritizes a **working end-to-end pipeline** with a limited, defensible set of scenarios over breadth of features.

---

# 5. Scope

## 5.1 OpenAPI Import

- OpenAPI 3.x JSON and YAML; Swagger-compatible specifications where reasonably convertible.
- Source can be pasted, uploaded, or fetched from a URL (the data model already records `Paste`, `FileUpload`, `Url`).
- Discovered: API metadata, servers, paths, HTTP methods, parameters, request bodies, response schemas, security schemes (global and per operation), tags, operation IDs.
- The specification plans scenarios; it never replaces a running target.

## 5.2 Target API Testing

Tests run against real REST APIs in controlled environments: local development, development servers, QA, staging, containerized test environments, or isolated production-mirror environments. **Production fault injection is out of scope.**

## 5.3 Clients

- **Web application (primary):** all functionality.
- **Mobile viewer (v1, read-only):** sign in, browse accessible projects, view project overview, recent test runs, run results (status, score, scenario results, failure timeline, detected behavior), recommendations, and available reports. It cannot configure targets, import specifications, or start tests. The mobile stack is Expo (React Native, TypeScript), in `Mobile/`. The backend already issues bearer and refresh tokens for this client.

---

# 6. Chaos Injection Primitives

ChaosLab V1 defines **exactly nine** chaos primitives.

## 6.1 Latency
Delay a response or request path by a configurable amount (for example +3000 ms on a normal 120 ms response). Evaluates timeout configuration, retry behavior, user-facing degradation, slow-dependency handling.

## 6.2 5xx Storm
Return intermittent or repeated HTTP 500, 502, or 503 responses at a configured probability or duration. Evaluates retry handling and limits, backoff, circuit breaking, fallback.

## 6.3 429 Throttle
Return `429 Too Many Requests`, optionally with `Retry-After`. Evaluates rate-limit handling, retry timing, backoff.

## 6.4 Timeout / Drop
Hold, drop, or terminate a response or connection. Evaluates timeout enforcement, retry behavior, error propagation, resource cleanup.

## 6.5 Malformed JSON
Return syntactically invalid or structurally corrupted JSON. Evaluates parser failure handling, schema assumptions, error boundaries.

## 6.6 Empty Response
Return an unexpectedly empty body where a payload is normally expected. Evaluates null and missing-payload handling.

## 6.7 Slow Drip
Deliver response content very slowly instead of delaying the whole response. Exposes systems that enforce connection timeouts but not complete-operation deadlines.

## 6.8 Authentication Expiry
Simulate missing, expired, invalid, or unauthorized credentials using 401 and 403 responses. Evaluates token refresh, reauthentication, credential-failure handling, authorization-error handling.

## 6.9 DNS / Dependency-Resolution Failure
Simulate an unresolvable or unreachable dependency. In V1 this is a **simulation of dependency-resolution or reachability failure**, not manipulation of real DNS infrastructure.

A **baseline execution** is part of the workflow but is not a chaos primitive.

---

# 7. Duplicate Request Testing

Duplicate-request testing is a **behavioral scenario** generated by the scenario engine. It is **not** a tenth primitive.

It sends semantically equivalent requests more than once, potentially with the same idempotency key, for example two identical `POST /payments`. Expected: one logical record. Failure: multiple records or transactions from one logical operation.

Candidates are state-changing operations (POST, PUT, PATCH), subject to the safety rules in section 16 and to the availability of cleanup or controlled test data. Duplicate requests are the only deliberate concurrency-like behavior in V1; ChaosLab does not do general race-condition testing.

---

# 8. Scenario Generation

ChaosLab does not blindly apply every failure to every endpoint. Applicability is decided from endpoint characteristics:

- HTTP method
- Request body and schemas
- Expected response types and status codes
- Whether the endpoint returns a body
- Parameters and headers
- Declared security requirements
- Endpoint semantics and idempotency expectations
- Capabilities of the fault injector

Conceptual model:

```text
Scenario = Endpoint × Applicable Fault Type × Fault Parameters
           × Authentication State × Expected Resilience Behavior
```

Each generated scenario records **why** it was generated and what it intends to evaluate. Example: `GET /users` can receive Latency, 5xx, 429, Timeout, Malformed, and Empty scenarios; `POST /payments` additionally receives Duplicate Request.

**Scenario-count target:** for sufficiently large specifications ChaosLab should be capable of producing **100+ applicable scenarios**. This is a design target, not a guarantee. Small APIs are never padded with irrelevant scenarios.

Scenario defaults (`IsDefaultEnabled`) are suggestions for future runs. A scenario execution keeps a snapshot of the configuration used, so history stays valid if scenarios are later edited or regenerated.

---

# 9. Authentication

## 9.0 Target API authentication

Supported for the target API: Bearer token, API key, Basic authentication, and none where applicable.

OpenAPI can describe how authentication works but contains no valid credentials, token-issuance flows, or custom login procedures. The user supplies test credentials separately. Credentials are stored encrypted, kept apart from non-secret profile configuration, and **never appear in exported reports or logs**.

## 9.1 ChaosLab instance initialization

Instance authentication is separate from target API credentials. The first SuperAdmin is created through a PocketBase-style first-run setup link, not a pre-created account with a default or environment-supplied password.

- Before initialization, backend startup prints a secret, random, one-hour link to the frontend `/install` page. The token is carried in the URL **fragment**, not published through an anonymous credentials endpoint.
- The operator supplies name, username, email, and password. The backend requires the token, validates through ASP.NET Core Identity, and creates the SuperAdmin and role atomically before signing in with the web cookie. The chosen password does not require an immediate change.
- The `SuperAdmin` role records completed initialization. Transaction-level PostgreSQL locking prevents simultaneous setup requests from creating multiple administrators. Completed setup cannot be replayed or reopened by deleting or disabling the administrator.
- Restarting an uninitialized backend replaces the in-memory token. Initialized instances preserve accounts and print no setup link. Terminal output and container logs containing setup links must remain restricted.
- Public registration is disabled. Required password changes for accounts created by administrators are a separate flow.

## 9.2 Sessions

- Web clients: HttpOnly, Secure, SameSite=Lax cookie from `POST /api/auth/login`.
- Mobile clients: Identity bearer tokens (15-minute access token) with refresh. Every bearer request checks the account's security stamp, so a password change or reset, disable, delete or mobile logout ends the account's access tokens on their next request, not when they expire. The cookie is rechecked every minute.
- Every endpoint requires sign-in by default. An account with `MustChangePassword` can reach only `me`, `change-password`, and `logout`.
- Failed logins count toward lockout. Login accepts a username or an email.

## 9.3 Roles

System role: `SuperAdmin`. Project roles (`Owner`, `Editor`, `Viewer`) are separate from system roles; project membership is a per-project relationship, and removing then re-adding a member changes the same membership.

---

# 10. Fault Injection Architecture

## 10.1 Baseline: direct-first with a supporting proxy

The primary V1 model is **direct API resilience testing**: the runner sends scenario requests to the configured target API and evaluates what it observes. A proxy or dependency simulator is an **internal supporting mechanism** used when a fault cannot be produced from the incoming path alone. It is not a separate user-facing mode in V1.

```text
Primary:       Runner ───────────────────────────► Target API
Supporting:    Runner ──► Fault injector (proxy) ──► Target API
Dependency:    Target API ──► Fault injector / simulator ──► (stands in for a downstream dependency)
```

ChaosLab evaluates how the **target application/API** handles the simulated failure. It does not certify or repair an external dependency.

## 10.2 What is under test, and where the injector sits

**[Proposed — validate with a proof of concept before promising any row as fully supported.]**

| Primitive | Primary scoring category | What is under test | Injection point | Feasibility |
|---|---|---|---|---|
| Latency | Timeout | Timeout budgets of the target and its callers | Runner-side delay, or injector delaying the response | Straightforward |
| 5xx Storm | Retry (and Graceful Degradation) | Retry limits, backoff, fallback of the target | Dependency path (target's outbound calls); synthetic 5xx to the runner only tests the runner | Straightforward for HTTP; dependency path needs the simulator |
| 429 Throttle | Rate-Limit | Handling of `429` and `Retry-After` | Dependency path, or synthetic 429 | Straightforward |
| Timeout / Drop | Timeout | Timeout enforcement and cleanup | Injector holding or dropping the connection | Needs proof of concept |
| Malformed JSON | Response Validation | Parsing and error boundaries | Injector modifying or synthesizing the body | Straightforward |
| Empty Response | Response Validation | Null and missing-payload handling | Injector returning an empty body | Straightforward |
| Slow Drip | Timeout | Complete-operation deadlines | Injector streaming slowly | Needs proof of concept |
| Auth Expiry | Authentication Failure | Behavior on invalid, expired, or unauthorized credentials | Runner alters credentials, or synthetic 401/403 | Straightforward |
| DNS / Dependency-Resolution | Dependency Failure | Dependency-failure handling | Simulator that is unresolvable or unreachable | Needs proof of concept |
| Duplicate Request (behavioral) | Idempotency | Side-effect deduplication | Runner sends duplicates directly | Straightforward; needs safe data and cleanup |

Rules that follow from the table:

- If ChaosLab only injects a synthetic response into the **runner's** request path, it observes the runner's view. It cannot by itself prove how a separate consuming application retries or opens a circuit breaker.
- Testing the target's resilience to a failing **downstream dependency** requires the simulator to sit in the target's outbound path. That requires target configuration (for example pointing its dependency URL at the simulator).
- Retry, backoff, circuit-breaker, and fallback behavior may live inside the application. Without suitable placement, logs, traces, or hooks the result is **Inconclusive**, never guessed.
- YARP is the proposed starting point for HTTP-level injection. It should not be assumed to implement connection drops, resets, partial delivery, slow-drip, or DNS failure on its own; custom connection handling or a Toxiproxy-like mechanism may be required.
- **Built:** the injector in the runner's request path runs in process, without YARP or a listening port. It calls the target for real and changes what the runner receives (5xx Storm, 429 Throttle, Malformed JSON, Empty Response, Slow Drip) or what the target is sent (Authentication Expiry). A listening proxy is only needed once something other than the runner has to reach it, which is the dependency simulator.
- Slow Drip in the runner's path reads the target's body slowly. A body that fits the socket buffers has already left the target, so only larger bodies show whether it enforces a complete-operation deadline.
- **Built:** the dependency simulator is a route on the ChaosLab backend, `/api/simulator/{token}/…`. The target's dependency URL is pointed at it. It forwards each call to the environment's dependency URL until the runner arms a fault, then logs the target's calls and applies the fault to them. Dependency Failure cuts them. Since 2026-11-25, 5xx Storm and 429 Throttle answer them in the dependency's place, and Malformed JSON and Empty Response forward them and corrupt or empty the answer (`FaultInjector.Apply`), when the scenario's `path` setting is `dependency`; the default stays the runner's path. Decisions taken on 2026-11-15:
  - **A backend route, not its own listener.** Nothing new is deployed, and the runner arms a fault with a memory write because both share a process. Given up: a refused TCP connection, which only a separate listener could produce.
  - **The two settings behave differently.** `unresolvable` closes the connection at once with no HTTP answer; `unreachable` stays silent until the target hangs up or the fault is disarmed. A fast failure and silence are things a target can handle differently, where closing at once for both would leave the setting a label. Given up: a real DNS failure. The target sees a closed connection either way.
  - **YARP's `IHttpForwarder` does the forwarding**, for its handling of hop-by-hop headers and streaming, instead of hand-written `HttpClient` code that would have needed no package.
  - **The route is on ChaosLab's origin, so it is fenced off from browsers.** A signed-in user who follows a link to it would otherwise send their session cookie to whoever set the dependency URL, and the dependency's answer would run as ChaosLab. The simulator drops the `Cookie` request header and the `Set-Cookie` response header, and serves every answer with `Content-Security-Policy: sandbox` and `X-Content-Type-Options: nosniff`.
  - **The key is a revocable token, not the environment id.** The address guard lets private and loopback hosts through (test targets are internal), so whoever holds the key can reach an internal service through ChaosLab with any method, path, and body. The key is therefore a random 64-character token (`ApiEnvironment.SimulatorToken`), shown only to owners and editors, and replaced when the dependency URL changes, when an owner or editor is removed or made a viewer, or on demand by an owner or editor from Settings (for a token that leaked outside ChaosLab, NEI-53). Replacing it breaks the target's configuration until someone copies the new URL; that is the point.
  - **The call log is capped.** A target retrying in a tight loop, or anyone with the token, could otherwise grow the stored observation and the backend's memory for the whole request timeout. `dependencyCalls` keeps `total` (every call) and `calls` (the first 100, paths cut to 256 characters).
  - **Accepted limits:** one HTTP dependency per environment; one backend instance, since the armed fault is in memory; every call through the route is cut while a fault is armed, whoever caused it; the target's dependency traffic passes through ChaosLab between runs too; the route has no sign-in, so the token in its path is the only key, and there is no button to replace it by hand (changing the dependency URL does).

## 10.3 Three kinds of failure

ChaosLab keeps these distinct everywhere (status, data model, reports, score):

1. **Target API failed** during an experiment. This is a legitimate result.
2. **ChaosLab runner/injector failed.** This is an infrastructure error, never counted against the target. A limited automatic retry is allowed.
3. **Target unreachable before the experiment.** The test never executed; it is skipped with a reason and excluded from scoring.

---

# 11. Resilience Patterns and Observation Philosophy

## 11.1 Patterns evaluated

- **Retry:** whether failed requests appear to be retried; retry count, interval, immediate retry loops, recovery.
- **Backoff:** fixed versus increasing delay, retry-storm behavior, jitter where observable.
- **Timeout enforcement:** whether an operation ends within an expected time.
- **Rate-limit handling:** respect for `Retry-After`, bounded backoff.
- **Circuit breaker:** behavior consistent with temporarily stopping calls after repeated failures.
- **Fallback and graceful degradation:** whether an alternative or reduced response is provided.
- **Authentication failure handling:** failing closed, consistent errors, no protected data exposed.
- **Response validation:** handling of malformed or empty bodies.
- **Dependency-failure handling:** isolation and controlled degraded responses.
- **Idempotency:** whether repeated identical requests cause duplicate side effects, attempted only where safe and where cleanup or controlled data exists.

## 11.2 Observation philosophy

ChaosLab evaluates **observable behavior** and keeps evidence and interpretation separate:

```text
Observed:    Three requests occurred after the injected failure.
Inference:   The behavior is consistent with retry logic.
Not proven:  The application uses Polly retry middleware.
```

Reports use wording such as "retry-like behavior observed", "no recovery observed", "timeout occurred after approximately X seconds", "repeated requests were detected". They never claim implementation details that cannot be directly observed. When evidence is insufficient the result is **Inconclusive**.

---

# 12. Result Model

## 12.1 Outcomes

| Outcome | Meaning |
|---|---|
| **Pass** | Expected behavior for the tested condition; no rule or invariant violated. |
| **Degraded** | Still functioning but partially unacceptable (for example excessive latency, suboptimal retries, incomplete fallback, recoverable inconsistency). |
| **Fail** | Violates expected behavior, violates an invariant, or does not recover within configured limits. |
| **Inconclusive** | Not enough observable evidence to decide. |
| **Not Applicable** | The scenario does not logically apply to the endpoint. |

Runner failures and unreachable targets (section 10.3) are **not** outcomes about the target.

## 12.2 Severity

`Info`, `Low`, `Medium`, `High`, `Critical`, attached to findings and recommendations.

## 12.3 Thresholds

The thresholds that separate Pass, Degraded, and Fail per pattern are fixed below for every fault (decisions 1 to 11), and must stay documented here before formal evaluation.

**Decided on 2026-11-16** for the injector's and the simulator's faults (NEI-46). The direct-request faults (Latency, Timeout / Drop, Duplicate Request) were decided on 2026-11-28 (decision 11).

1. **Faults only the runner sees are Fail or Inconclusive, never Pass.** 5xx Storm, 429 Throttle, Malformed JSON, and Empty Response in the runner's request path do not expose the target (section 10.2). The finding is Fail when the target's own answer broke (a 5xx or no response on a faulted or recovery request) and Inconclusive otherwise. Given up: Retry (from 5xx Storm), Rate-Limit, and Response Validation cannot score above 0 from these scenarios in the runner's path; in the dependency path they can (decisions 7 to 9).
2. **Retry limits, read from the dependency call log.** More than 5 calls to the same method and path during one faulted request is a retry storm (Fail). 2 to 5 calls each at least 100 ms after the last is Pass; with a gap under 100 ms it is Degraded (no backoff).
3. **One dependency call is Inconclusive for Retry**, not Degraded. Not retrying is not treated as a defect.
4. **A controlled 502, 503, or 504 with no alternative response is Degraded for Graceful Degradation and Pass for Dependency Failure.** A 2xx while the dependency is down is Pass for both; a plain 500 is Fail for Graceful Degradation and Degraded for Dependency Failure; no response is Fail for both.
5. **Slow Drip needs a body of at least 64 KB.** A smaller body has left the target before the first pause, so the finding is Inconclusive.
6. **Authentication Expiry answered with a 2xx is Critical**, the only Fail above High, because it is the only rule where the failure exposes data.

**Decided on 2026-11-25** for 5xx Storm, 429 Throttle, Malformed JSON, and Empty Response in the dependency path (NEI-52, NEI-55). Each also sends its recovery request through the baseline comparison, and a baseline that did not succeed makes it Inconclusive.

7. **5xx Storm reuses the Dependency failure rules.** The simulator answers the first `count` calls with the configured status and lets later ones through. Retry is judged by decisions 2 and 3, and Graceful Degradation by decision 4, on the target's answer. No Dependency Failure finding: the dependency was failing, not unreachable. When every call missed the probability draw, so no answer failed, both are Not Applicable.
8. **429 Throttle checks that `Retry-After` is honoured.** The simulator answers the first call with 429 and `Retry-After`. More than 5 calls to one operation is Fail (retry storm); a 5xx other than 502, 503, or 504, or no response, is Fail; calling the throttled operation again sooner than `Retry-After` is Degraded; anything else is Pass, including not calling it again. The runner waits out `Retry-After` before the recovery request (since 14 December 2026), so a target that honours it isn't still waiting when the next scenario's fault arrives.
9. **A broken dependency answer must be checked.** For Malformed JSON and Empty Response the simulator forwards each call and corrupts or empties the answer. A 2xx, 502, 503, or 504 is Pass; a 3xx or 4xx is Degraded; any other 5xx, or no response, is Fail. When the fault changed none of the answers, it is Not Applicable. Not proven: whether broken data reached the target's answer or its stored state.

**Decided on 2026-11-27** for circuit-breaker evidence (section 25, item 3).

10. **Circuit breaker, from several requests while the dependency is down.** Dependency failure gets an optional `requests` parameter (1 to 20; left out, as in every scenario stored before it, it means 1, so existing projects and past runs are unchanged; generated scenarios get 5). The runner sends that many requests one after another while the simulator cuts the dependency, each with its own call log. A request after the first that is answered without any dependency call is the breaker opening. An open breaker also turns away the first request after the fault, so the runner repeats the recovery request every 5 s for up to 60 s (not after a baseline that did not succeed, which gets no breaker finding) until the target answers normally (without a baseline, with any status below 500), and the evaluator judges the last one; this also keeps a breaker from being still open in the next scenario. The Circuit Breaker finding counts in the Dependency Failure category (section 14.2 keeps circuit breaking an evidence signal, not a category): opened and closed again is Pass; opened and still failing after 60 s is Degraded; no request without a call is Inconclusive, like decision 3, because the breaker's threshold may be above the number of requests. Once a breaker opened, recovery is the Circuit Breaker finding's alone: the isolation finding keeps the faulted request's verdict instead of being lowered to Not Recovered, so a breaker stuck open gives one Degraded finding and one recommendation, not also a Fail. Not proven: the threshold and the open period.

**Decided on 2026-11-28** for the direct-request faults (section 25, item 8).

11. **Latency follows decision 1; Timeout / Drop and Duplicate Request keep their rules.** Latency only delays the runner's request before sending it, so the target never meets the fault: Fail when the target's own answer broke, Inconclusive otherwise, never Pass. Timeout / Drop compares the request after the held or dropped one with the baseline: answered normally is Pass; a body cut short, or slower than three times the baseline and by more than one second, is Degraded; a 5xx, no response, or a 4xx after a successful baseline is Fail; a failed baseline, or a 4xx with no baseline, is Inconclusive. The same comparison judges every fault's recovery request. The one-second margin keeps fast endpoints from turning Degraded on jitter. A read sends three baseline samples and is compared with the slowest; so does a write when the target has a reset request, and otherwise it sends one (open decision 19). Duplicate Request keeps the rules in `FeaturesFlow.md` 2.18. Given up: Latency no longer scores in Timeout, where it used to give every healthy target a Pass; a Latency in the dependency path, with the simulator delaying the dependency's answer, would test the target's own timeouts and is not built.

---

# 13. Developer-Defined Invariants

Built-in rules cannot infer business-specific correctness. V1 supports **simple, structured invariants** attached to a scenario.

- An invariant is a small JSON assertion (`type` plus `params`) configured in the UI, not free text and not an expression language.
- Invariants are evaluated by the evaluator against recorded observations. An optional read-back (verification) request can check resulting state.
- A violated invariant makes the finding **Fail**. Results are stored with evidence and appear in the report.
- Examples: a duplicate order request creates at most one order; repeating the same payment idempotency key yields at most one transaction; inventory never goes negative; the status code is one of an allowed set.
- **Assertion types (final for V1, decided 2 December 2026):** status code in a set; response field equals a value; response field not below a value; record count after duplicate requests at most N; maximum duration in milliseconds; required header present. The read-back is one GET whose path may use `{{request.body.<field>}}` templates; a record count counts a top-level array, or the only array in a top-level object. See section 26.

---

# 14. Resilience Score

## 14.1 Range and principles

Overall **Resilience Score: 0–100**, deterministic, explainable, and traceable to findings, evidence, categories, and weights. It is comparable across runs under defined, repeatable conditions. It is **not** a reliability certification, and passing all executed scenarios does not prove the API has no resilience defects.

## 14.2 Categories and weights (locked, scoring version 1.0)

| Category | Weight |
|---|---:|
| Timeout Handling | 20% |
| Retry Behavior | 15% |
| Graceful Degradation | 15% |
| Rate-Limit Handling | 10% |
| Idempotency | 10% |
| Authentication Failure Handling | 10% |
| Response Validation | 10% |
| Dependency-Failure Handling | 10% |
| **Total** | **100%** |

The weights are fixed and recorded before evaluation as scoring version `1.0` (stored on every run). Circuit-breaker and fallback behavior are evidence signals feeding the categories above, not separately scored categories. Earlier weight sets (the original proposal, the reconciled-requirements example, and the prototype) are superseded.

## 14.3 How the score is computed

1. Each **finding** is tagged with one category. A scenario can produce several findings (for example a 5xx Storm can yield a Retry finding and a Graceful Degradation finding).
2. Findings are scored by outcome: Pass = 100, Degraded = 50, Fail = 0. These points are locked with the weights as part of scoring version `1.0`.
3. A **category score** is the mean of its scored findings, so many easy scenarios in one category cannot dominate the overall score. Category weights, not scenario counts, set influence.
4. **Not Applicable** and **Inconclusive** findings are excluded from scoring.
5. A category with no scored findings is omitted and its weight is redistributed proportionally across the remaining categories.
6. The **overall score** is the weighted mean of the scored categories.
7. Every report shows **evidence coverage** (scored findings versus total, including Inconclusive) so a high score from thin evidence is visible.
8. Endpoint scores use the same method restricted to one endpoint.
9. Only a run whose every scenario ran (status Completed) gets a stored score. Partially completed, failed, and cancelled runs are not scored, so they do not enter the score trend. Their results page and run history show them as not scored (no category breakdown, endpoint scores, or evidence coverage) instead of working out a provisional score; the scores shown always come from what the backend stored. Not Applicable findings count toward neither the score nor evidence coverage.

Severity does not change the score; the results page and the report show the failed and degraded findings per severity beside it. Baselines decide whether a fault's effect can be judged and what counts as slow (section 12.3, decision 11). Both decided 2 December 2026 (section 26).

## 14.4 Validation

The score must be repeatable, sensitive to the defects it claims to measure, and explainable by the raw observations behind it (open decision 12, decided 30 November 2026).

1. **Repeatability.** The same scenarios with the same configuration against a target that behaves the same give the same score, evidence coverage, category scores, and finding outcomes. Checked by the integration test `Repeated_runs_against_the_same_target_get_the_same_score`: three runs against a deterministic local target. Against a real test target, the timing rules (section 12.3, decision 11) and the target's own variability can change outcomes between runs, so the evaluation runs each workload at least five times and reports the range of the overall score and which findings changed. A score that moves between identical runs is reported with its spread, not averaged into one number.
2. **Sensitivity.** A target that handles one fault worse scores lower, in that fault's category only, and the drop traces to the findings that changed. Checked by `A_target_that_breaks_after_a_dropped_request_scores_lower_in_timeout_only`: one recovery request answered with 500 instead of a success moves Timeout from 100 to 50 and leaves the other categories unchanged. The evaluation seeds known defects into the test target one at a time (for example an endpoint that fails after a dropped connection, or one that accepts an expired credential) and confirms each lowers the expected category.
3. **Relation to raw metrics.** Each run keeps its observations: status codes, durations, and errors per request. The evaluation reports the score next to the error rate and latency of the faulted and recovery requests of the same runs, and explains every run where they disagree, for example an Inconclusive finding beside a slow response.

The authorized test environment and the workloads the evaluation uses are open decision 18. The seeded-defect workload is the demo API with `DEFECTS` and its `validate_score.py` (14 December 2026, below).

**First results, 2 December 2026 (demo API).** Target: `examples/demo-api` on a local machine, set up as its README says (Authentication Expiry on `GET /reports` set to Forbidden, the quote's Dependency failure enabled through the simulator), request timeout 10 s, the 29 scenarios enabled by default, on a separate database and backend instance.

- *Repeatability:* 5 runs gave 42.31 every time, with evidence coverage 37.93% (11 of 29 findings conclusive), the same category scores, and no finding that changed outcome. A sixth run after the sensitivity runs gave the same. The score is the weighted mean of the scored categories: (Timeout 100 × 20 + Graceful Degradation 0 × 15 + Idempotency 0 × 10 + Authentication Failure 75 × 10 + Dependency Failure 0 × 10) / 65; Retry, Rate Limit and Response Validation had no conclusive finding and were left out.
- *Expected findings:* all four in the demo README came out as listed: `GET /orders/{order_id}` Authentication Expiry Passed, `GET /reports` with the account without access Failed (Critical), Duplicate Request Failed (High), and the quote's Dependency failure Failed (High).
- *Sensitivity:* each weak spot was fixed alone, as the README's sound version describes, and run once. Access check on `/reports`: 46.15, Authentication Failure 75 → 100 only. Timeout and 502 on the rates call: 69.23, Dependency Failure 0 → 100 and Graceful Degradation 0 → 50 (Fallback Failed → Degraded, since a fast 502 is not a fallback), both on the quote only. Replaying the first order for a repeated key: first 50.00, by dropping Idempotency from the score rather than passing it, because two 201 responses couldn't show whether one or two orders existed. After the "Duplicate Request record ids" decision (section 26, 2 December 2026), the same variant scores 57.69: Duplicate Request Passed, Idempotency 0 → 100 only, coverage unchanged. The original demo still scores 42.31.
- *Raw metrics:* the target rejected 0 of 65 requests with 401 or 403 in every run. The 18 Inconclusive findings are the runner-path faults (Latency, Malformed JSON, Empty Response, 5xx Storm) and the Retry and Circuit Breaker signals of the Dependency failure, as the README says.
- *For open decision 10:* the Critical access-control failure moves Authentication Failure from 100 to 75, which costs 3.8 points overall, the same as any one failure in that category.

**Timing variability, 2 December 2026 (demo API with `JITTER_MS=1500`).** The same set-up, with the demo delaying each request by a random 0 to 1.5 s, so it behaves the same except for its response times. 6 runs.

- *Repeatability:* the score ranged from 38.46 to 42.31 (spread 3.85): 42.31 twice, 40.38 once, 38.46 three times. Evidence coverage stayed 37.93% and the category breakdown changed only in Timeout (100 or 87.5) and Authentication Failure (75 or 62.5). 3 of 29 findings changed outcome, each from Passed to Degraded in some runs: Timeout / Drop on `GET /orders/{order_id}` (2 of 6 runs) and on `POST /orders` (1 of 6), and Authentication Expiry on `GET /orders/{order_id}` (1 of 6). Every other finding, including the four the README expects, kept its outcome in all 6 runs.
- *Raw metrics:* the error rate was the same in every run: 0% of 25 baseline requests, 56% of 39 faulted requests (the faults themselves), 0% of 13 recovery requests. Medians were 0.5 to 1.1 s for baseline and 0.7 to 0.9 s for recovery, with baseline p95 1.7 to 2.5 s. So each lower score disagrees with the raw metrics, and each is explained by its Degraded finding: a recovery request of 1.2 to 1.5 s that met the slow rule (section 12.3, decision 11) only because its one baseline sample happened to be fast (140 to 244 ms). All four recoveries were within the target's own normal range.
- *What it shows:* the score is repeatable while the target's timing stays below the slow rule's one-second margin, and under larger variability it reports Degraded for jitter that is not caused by the fault. The cause is the single baseline sample per scenario. Open decision 19 answers it with three samples per read.

**Timing variability with three baseline samples, 5 December 2026 (demo API with `JITTER_MS=1500`).** The same project, scenarios and run settings as the runs above, copied to a new database, with the backend at the open decision 19 change: three baseline samples for a read, judged against the slowest, and one for a write. 6 runs.

- *Repeatability:* 42.31 in all 6 runs, the score without jitter, with evidence coverage 37.93%, the same category scores, and no finding that changed outcome. The spread went from 3.85 to 0.
- *Raw metrics:* the error rate was the same in every run: 0% of 63 baseline requests (19 reads with three samples and 6 writes with one), 56% of 39 faulted requests, 0% of 13 recovery requests. Medians were 0.67 to 0.85 s for baseline and 0.70 to 0.84 s for recovery.
- *Against the first sample alone:* of the 60 recovery requests after a read's fault, 2 would have met the slow rule against the first baseline sample and none met it against the slowest of the three. Of the 18 after a write's fault, one met it against its single sample (1,462 ms against 135 ms), in a 5xx Storm whose finding is Inconclusive because only the runner received the fault.
- *What it shows:* the false Degraded findings on reads are gone. Writes still compare against one sample. With response times spread evenly over 0 to 1.5 s, a recovery meets the slow rule against one sample about 5.6% of the time, and against the slowest of three about 0.3% (both calculated, not measured). That Timeout / Drop on `POST /orders` stayed Passed in these 6 runs, after turning Degraded in 1 of the 6 before, fits that rate (no flip in 6 runs about 71% of the time). The open part of open decision 19 is the write endpoints, as its decision log entry says.

**First target other than the demo, 5 December 2026 (Swagger Petstore v3).** Target: the `swaggerapi/petstore3:unstable` container on a local machine, base URL `http://127.0.0.1:8091/api/v3` (the spec's server URL is relative), on a separate database and backend instance. 19 operations, 83 scenarios enabled by default, request timeout 10 s, concurrency 2, baseline requests on, no reset request (Petstore has none). Petstore keeps its data in memory, declares an API key and OAuth2 but checks neither, and its seeded records were used as test values: a different record for each endpoint, so reads and deletes don't share one, and each POST recreates the record its DELETE removes.

- *Set-up as a first-time user meets it:* with nothing but the spec, 5 runs ended Partially completed and unscored: 48 of 83 scenarios failed because path parameters and two request bodies had no example in the spec, and 3 Authentication Expiry scenarios were Skipped for lack of a credential. With test values for 13 endpoints, the runs were still unscored, because 9 Authentication Expiry scenarios were Skipped. The preflight listed both credentials as not configured, but did not say the run would not be scored. With an API key and a bearer token saved, every run completed.
- *Repeatability:* 5 runs gave 50.00 every time, with evidence coverage 25.30% (21 of 83 findings conclusive), the same category scores (Timeout 100, Idempotency 0, Authentication Failure 0; the other five had no conclusive finding), and no finding that changed outcome. Each run sent 270 requests and took about 47 s.
- *Findings:* 14 Passed (Timeout / Drop: every request after a dropped one was answered normally), 7 Failed, 62 Inconclusive. 5 of the Failed are Authentication Expiry, Critical: Petstore answered a request with an invalid credential with 200, which is true of Petstore. The other 2 are Duplicate Request, High, on `POST /pet/{petId}/uploadImage` and `POST /user/createWithList`: both copies got 500. That is a false positive: the same request sent once also gets 500 (the Timeout scenarios on those endpoints report "The baseline request did not succeed"), because the runner sent no body. A Duplicate Request scenario sends no baseline, and `Evaluator.Duplicates` fails a finding when any copy gets a 5xx, even when no copy was accepted. Without those two, Idempotency has no conclusive finding and the score would be 66.67, so they cost 16.67 points.
- *Raw metrics:* the target rejected 0 of 270 requests with 401 or 403. Medians were 0 to 1 ms in every phase. Of the 62 Inconclusive findings, 35 are the runner-path faults (Latency, Malformed JSON, Empty Response, 5xx Storm), 21 have a baseline that did not succeed, 5 are Duplicate Request with two accepted copies and no read-back, and 1 is a Duplicate Request the target rejected. The 21 baselines failed on 5 endpoints: `GET /pet/findByStatus`, `GET /pet/findByTags` and `POST /pet/{petId}` answer 400 without query parameters the spec marks optional, and Test values do not offer optional query parameters; `POST /pet/{petId}/uploadImage` takes an `application/octet-stream` body, which Test values cannot hold; `POST /user/createWithList` takes an optional JSON body that was not filled in.
- *What it shows:* against a target written by someone else, the score is repeatable (spread 0 over 5 runs) and the Authentication Failure result is right. It also found four things to refine: a Duplicate Request whose every copy fails is judged Failed rather than Inconclusive (since changed, section 26 "Duplicate Request with no copy accepted": 3 more runs then gave 66.67 every time, with coverage 22.89%, Idempotency unscored and no other finding changed); optional query parameters and non-JSON bodies cannot be given test values (form bodies since can, 24 December 2026, and optional query parameters since 27 December 2026; files and other formats still cannot); and the preflight does not warn that a scenario skipped for want of a credential leaves the run unscored (since changed, 7 December 2026: the New Run page warns when a selected scenario will be skipped for a gap in the settings). Sensitivity was not checked on this target, since Petstore's code can't be changed to seed a defect.


**Seeded defects, 14 December 2026 (demo API).** Target: `examples/demo-api`, now with each weak spot a defect that `DEFECTS` turns on or off, and five more, one for each category the original three left out (its README, "Seeded defects"). The sound demo (`DEFECTS=none`) was run, then each defect alone, then the three defaults together, with `validate_score.py` from the same folder: one project, request timeout 10 s, concurrency 1, baseline requests on, the reset request `POST /test/reset` (so writes sent three baseline samples, section 26), the account without access on `GET /reports`, and the quote's 5xx Storm, 429 Throttle (enabled, Retry-After 2 s), Malformed JSON, Empty Response and Dependency failure (enabled) in the dependency path. 27 scenarios per run, on a separate database and backend instance on a local machine.

- *The sound demo:* 100.00 in each of 4 runs (one in the first set, three in the second), with evidence coverage 54.84% and every one of the eight categories scored at 100. Coverage is below 100% because the runner-path faults (Latency, and 5xx Storm, Malformed JSON and Empty Response on the endpoints without a dependency) are Inconclusive by decision 1, and a Dependency failure's Circuit Breaker signal is Inconclusive since the sound quote has no breaker.
- *Each defect alone, against 100.00:*

  | Defect | Score | Category that moved | Finding that changed |
  |---|---:|---|---|
  | `drop-breaks-lookup` | 95.00 | Timeout 100 → 75 | Timeout / Drop on `GET /orders/{order_id}` Passed → Failed |
  | `retry-no-backoff` | 96.25 (3 runs) | Retry 100 → 75 | the quote's 5xx Storm retry signal Passed → Degraded |
  | `ignore-retry-after` | 95.00 | Rate-Limit 100 → 50 | the quote's 429 Throttle Passed → Degraded |
  | `trust-rates-body` | 90.00 | Response Validation 100 → 0 | the quote's Malformed JSON and Empty Response Passed → Failed |
  | `expired-token-accepted` | 92.50 | Authentication Failure 100 → 25 | Authentication Expiry on the three operations that send the expired token Passed → Failed |
  | `reports-access` | 97.50 | Authentication Failure 100 → 75 | Authentication Expiry on `GET /reports` Passed → Failed |
  | `idempotency-crash` | 90.00 | Idempotency 100 → 0 | Duplicate Request on `POST /orders` Passed → Failed |
  | `quote-no-fallback` | 40.00 | Dependency Failure, Graceful Degradation, Rate-Limit, Response Validation and Retry 100 → 0 | every dependency-path finding on the quote Passed → Failed, the 5xx Storm's retry signal included, and the Dependency failure's retry signal Passed → Inconclusive (coverage 51.61%) |
  | the three defaults together | 27.50 | the union of their rows | the union of their rows |

  Every defect lowered the category it was seeded for and no other, except `quote-no-fallback`, which lowered five. That is the defect, not the score: with no timeout, retry or fallback, every fault of the rates service becomes the quote's own 500, a 5xx Storm's included. `validate_score.py` counts only a lower category score as lowered; a category that drops out of the score costs nothing, so it counts as unexpected. The size of each drop is the category weight times the share of that category's findings that changed (section 14.3), so the same kind of defect costs less in a category with more findings: `reports-access` breaks one of four Authentication Failure findings, `expired-token-accepted` three.
- *Found on the way:* in the first run of the sound demo, the quote's Malformed JSON, Empty Response and Dependency failure were Skipped as "not in the path", and the run was not scored. The quote honoured the 429 scenario's Retry-After and left the rates service alone for 2 s, which the next scenarios fell into. The runner now waits out Retry-After after a 429 in the dependency path before its recovery request, as it already did in the runner's path (section 12.3, decision 8). A first version of `retry-no-backoff` retried 10 times; against an unreachable dependency 10 calls of 2 s each outlasted the 10 s request timeout and also failed Dependency Failure and Graceful Degradation, so it now keeps the sound quote's 3 calls and only drops the pauses.
- *What it shows:* the score reacts to a defect in each of the eight categories, in that category only, and the drop traces to the findings that changed. Repeatability held for the sound demo and `retry-no-backoff` (spread 0 over 3 runs each). Not measured here: timing variability (the earlier `JITTER_MS` entries) and a target other than the demo with seeded defects.
---

# 15. Findings, Recommendations, and Reports

## 15.1 Findings

Each finding records: endpoint and method, scenario or fault type, outcome, severity, category and pattern, expected behavior, observed behavior, supporting evidence (attempt and correlation IDs, status codes, timestamps, timing), and the rule-based recommendation.

Example: `POST /orders`, Duplicate Request, **Fail**, **High**. Expected one logical order for the same idempotency key; observed two orders; recommendation: implement server-side idempotency-key validation and persistence.

Raw observations stay separate from derived findings, scores, and recommendations.

## 15.2 Recommendations

Deterministic and rule-based. ChaosLab does not patch source code.

- Immediate repeated retries: bounded retry limits, exponential backoff, jitter.
- 429: respect `Retry-After`, bounded backoff.
- Duplicate side effects: idempotency keys or transactional uniqueness.
- Malformed or empty responses: validate content type and schema, handle explicitly.
- Timeouts: connect, read, and overall timeout budgets with bounded fallback.
- Dependency failures: isolate failures, return controlled degraded responses.
- Authentication failures: fail closed, consistent errors, no protected data.
- Circuit-breaker weaknesses: consider observable circuit-breaker policies.

## 15.3 Dashboard

Run summary (score, total, passed, degraded, failed, inconclusive, N/A or skipped, evidence coverage), category breakdown, finding list, failure timeline, score trend across runs, and recent runs.

## 15.4 Reports

Exportable as **PDF**. Contents: project and target environment (sensitive values redacted), execution details, OpenAPI metadata and version, test configuration, overall and category scores, outcome counts, endpoint-level results, scenarios, expected versus observed behavior with evidence, severity, recommendations, invariant results, failure timeline, comparison with the previous run when available, and warnings and limitations.

## 15.5 History and retesting

Basic run history is in V1 for comparison. Failed or degraded scenarios can be rerun manually. Scheduled retesting is future work.

---

# 16. Safety and Execution Limits

ChaosLab is for **controlled, authorized testing** only:

- APIs the tester owns or has explicit authorization to test.
- Development, QA, staging, dedicated test, or isolated production-mirror environments.
- No uncontrolled disruption of third-party or production infrastructure.

Controls:

- Users are responsible for safe test data and non-production credentials.
- State-changing methods (POST, PUT, PATCH, DELETE) and duplicate-request scenarios require warnings and per-operation exclusion controls.
- **Concurrency:** experiments run **one at a time by default**, so timing measurements stay clean. A user may raise this per run, up to a hard maximum of **five** active experiments. The setting is stored in the run configuration.
- Distinguish target failure, runner failure, and unreachable target (section 10.3).

---

# 17. V1 Limitations and Non-Goals

**Limitations**

1. REST only. No GraphQL, gRPC, WebSockets, or SOAP.
2. Non-production only.
3. No load or stress testing (not comparable to k6 or JMeter).
4. No general race-condition or concurrency testing. Duplicate requests exist only for idempotency evaluation.
5. No security vulnerability scanning, penetration testing, or OWASP-style assessment.
6. No automatic repair of source code.
7. Credentials, token flows, and custom login behavior must be configured by the user.
8. DNS failure is simulated.
9. Internal retry, circuit-breaker, and fallback behavior may be Inconclusive without observable evidence.
10. Business correctness is only checked through developer-defined invariants.
11. Concurrency capped at five simultaneous experiments.
12. CI/CD gating, build thresholds, and pipeline failure rules are deferred.
13. Hosted SaaS, multi-organization workspaces, billing, advanced collaboration, and enterprise administration are deferred.
14. The mobile client is a read-only viewer.

**Non-goals** (unless explicitly promoted): Kubernetes-native chaos, production-wide infrastructure chaos, CPU or memory exhaustion, disk corruption, node or pod termination, cluster network partitioning, browser UI testing, testing of mobile applications, complete distributed tracing, full APM, source-code static analysis, replacing Playwright, Postman, or unit and integration test frameworks.

**Future phases:** more protocols; an explicit advanced dependency-proxy mode; selected concurrency testing; richer tracing; CI/CD integration with score gates; scheduled tests; hosted execution; public signup, organizations, RBAC, billing; enterprise governance, audit, SSO.

---

# 18. Technology Stack

| Layer | Technology | Status |
|---|---|---|
| Frontend | SvelteKit 2, Svelte 5, TypeScript, Tailwind CSS 4, Inter (bundled) | In use |
| Frontend tests | Vitest, Playwright | In use |
| Backend | ASP.NET Core on .NET 10, C# | In use |
| Backend API docs | Microsoft.AspNetCore.OpenApi, Scalar | In use |
| Database | PostgreSQL, Entity Framework Core (Npgsql) | In use |
| Identity | ASP.NET Core Identity with GUID keys (cookie for web, bearer for mobile) | In use |
| Backend tests | Integration tests with a PostgreSQL fixture | In use |
| Containers and deployment | Release image on GHCR with `compose.yaml`; Podman pod (`backend-pod.yaml`) and `Makefile` from source | In use |
| OpenAPI parsing | Microsoft.OpenApi (OpenAPI.NET) | In use |
| HTTP fault injection | In-process injector in the runner's request path | In use |
| Dependency simulation | A backend route that forwards with YARP's `IHttpForwarder` | In use |
| PDF reports | QuestPDF (Community license) | In use |
| Charts | ECharts proposed; the current UI has a custom score ring | **[Open]** |
| CI | GitHub Actions | In use |
| Mobile client | Expo (React Native, TypeScript, Expo Router), sharing the web app's response types | In use |

PostgreSQL is sufficient for V1. Supabase is intentionally not used. A free or low-cost development and deployment path is preferred. Large transient execution streams should not automatically become normalized relational rows.

**Optional infrastructure** (Redis, object storage, a job queue, an observability stack) should be added only when a concrete need appears.

---

# 19. Architecture Style and Backend Modules

ChaosLab V1 is a **modular monolith with separately identifiable execution components**. Reasons: a single developer, a limited implementation period, and the overhead of distributed systems. Clear boundaries still allow later extraction.

Backend HTTP features are organized as **vertical slices** under `Backend/Features/`, one file per query or command, with routes grouped under `/api` in `Program.cs`. `Features/Projects` is the reference slice.

Implemented slices:

```text
Backend/Features
├── Auth          (setup, sign-in, sessions)
├── Users         (accounts, managed by the SuperAdmin)
├── Projects
├── Members       (project roles)
├── ApiSpecs      (OpenAPI import, endpoint discovery, test values)
├── Environments  (target and credentials)
├── Scenarios     (generation, selection, invariants)
├── TestRuns      (run executor, fault injector, dependency simulator, evaluation, scoring)
├── Findings
└── Reports       (PDF)
```

The fault injector is a module inside the backend, to be split into its own project only when technically justified.

---

# 20. Data Model

## 20.1 Current state

Twenty-one tables are mapped in EF Core with an initial migration: the 7 ASP.NET Identity tables and 14 domain tables.

```text
Identity: AspNetUsers (User), AspNetRoles, AspNetUserRoles, AspNetRoleClaims,
          AspNetUserClaims, AspNetUserLogins, AspNetUserTokens
Domain:   Projects, ProjectMembers, ApiSpecs, ApiEndpoints, ApiEnvironments,
          AuthProfiles, ChaosScenarios, TestRuns, ScenarioExecutions,
          HttpObservations, ResilienceFindings, EndpointResults,
          Recommendations, Reports
```

Notable decisions already in the code:

- GUID keys. `User` extends `IdentityUser<Guid>` (username comes from Identity) with first name, last name, display name, `MustChangePassword`, and soft-delete fields.
- Project membership roles `Owner`, `Editor`, `Viewer`; removal is recorded rather than the row being destroyed.
- `ScenarioExecution` snapshots scenario type, parameters, and invariant at execution time.
- `ResilienceFinding` records pattern, outcome, summary, and JSONB evidence, and is separate from raw `HttpObservation` rows.
- `TestRun` stores a `ScoringVersion` (currently `"1.0"`), run configuration (JSONB), status, counts, and score.
- Auth profiles keep non-secret configuration separate from encrypted secret data.
- PDF bytes are stored outside relational rows; the database holds a storage reference.

## 20.2 Planned schema changes (to match the decisions in this document)

1. **Outcomes:** done. **NotApplicable** and **Degraded** are in both `ScenarioOutcome` and `ResilienceFindingOutcome`.
2. **Category scores:** done, without a child table (decision of 1 December 2026, "Endpoint score columns"). `TestRun` stores its category breakdown in `CategoryScores` (jsonb) next to `EvidenceCoverage`. `EndpointResult` keeps the endpoint score in `OverallScore` and its category scores in `Evidence`; its five fixed pattern score columns and `Grade` are removed.
3. **Categories and patterns:** done. `ResilienceFinding` stores its scoring category (`Category`, one of the eight) next to its pattern, and `ResiliencePattern` gained RateLimit, AuthenticationFailure, ResponseValidation, and DependencyFailure. CircuitBreaker and Fallback stay evidence signals.
4. **Invariants:** done. `ChaosScenario.Invariants` holds the structured assertions (`jsonb` list of `type`, `params` and an optional read-back), `ScenarioExecution.Invariants` keeps the snapshot, and the results are finding evidence. The free-text `DeveloperInvariant` is gone.
5. **Failure classes:** done (5 December 2026). The three failure kinds in section 10.3 are told apart by the scenario execution, with a recorded reason: the target's failure is a Completed execution with Fail or Degraded findings, a runner failure is Failed ("The runner hit an internal error…", retried up to the run's runner retries; a request that could not be built and a reset request that failed are Failed too), and an unreachable target is Skipped ("The target was unreachable: …"). `ObservationOutcomeType.ProxyError`, which nothing ever recorded, is removed rather than renamed.
6. **Observation source:** document that observations can come from direct execution or the injector, not only a proxy.
7. **Deletion rules:** keep historical test evidence protected from accidental cascade deletion.
8. **Concurrency:** record the chosen concurrency in the run configuration.

---

# 21. Repository Layout (actual)

```text
chaos/
├── Backend/                 # ASP.NET Core (.NET 10) API
│   ├── Domain/              # Entities, Enums
│   ├── Features/            # Vertical slices (section 19)
│   ├── Infrastructure/      # Data (DbContext, migrations), Identity
│   ├── Dockerfile, .env.*.example
├── Backend.Tests/           # Integration tests (PostgreSQL fixture)
├── Frontend/                # SvelteKit app
│   └── src/routes/          # (auth): install, login, setup; (app): overview, projects, team
├── Mobile/                  # Expo app, read-only results viewer
├── Website/                 # Landing page and docs, deployed to GitHub Pages
├── examples/demo-api/       # FastAPI demo target with seedable defects
├── k6/                      # Happy-path test
├── docs/                    # Implementation walkthrough and system reference (HTML)
├── .github/workflows/       # ci.yml, release.yml, website.yml
├── compose.yaml             # Release image with PostgreSQL
├── Makefile                 # build, up, down, dev-be, dev-fe, migrate, ...
├── backend-pod.yaml, secret.yaml.example   # Podman pod
├── CHANGELOG.md, GLOSSARY.md, FeaturesFlow.md, README.md
```

This replaces the earlier proposed `apps/`, `services/chaos-runner/`, `packages/`, `docs/`, and `infrastructure/` structure. New directories are added only when matching code exists. The fault injector begins inside `Backend` (section 19).

---

# 22. Team Structure

Solo: Neil Jhonreise Vallecer owns the whole project: architecture, backend and frontend, the chaos engine, tests, documentation, and the capstone presentation. Adviser: Mr. Donald M. Francisco.

Plans and scope are sized for a single developer.

---

# 23. Current Project Status

Updated from the repository on 29 December 2026. Releases and their changes are in `CHANGELOG.md`.

**Phase:** the V1 pipeline (`Import → Discover → Generate → Execute → Observe → Evaluate → Report`) is built end to end, and every process in `FeaturesFlow.md` is tagged **[Done]**. The full pipeline has been run by hand against the demo API. What remains is refinement, the score validation in section 14.4, and the open decisions in section 25.

**Implemented** (each process is described in `FeaturesFlow.md` section 2)

- Installation: a release image on GHCR (amd64 and arm64) run with `compose.yaml`, an install script, or from source with the Podman pod. The one-time setup link creates the SuperAdmin, who creates and manages the other accounts.
- Authentication: login by username or email, cookie sessions for the web app, bearer and refresh tokens for API clients, lockout, required password change, logout.
- Projects: create, list, detail, and members with the Owner, Editor, and Viewer roles.
- Target: base URL and environment kind, connectivity check, custom headers, encrypted target credentials with optional expired and no-access credentials for Authentication Expiry, a reset request for stateful endpoints, and a dependency simulator whose token can be replaced.
- OpenAPI: import by paste, upload, or URL, and updating an imported spec. Endpoints can be discovered, included or excluded, and marked as not to be tested, with saved test values per endpoint. Request bodies can be JSON or forms.
- Scenarios: generated for the primitives in section 6 and for duplicate requests, reviewed before a run, with developer invariants and read-back requests.
- Runs: configuration with concurrency up to five and confirmation of state-changing scenarios, a queued executor with baseline requests, the fault injector and dependency simulator, cancellation, and observation capture.
- Results: findings with an outcome and severity (thresholds in section 12.3), the Resilience Score (scoring version 1.0) with category scores and evidence coverage, recommendations, the failure timeline, run history with run comparison and "Rerun failed", and PDF reports.
- Clients: the SvelteKit web app, and the Expo mobile app, which only views results.
- Public site: landing page and docs in `Website/`, deployed to GitHub Pages.
- Demo API: `examples/demo-api/`, a FastAPI service with deliberate weak spots, to run a first test against.
- Tests and CI: backend integration tests against PostgreSQL in Testcontainers; frontend unit tests, and Playwright E2E tests against a mocked API. Every push to `develop` and every pull request into it runs them all, with the mobile app's type check, lint and tests (`ci.yml`). A version tag runs the backend tests and the frontend check and unit tests again before the image is published. Changes to `Website/` deploy the site.

The earlier standalone HTML prototype only demonstrates the workflow. Its outcomes are simulated, and the evidence that the engine works is the implementation above.

---

# 24. Development Priority

Order followed:

```text
 1. Project setup                       (done)
 2. Database foundation                 (done)
 3. Instance setup, login, projects     (done)
 4. OpenAPI importer                    (done)
 5. Endpoint discovery                  (done)
 6. Environment and credential configuration (done)
 7. Basic test runner (direct execution) (done)
 8. Fault injection proof of concept    (done)
 9. Scenario generation                 (done)
10. Execution persistence               (done)
11. Observation collection              (done)
12. Evaluation engine and invariants    (done)
13. Resilience scoring (scoring version 1.0) (done)
14. Result dashboard                    (done)
15. Recommendations                     (done)
16. PDF reports                         (done)
17. Mobile read-only viewer             (done)
18. Refinement and testing              (in progress)
```

The first end-to-end milestone (upload a spec, run one latency scenario through ChaosLab, display its result) was reached before the remaining primitives were added to the same pipeline. The score was built only after observations were reliable.

**Next:**

1. Validate the score as section 14.4 describes: repeated runs and seeded defects against an authorized test environment (open decision 18). Results against the demo API are in section 14.4 (2 December 2026): repeatable, and each fixed weak spot raises only its own category; with 0 to 1.5 s of random response time the score spread by 3.85 points through false Degraded findings from a single baseline sample, and by 0 after open decision 19's three samples per read (5 December 2026); writes still compare against one sample. Against Swagger Petstore v3, the first target other than the demo (5 December 2026), the score was repeatable (50.00 in 5 runs) and the run found four things to refine, listed at the end of its entry in section 14.4. Seeded defects (14 December 2026): the demo API now has one defect per category that `DEFECTS` turns on, and each lowered its own category only, against 100.00 for the sound demo; writes with a reset request send three baseline samples. Still to do: the usability tasks of open decision 18.
2. ~~Settle the open decisions the code already answers: per-outcome points (9), severity caps (10), and the invariant types (11).~~ Decided 2 December 2026 (section 26).
3. Refinement found by running the pipeline against real targets.

---

# 25. Open Decisions

**Architecture and testing semantics**

1. Confirm section 10.2 (what is under test and where the injector sits for each primitive) after a proof of concept.
2. Prove feasibility of true timeout/drop, connection reset, slow-drip, and dependency-resolution simulation.
3. Define how client retries, backoff, circuit breakers, and fallbacks are observed, and when they are reported Inconclusive. Decided for the target's own calls to a dependency (section 12.3, decisions 2 to 4 and 10); still open for retries and breakers inside a separate consuming client.

**Scenarios and data**

4. ~~How valid request bodies and test data are obtained when OpenAPI examples are incomplete.~~ Decided 24 November 2026: saved test values per endpoint (section 26).
5. ~~How stateful endpoints are prepared, cleaned up, and safely rerun.~~ Decided 1 December 2026: a reset request on the target and writes run last (section 26).
6. Final applicability rules per endpoint and fault.
7. Exact duplicate-request behavior and safety conditions.

**Evaluation and scoring**

8. ~~Thresholds separating Pass, Degraded, and Fail per pattern.~~ Decided: the injector's and the simulator's faults on 16 and 25 November 2026, the direct-request faults on 28 November 2026 (section 12.3).
9. ~~Confirm per-outcome points (Pass 100, Degraded 50, Fail 0).~~ Decided 2 December 2026: confirmed (section 26).
10. ~~Whether severity caps the score; how baselines affect evaluation.~~ Decided 2 December 2026: severity stays out of the score and is shown beside it; baselines as section 12.3 decision 11 has them (section 26).
11. ~~Final list of invariant assertion types and the read-back mechanism.~~ Decided 2 December 2026: the six types and the read-back as built (sections 13 and 26).
12. ~~Score sensitivity, repeatability, and relation to raw metrics: validation plan.~~ Decided 30 November 2026: section 14.4.

**Product**

13. Decided: the mobile stack is Expo, and the viewer screens are login, overview, projects, account, project, run, and scenario and finding detail.
14. Chart library (ECharts or alternative).
15. Which research questions and methodology wording to use: the original RQ1 assumes proxy-based injection and should be reworded to evaluate the actual V1 injection mechanisms and their reproduction accuracy.

**Security and data**

16. Encrypted secret storage, redaction, retention, and telemetry sanitization details. Report retention decided 30 November 2026: manual deletion only (section 26).

**Research and defense**

17. Verify every academic reference (Owotogbe et al. 2024, Yang et al. 2024, Aktas et al. 2025 need full bibliographic entries).
18. Define the authorized test environment, repeatable workloads, and usability tasks for evaluation. Seeded-defect workload built 14 December 2026: the demo API with `DEFECTS` and `validate_score.py` (section 14.4); the usability tasks are still open.
19. ~~How the slow rule copes with a target whose response times vary.~~ Decided 2 December 2026: three baseline samples for a read, judged against the slowest; on 14 December 2026, for a write too when the target has a reset request (section 26).

---

# 26. Decision Log

Decisions confirmed on 8 November 2026:

| Topic | Decision |
|---|---|
| Architecture | Direct-first baseline with a supporting proxy or simulator; per-primitive placement documented in 10.2 and validated by proof of concept. |
| Result model | Pass, Degraded, Fail, Inconclusive, N/A, with Info/Low/Medium/High/Critical severity. |
| Invariants | In V1, as structured assertions (type plus params) configured in the UI. |
| Score weights | Eight categories locked as scoring version 1.0 (section 14.2). |
| Inconclusive and N/A | Excluded from scoring; evidence coverage reported; empty categories omitted with weight redistributed. |
| Category storage | Category-score child table instead of fixed columns. |
| Concurrency | One experiment at a time by default; configurable up to five. |
| Mobile | Read-only viewer in V1; web is the full client. |
| Repository layout | Documentation follows the actual repo layout (`Backend/`, `Backend.Tests/`, `Frontend/`). |
| Instance setup | One-hour setup link with fragment token; username supplied at setup; no default credentials. |

Decisions confirmed on 21 November 2026:

| Topic | Decision |
|---|---|
| License | The community version is AGPL-3.0, so a hosted copy must publish its changes while the copyright holders keep the right to run a commercial managed service. Rejected: MIT/Apache-2.0 (lets anyone resell it as a hosted service) and BSL/FSL/ELv2 (not OSI open source). Before publishing the `LICENSE`: the school's capstone IP rules are checked (the project is solo; every commit has one author), outside contributions require a CLA, and QuestPDF's Community license limits are checked for self-hosters and the managed service. |
| Distribution | Two install paths: a release image (backend plus built frontend) on GHCR for amd64 and arm64, run with a root `compose.yaml` and PostgreSQL; and from source with `make up`. Version tags publish the image and move `latest`. Secrets come from a generated `.env` (by a documented command or `install.sh`, which never overwrites an existing one). See FeaturesFlow 2.0. |
| Migrations | Applied at startup when `Database__MigrateOnStartup=true` (on in `compose.yaml` and the dev pod, off for the local backend), replacing "not applied at startup" so an image install needs no SDK. `make migrate` stays for development. |
| Frontend deployment | `adapter-static` with an `index.html` fallback, served by the backend on one origin, so the HttpOnly cookie keeps working without a proxy. Vite's dev proxy is unchanged. |
| Public site | A separate SvelteKit static site in `Website/` on GitHub Pages, not a route in the app, so instances never serve marketing. Landing page plus five docs pages; published only after the `LICENSE` is committed; may launch before the release image with from-source steps. |

Decisions confirmed on 24 November 2026:

| Topic | Decision |
|---|---|
| Test values (open decision 4) | Owners and editors save test values per endpoint on the endpoint list: path, query and required header parameters, and a JSON request body. Viewers can read them. A "Draft from schema" button fills the body editor from the body's schema (required properties, types, enums, formats); the user reviews and saves it, and a draft is never sent unsaved. The runner sends a saved value first, then the spec's example, `const`, default, first OpenAPI 3.1 `examples` item or enum value. A number or boolean is sent as text where the schema only allows text, because YAML reads an unquoted `6004` as a number. A body without one of these is built from its schema when the spec has such a value for every required property. An optional body is sent the same way when a value is saved or the spec has values for it, and left out otherwise. When a required value has none of these, the scenario fails as before, and the failure points to the endpoint list. Nothing is guessed at run time, because ChaosLab sends real writes. Values carry over to the same path and method on re-import, and each run keeps a snapshot of the values it was created with. They are not credentials and are stored in plain text; authentication stays in the environment's encrypted credentials. A required `Idempotency-Key` header needs no value, since the runner sends its own. An optional query parameter (NEI-113) is sent only when a value is saved for it: its spec example is shown but not sent, so existing projects' runs stay comparable, and leaving it empty never blocks a scenario or causes a warning. Optional headers and cookie parameters are not sent. Import warns about included endpoints that still can't be filled. Rejected: generating missing values at run time with no user step (guessed values often fail validation, and writes go out unreviewed), and saved values without a schema draft (too much typing for large specs). |

Decisions confirmed on 25 November 2026:

| Topic | Decision |
|---|---|
| Fault placement setting (NEI-52) | 5xx Storm, 429 Throttle, Malformed JSON, and Empty Response get an optional `path` parameter, `runner` or `dependency`. Left out, as in every scenario stored before it, it means `runner`, so existing projects and past runs are unchanged. In the dependency path the simulator applies the fault, these scenarios run alone like Dependency failure, and they are judged by section 12.3, decisions 7 to 9. Rejected: separate scenario types for the dependency path (four new types, generator rules, and labels for the same faults). |

Decisions confirmed on 27 November 2026:

| Topic | Decision |
|---|---|
| Circuit-breaker evidence | Dependency failure gets an optional `requests` parameter (1 by default, 5 for generated scenarios) and sends that many requests while the dependency is down; a later request answered without a dependency call is a breaker opening. The Circuit Breaker finding counts in Dependency Failure; never opening is Inconclusive, not Degraded. Thresholds in section 12.3, decision 10. Rejected: a separate Circuit breaker scenario type (a new type, generator rule, labels and UI for the same fault). |

Decisions confirmed on 28 November 2026:

| Topic | Decision |
|---|---|
| Breaker stuck open counts once (open decision 19) | Once a Dependency failure's breaker opened, the isolation finding is judged on the faulted request alone and recovery is left to the Circuit Breaker finding (section 12.3, decision 10). Rejected: keeping both findings, which scored one cause twice (Fail and Degraded) with two recommendations, and making Breaker Stuck Open a Fail. |
| Direct-request thresholds (open decision 8) | Latency, which only delays the runner's own request, is judged like the other faults only the runner sees: Fail or Inconclusive, never Pass. The slow rule (three times the baseline and more than one second) and the Timeout / Drop and Duplicate Request rules are confirmed as they were (section 12.3, decision 11). Rejected: keeping Latency's Pass, which every healthy target got without being tested, and a stricter slow rule (twice the baseline and 500 ms), which flags noisy test environments. |

Decisions confirmed on 30 November 2026:

| Topic | Decision |
|---|---|
| Report retention (open decision 16) | PDF reports are kept until an owner or editor deletes a version from the run results page; nothing deletes them automatically. Reports are generated only on request, so storage grows slowly, and an automatic rule could remove a version someone still needs as evidence. Revisit when report storage becomes a problem in a real install. Rejected for V1: keeping the latest N versions per run, and deleting reports after a set number of days. |
| Score validation (open decision 12) | Repeatability, sensitivity, and the relation to raw metrics are checked as in section 14.4: two integration tests against a deterministic local target, and in the evaluation, repeated runs (at least five per workload) with the score's spread reported, defects seeded one at a time, and the score shown beside error rate and latency. Rejected: averaging repeated runs into one score, which hides an unstable result. |

Decisions confirmed on 1 December 2026:

| Topic | Decision |
|---|---|
| QuestPDF license (NEI-65) | Read against QuestPDF's license terms, version 3.0, effective 6 July 2026. ChaosLab stays on the Community License as an open-source project under an OSI-approved license. A self-hosting organisation whose own code never calls QuestPDF is a transitive user and is covered at any revenue, except that publicly traded companies and government agencies are excluded regardless of revenue. Those, and anyone who writes their own code against QuestPDF, need a QuestPDF license; the installation docs say so. A paid managed service is ordinary commercial use (PDF reports are one feature, not a competing PDF service), so it needs a paid license once the organisation running it has USD 1,000,000 or more in annual gross revenue or is publicly traded, with a 90-day transition period; it must not rely on the open-source category, which excludes projects structured to let a commercial entity avoid fees. No attribution is required. QuestPDF's own notices must not be removed. Revisit when the terms change or before launching a managed service. |
| Stateful endpoints (open decision 5, NEI-76) | ChaosLab doesn't create or clean up data itself. The target may have a **reset request** (a method and a path on the target, such as `POST /test/reset`) that puts its test data back; global headers scoped to that operation go with it. The runner sends it before the run, and before each step of a POST, PUT, PATCH or DELETE scenario: the baseline, the fault, and each recovery request. A scenario repeats one request, so without this a DELETE's own baseline removes the record and its later requests get 404, and a write to a unique field gets 409 the second time. When the baseline still succeeds, the evaluator reads the later failure as Failed; when an earlier scenario already removed the record, the baseline fails too and the result is Inconclusive. Both are wrong. The copies of a Duplicate Request, the retries of a 5xx Storm and the requests of a Dependency failure burst stay one step, since they are meant to act on the same data or the same outage, and read-backs are never reset first. State-changing scenarios run after all others, DELETE last, one at a time, so a reset never pulls data from under a scenario running beside it. A reset that fails before the run fails the run, and one that fails before the baseline or the fault fails that scenario. One that fails after the fault may be the fault's doing, so the recovery request is still sent and judged, and carries the failed reset as evidence; otherwise a target the fault broke would leave the run unscored instead of scoring low. The reset should restore data only, not the target's resilience state. Without a reset request, only the order applies, and the run setup says that DELETE and unique-field writes can then fail on their own. Rejected for V1: setup and teardown requests that create a record and pass its id along (the full fix, but it needs response extraction, setup UI and per-run state; a future phase), resetting only once per scenario (keeps the false failures), and dropping the baseline for writes (turns them Inconclusive and loses the latency comparison). |
| Endpoint score columns (NEI-51) | `EndpointResult` drops its five pattern score columns (Retry, Timeout, Circuit breaker, Fallback, Idempotency) and `Grade`. They come from the first domain model, before the eight categories were locked (section 14.2): circuit breaker and fallback are evidence signals there, not categories, and five of the eight categories had no column. Since the Resilience Score (NEI-31) nothing writes or reads them, and nothing ever wrote `Grade`. An endpoint keeps its score in `OverallScore` and its category scores in `Evidence` (jsonb), as NEI-31 decided. The child table planned in section 20.2 (one row per endpoint result and category) is not built: nothing reads per-endpoint category scores yet, so it would only move unused data. Revisit when a page shows an endpoint's category breakdown. Dropping the columns loses whatever old rows held in them; nothing reads them, and the migration's Down step restores the columns empty. |
| Expired and forbidden credentials (NEI-49) | The tester supplies them: ChaosLab can't make an expired token from outside, and a forbidden request needs a real account that lacks access. Each stored credential can have two optional extras of its own type, encrypted like it: an **expired** token or key (not for Basic, which has no expired form) and the credential of an **account without access** (for Basic, a username and password). Authentication Expiry sends them in place of the credential on the faulted request only. With several schemes sent together, a scheme without the extra keeps its own credential, since usually only the user's token differs. Without an expired one, an invalid credential still stands in and the finding says what wasn't proven; without a forbidden one, forbidden scenarios are skipped with a reason. An account without access that gets a 2xx is a Critical failure with its own recommendation (check access on every operation), apart from a request answered without a credential. Changing the credential's type, or moving the target to another host, drops the extras with the secret. The extras aren't validated against the target. Rejected: a separate low-privilege credential per environment (it would not say which scheme it replaces) and a second credential row per scheme (every query over credentials would have to tell the rows apart). |

Decisions confirmed on 2 December 2026:

| Topic | Decision |
|---|---|
| Public site host (NEI-63) | GitHub Pages stays the official site, and `https://neil-urk12.github.io/ChaosLab/install.sh` stays the install script's address. The same build may also be deployed to Cloudflare Workers as static assets, as a second copy; it must be built without `BASE_PATH`, because the Pages build's `/ChaosLab` base breaks when served from the root. The site moves to Cloudflare only once the project has its own domain, so the install command changes once, to an address that won't change again. |
| Duplicate Request record ids | When several copies with the same idempotency key are accepted, the evaluator compares the top-level `id` of each stored response body: the same `id` in every copy is Pass, since the target replayed the first result, and different ids are Degraded, since it likely created a record per copy. Not Fail, because some APIs put a request id at the top level, which differs even on a correct replay; a record-count invariant decides it either way. With an `id` missing from any accepted copy, or a body that isn't complete JSON (stored bodies stop at 16 KB), the finding stays Inconclusive and a record-count invariant still decides it. Copies without a key are not compared, because a record per copy is what the client asked for. Found by the score validation (section 14.4): a target that replays, which the IETF Idempotency-Key draft recommends, could only be Inconclusive, while one that rejects the repeat with 409 passed. Rejected: a read-back on the demo API that counts orders by item, because the run's other POST scenarios and earlier runs create orders with the same body, and read-back paths can't use the idempotency key. Not done yet: an id path for targets that nest the id or name it otherwise. |
| Duplicate Request with no copy accepted (5 December 2026) | When no copy is accepted, the finding is Inconclusive whether the copies got 4xx, 5xx or no response. Before, any 5xx made it Fail, so a request that fails even when sent once was blamed on the duplication. Duplicate Request sends no baseline, since it would add a record, so the copies alone can't tell the two apart. A 5xx beside an accepted copy is still Fail. Found by the score validation against Petstore (section 14.4): two such false Fail findings cost 16.67 points. Rejected: a baseline for Duplicate Request, which would add a record for a record-count invariant to count. |
| Per-outcome points (open decision 9) | Confirmed as scoring version 1.0 has them: Pass 100, Degraded 50, Fail 0; Inconclusive and Not Applicable are not scored (section 14.3). The score validation (section 14.4) rebuilt every run's score exactly from these points and the weights. Rejected: another value for Degraded, which would need scoring version 1.1 and new validation runs, with no evidence for a better value. |
| Severity and the score (open decision 10) | Severity does not cap, weight or otherwise change the score. The score says how resilient the API is across the eight categories; severity says what to fix first. Mixing them makes the score harder to trace to its findings (section 14.1). The run's results page and its PDF report show the failed and degraded findings per severity beside the score ("1 Critical, 2 High"), counted from the run's findings. Found by the score validation: the demo's Critical access-control failure cost 3.8 points, like any one failure in its category. Rejected: a cap (for example at most 49 with a Critical failure) and severity-weighted points, both needing scoring version 1.1, and the weighting breaking the plain mean per category. |
| Baselines (open decision 10) | As built and in section 12.3 decision 11: baseline requests are on by default, before the fault: three for a read, and for a write three with a reset request or one without (open decision 19). A baseline that fails makes the finding Inconclusive; a request after the fault is slow when it takes more than three times the baseline and over one second longer; a 4xx after a successful baseline is Fail, and without a baseline it is Inconclusive. Duplicate Request sends no baseline. Turning baselines off leaves the slow rule out and judges a 4xx as Inconclusive. Rejected: making baselines mandatory, since nothing has shown a need. |
| Baseline samples (open decision 19) | A read (any method but POST, PUT, PATCH and DELETE) sends three baseline samples; the fault is judged against the slowest, or against one that failed, which makes the finding Inconclusive. One fast sample can no longer make a normal recovery look slow (section 14.4). A write sends three too when the target has a reset request (14 December 2026): the reset runs before each sample, so every one meets the same state and none leaves a record behind. Without a reset a write sends one, since a second sample would meet the record the first created or deleted (a DELETE's would get 404 and make every finding Inconclusive). Rejected: a larger margin, which also hides real slowdowns; a percentile, which needs more samples than three; three samples for every write, for the reason above. Not solved: a write on a target without a reset request keeps one sample and its jitter. |
| Invariant types and read-back (open decision 11) | The six types are final for V1: status code in a set, field equals, field not below, record count after duplicates (at most N), maximum duration, and required header. Each is validated in `ScenarioRules`, edited on the Scenarios page and checked by the evaluator. A read-back is one GET whose path may use `{{request.body.<field>}}`; a record count counts a top-level array or the only array in a top-level object, within the 16 KB stored body. Duplicate Request also compares record ids without any invariant (the "Duplicate Request record ids" decision). Deferred until a target needs them: `{{request.headers.*}}` templates in read-back paths, and configurable paths for the id and the records list. Rejected: JSONPath expressions and read-backs of several requests, beyond the V1 goal. |

Decisions made on 24 December 2026:

| Topic | Decision |
|---|---|
| Form bodies (NEI-112) | A form's test value or spec example is a JSON object of its fields, encoded only when the request is built, so saved values, snapshots, schema drafts and read-back templates work as they do for JSON. JSON is preferred when the spec offers both, then `application/x-www-form-urlencoded`, then `multipart/form-data`. A null field is left out, an array repeats its field, and an object is sent as JSON; the spec's `encoding` is not read. An optional file field is left out, even when the value names one. A Swagger 2.0 form is required when one of its fields is, since 2.0 has no flag for the form itself. A form with a required file, and any other format, still can't be sent, and the import, the specification page and the New Run page say so. |

---

# 27. Positioning, Difference From Other Tools, and Defense Guardrails

**Difference from normal API testing:** traditional testing sends a request and asserts the expected output; ChaosLab understands the API, generates applicable failure scenarios, introduces controlled failures, observes behavior, evaluates resilience, and explains weaknesses.

**Difference from existing tools:** individual tests can be reproduced with Toxiproxy, WireMock, Schemathesis, Playwright, or custom code. ChaosLab's value is automating discovery, scenario applicability, execution, evaluation, scoring, and reporting as one workflow for smaller teams, without requiring infrastructure-level chaos tooling. It may use or integrate with lower-level injection mechanisms.

**Main contribution:** the integration of OpenAPI-driven endpoint and security discovery, scenario applicability analysis, controlled fault injection, runtime behavioral evaluation (built-in rules plus invariants), an explainable score, deterministic recommendations, and exportable reports, in a focused, lower-overhead workflow.

**Do not claim:**

- that ChaosLab invented chaos engineering or fault injection, or is the first or only API resilience tool;
- that "these tests are impossible with existing tools";
- that OpenAPI alone reveals credentials, business rules, dependencies, or runtime behavior;
- that the score is a universal reliability certification;
- that passing every executed scenario proves an API has no resilience defects;
- that ChaosLab can detect any internal retry, circuit breaker, or fallback from a single HTTP response;
- that the library or internal implementation behind observed behavior is known.

---

# 28. Development Principles

- **Keep V1 focused:** a complete vertical slice (`Import → Discover → Generate → Execute → Observe → Evaluate → Report`) beats many unfinished features.
- **Avoid premature microservices:** use module boundaries first.
- **Preserve raw evidence:** every score and recommendation must trace back to recorded observations.
- **Deterministic scoring:** the same observations produce the same score under the same scoring version.
- **Separate evidence from interpretation:** observation, finding, and recommendation are distinct records.
- **Test safely:** especially POST, PUT, PATCH, DELETE, and duplicate-request scenarios.
- **Engineering rule:** does this directly improve ChaosLab's ability to discover, execute, observe, evaluate, or explain API resilience? If not, it probably does not belong in V1.

---

# 29. Current Project Definition

> **ChaosLab is an automated API resilience assurance platform that uses OpenAPI specifications to discover API operations, generates applicable failure scenarios, executes controlled chaos tests against running non-production APIs, observes their response and recovery behavior, and produces explainable resilience scores, findings, recommendations, and reports.**

This document should evolve with the implementation and describe the **actual system being built**, not features that merely sound desirable.
