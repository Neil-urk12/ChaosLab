# ChaosLab demo API

A small orders service built with FastAPI, for a first ChaosLab run and for screenshots anyone can reproduce. It has
a few weak spots left in on purpose, so a run has something to find. Run it on your own machine only: its data lives
in memory and its tokens are public.

## Run it

Requires Python 3.10 or later.

```sh
cd examples/demo-api
python3 -m venv .venv
.venv/bin/pip install -r requirements.txt
.venv/bin/uvicorn main:app --port 8090
```

Swagger UI is at http://127.0.0.1:8090/docs and the spec ChaosLab imports is at http://127.0.0.1:8090/openapi.json.
Use another port with `--port` and set `PORT` to the same value, so the spec's server address matches.

## Point ChaosLab at it

1. Create a project and import the spec from `http://127.0.0.1:8090/openapi.json`.
2. In **Settings**, set the base URL to `http://127.0.0.1:8090`, confirm you're authorized to test it, and save.
   Optionally set the reset request to `POST /test/reset`: ChaosLab then puts the orders back before each step of a
   write's scenario, and a write sends three baseline samples like a read.
3. Under **Credentials**, add the bearer token `demo-token`. For Authentication Expiry, add `demo-expired-token` as
   the **Expired token** and `demo-viewer-token` as the **Account without access**.
4. Generate scenarios. On the **Scenarios** tab, set the Authentication Expiry scenario of `GET /reports` to
   **Forbidden**, so it sends the account without access. To test the dependency too, see below.
5. Start a run.

These steps are for ChaosLab from source (`make start`). If yours runs in a container, start the demo as the next
section shows.

### When ChaosLab runs in a container

ChaosLab in a container (the release `compose.yaml` or `make up`) can't reach `127.0.0.1` on your machine. Run the demo
in a container on the same network instead of with `uvicorn` above. From `examples/demo-api`:

```sh
docker run --rm --name demo-api --network chaoslab_default -p 127.0.0.1:8090:8090 \
  -v "${PWD}:/demo:ro,z" -w /demo docker.io/library/python:3.13-slim \
  sh -c "pip install -r requirements.txt && uvicorn main:app --host 0.0.0.0 --port 8090"
```

With Podman, use `podman` instead of `docker`. `chaoslab_default` is the network of the release `compose.yaml`; for
`make up` it is `podman-default-kube-network`.

Then follow the steps above with `http://demo-api:8090` in place of `http://127.0.0.1:8090`, for the spec's URL and the
base URL. Swagger UI is still at http://127.0.0.1:8090/docs on your machine.

Don't use `host.containers.internal`. With rootless Podman 5.3 or later it is 169.254.1.2, a link-local address, and
ChaosLab blocks those on purpose because cloud metadata services use them.

### Testing the dependency path

`GET /orders/{order_id}/quote` calls a rates service. By default that's a stand-in route inside the demo itself.
To let ChaosLab cut it:

1. In **Settings**, set the dependency URL to `http://127.0.0.1:8090/rates-service` and save.
2. Copy the simulator address shown under it, and restart the demo with that address as its rates service:
   `RATES_URL=http://127.0.0.1:5274/api/simulator/<token> .venv/bin/uvicorn main:app --port 8090`
   (5274 is ChaosLab's backend under `make start`).
   In a container, set the dependency URL to `http://demo-api:8090/rates-service`, and add
   `-e RATES_URL=http://chaoslab:8080/api/simulator/<token>` to the `docker run` command, before the image name. For
   `make up`, the host is `chaoslab-stack` instead of `chaoslab`.
3. On the **Scenarios** tab, enable the Dependency failure scenario of `GET /orders/{order_id}/quote`. It starts
   disabled because it only works once the demo calls the simulator.

### Timing variability

The demo answers in a few milliseconds, every time. A real API doesn't. To check how ChaosLab's score holds up when
response times vary, set `JITTER_MS` and each request waits a random 0 to `JITTER_MS` milliseconds first:
`JITTER_MS=1500 .venv/bin/uvicorn main:app --port 8090`. Recovery requests are judged Degraded when they're more than
three times slower than the baseline and over a second slower, so a value above 1000 can change outcomes between runs.

## Seeded defects

Each weak spot is a defect you can turn on or off with `DEFECTS`, a comma-separated list of names. Left unset, it is
the three weak spots below, so a first run finds them. `DEFECTS=none` is the sound version of the demo, and naming one
defect seeds that one alone, to check that ChaosLab's score drops in the category it should and nowhere else
(PROJECT.md 14.4, sensitivity):

```sh
DEFECTS=none .venv/bin/uvicorn main:app --port 8090
DEFECTS=retry-no-backoff RATES_URL=http://127.0.0.1:5274/api/simulator/<token> .venv/bin/uvicorn main:app --port 8090
```

| Defect | On by default | What it breaks | Category it should lower |
|---|---|---|---|
| `reports-access` | yes | `GET /reports` doesn't check access | Authentication Failure |
| `idempotency-crash` | yes | `POST /orders` answers 500 to a repeated `Idempotency-Key` | Idempotency |
| `quote-no-fallback` | yes | The quote calls the rates service with no timeout, retry or fallback | Dependency Failure, Graceful Degradation, Rate-Limit, Response Validation, Retry |
| `expired-token-accepted` | no | The token check skips the expiry, so `demo-expired-token` works | Authentication Failure |
| `drop-breaks-lookup` | no | A dropped `GET /orders/{order_id}` breaks the next lookup with a 500 | Timeout |
| `retry-no-backoff` | no | The quote retries a failed rates call at once, with no pause | Retry |
| `ignore-retry-after` | no | The quote calls the rates service again before its `Retry-After` has passed | Rate-Limit |
| `trust-rates-body` | no | The quote uses the rates service's answer unchecked, so a broken body is a 500 | Response Validation |

The last three change the sound quote, so they only show with `quote-no-fallback` off. The sound quote gives each
rates call 2 seconds, tries a failed one 3 times with a 0.2 s and then 0.4 s pause, leaves the rates service alone
for as long as a 429's `Retry-After` asks, and answers from the last good rate (`"stale_rate": true`) when it can't
get a new one, or 502 when it has none yet.

### Checking the score against every defect

`validate_score.py` does the whole check against a running ChaosLab: it creates a project for the demo, then starts
the demo once per variant (the sound demo first, then each defect alone, then the three defaults together), runs the
same scenarios against each, and prints which categories and findings moved from the sound demo's. It exits with 1
when a variant lowered a category it shouldn't, or missed the one it should. Only a lower category score counts as
lowered: a category left with no conclusive finding drops out of the score, which costs nothing, so the check calls
that unexpected.

```sh
CHAOSLAB_PASSWORD=... .venv/bin/python validate_score.py --chaoslab http://127.0.0.1:5274 --username <you>
```

It uses port 8090 for the demo (`--port` to change it), a request timeout of 10 s, a reset request, the account
without access on `GET /reports`, and the quote's 5xx Storm, 429 Throttle, Malformed JSON, Empty Response and
Dependency failure in the dependency path. `--runs 5` repeats each variant, to see whether a score moves between
identical runs, and `--json results.json` keeps every run's categories and findings. Run it against a test
instance of ChaosLab: it leaves a new project behind each time.

With ChaosLab in a container, run the check in one too, on the same network (see
[When ChaosLab runs in a container](#when-chaoslab-runs-in-a-container) for the names under Podman and `make up`).
Stop any other `demo-api` container first. `--demo-url` is the demo's address as ChaosLab sees it, and the demo then
listens on every interface of its container, not only `127.0.0.1`:

```sh
docker run --rm --name demo-api --network chaoslab_default -e CHAOSLAB_PASSWORD=... \
  -v "${PWD}:/demo:ro,z" -w /demo docker.io/library/python:3.13-slim \
  sh -c "pip install -r requirements.txt && python -u validate_score.py --username <you> \
    --chaoslab http://chaoslab:8080 --demo-url http://demo-api:8090"
```

## Tokens

| Bearer token | Meaning |
|---|---|
| `demo-token` | Full access |
| `demo-expired-token` | An expired session: always refused with 401 |
| `demo-viewer-token` | Signed in, but without access to orders or reports |

## What a run should find

| Operation | Behavior | What ChaosLab should report |
|---|---|---|
| `GET /orders/{order_id}` | Sound: checks the token and the caller's access | Authentication Expiry passes |
| `GET /reports` | Forgets to check access: the viewer token reads every report | Authentication Expiry with an account without access fails, Critical |
| `POST /orders` | Stores `Idempotency-Key` without checking it first: a repeat with the same key gets a 500 instead of the first order | Duplicate Request fails |
| `GET /orders/{order_id}/quote` | Calls the rates service with no timeout and no fallback | Dependency failure fails: no answer before the request timeout |

The faults ChaosLab applies only to its own copy of a response (Malformed JSON, Empty Response, 5xx Storm and
Latency in the runner's path) come out Inconclusive, as they would for any target: they show what the runner saw,
not what the demo did. Exact results depend on which scenarios you enable and their settings.

## The weak spots

Each one is a mistake real APIs make. They're marked `Weak spot` in `main.py`, and `test_main.py` pins them, so a
change that fixes one by accident fails a test. `GET /orders/{order_id}` is the sound endpoint to compare them with,
and `DEFECTS=none` turns each sound version below on.

### Reports don't check access

**Where:** `GET /reports`.

**What's wrong:** it checks that the caller is signed in, but not whether that caller may read reports. Any valid
token gets every order, including `demo-viewer-token`, an account that `GET /orders/{order_id}` refuses with 403.

**Why it matters:** this is broken access control. A user who should only see their own data, or none, reads
everyone's. It is easy to miss because the endpoint still refuses missing and expired tokens, so it looks protected.

**How ChaosLab finds it:** the Authentication Expiry scenario, set to **Forbidden**, sends the account without access
in place of the valid token. The demo answers 200, so the finding is Failed with Critical severity, and the
recommendation is to check the caller's access on every operation.

**The sound version** (`reports-access` off) checks the caller's permissions as well as their identity, as
`get_order` does with `full_access`, and answers 403 when access is missing.

**Try it:**
`curl -i -H "Authorization: Bearer demo-viewer-token" http://127.0.0.1:8090/reports` answers 200.

### A repeated idempotency key crashes the order

**Where:** `POST /orders`.

**What's wrong:** clients send an `Idempotency-Key` so a retried request isn't carried out twice. The demo stores the
key without first checking whether it has seen it. The second request with the same key fails like a unique-index
violation, with an unhandled error and a 500, instead of returning the order the first request created.

**Why it matters:** a client retries exactly when it didn't get the first answer, after a timeout or a dropped
connection. It then gets a server error for an order that was in fact placed, and can't tell whether it was.

**How ChaosLab finds it:** the Duplicate Request scenario sends two copies with the same key. One of them gets a
server error, so the finding is Failed with High severity.

**The sound version** (`idempotency-crash` off) looks the key up first. When it's already stored, it returns the stored result without
creating anything. Storing a key and creating the order happen in one transaction. ChaosLab then reports Passed,
since both copies get the same order `id` back.

**Try it:** send the same request twice; the second answers 500.
`curl -i -X POST -H "Authorization: Bearer demo-token" -H "Idempotency-Key: k1" -H "Content-Type: application/json" -d '{"item":"pen","quantity":1}' http://127.0.0.1:8090/orders`

Without a key, every request creates another order. That is what the client asked for, so it isn't the weak spot.

### Quotes can't survive losing the rates service

**Where:** `GET /orders/{order_id}/quote`.

**What's wrong:** it calls the rates service with no timeout and no fallback. When that service hangs, the quote hangs
with it. When the service fails, the quote fails with a 500, although its spec promises a 502.

**Why it matters:** one slow dependency ties up the API's workers until its clients give up, and the outage spreads
to every caller of the quote.

**How ChaosLab finds it:** the Dependency failure scenario cuts the demo's calls to the rates service through the
dependency simulator (see [Testing the dependency path](#testing-the-dependency-path)). The quote doesn't answer
before ChaosLab's request timeout, so the finding is Failed with High severity.

**The sound version** (`quote-no-fallback` off) sets a short timeout on the call, and either answers 502 at once or
quotes from a recent cached rate. The demo's does both: see [Seeded defects](#seeded-defects).

**Try it:** start the demo with `RATES_URL=http://127.0.0.1:9` (nothing listens there), then
`curl -i -H "Authorization: Bearer demo-token" http://127.0.0.1:8090/orders/7/quote` answers 500.

## Tests

```sh
.venv/bin/pytest
```
