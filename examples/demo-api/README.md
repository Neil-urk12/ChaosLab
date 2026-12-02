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
3. Under **Credentials**, add the bearer token `demo-token`. For Authentication Expiry, add `demo-expired-token` as
   the **Expired token** and `demo-viewer-token` as the **Account without access**.
4. Generate scenarios. On the **Scenarios** tab, set the Authentication Expiry scenario of `GET /reports` to
   **Forbidden**, so it sends the account without access. To test the dependency too, see below.
5. Start a run.

ChaosLab in a container (the release `compose.yaml` or `make up`) can't reach `127.0.0.1` on your machine. Run
ChaosLab from source with `make start` instead, or use your machine's address as seen from the container, such as
`http://host.containers.internal:8090` under Podman.

### Testing the dependency path

`GET /orders/{order_id}/quote` calls a rates service. By default that's a stand-in route inside the demo itself.
To let ChaosLab cut it:

1. In **Settings**, set the dependency URL to `http://127.0.0.1:8090/rates-service` and save.
2. Copy the simulator address shown under it, and restart the demo with that address as its rates service:
   `RATES_URL=http://127.0.0.1:5274/api/simulator/<token> .venv/bin/uvicorn main:app --port 8090`
   (5274 is ChaosLab's backend under `make start`).
3. On the **Scenarios** tab, enable the Dependency failure scenario of `GET /orders/{order_id}/quote`. It starts
   disabled because it only works once the demo calls the simulator.

### Timing variability

The demo answers in a few milliseconds, every time. A real API doesn't. To check how ChaosLab's score holds up when
response times vary, set `JITTER_MS` and each request waits a random 0 to `JITTER_MS` milliseconds first:
`JITTER_MS=1500 .venv/bin/uvicorn main:app --port 8090`. Recovery requests are judged Degraded when they're more than
three times slower than the baseline and over a second slower, so a value above 1000 can change outcomes between runs.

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
change that fixes one by accident fails a test. `GET /orders/{order_id}` is the sound endpoint to compare them with.

### Reports don't check access

**Where:** `GET /reports`.

**What's wrong:** it checks that the caller is signed in, but not whether that caller may read reports. Any valid
token gets every order, including `demo-viewer-token`, an account that `GET /orders/{order_id}` refuses with 403.

**Why it matters:** this is broken access control. A user who should only see their own data, or none, reads
everyone's. It is easy to miss because the endpoint still refuses missing and expired tokens, so it looks protected.

**How ChaosLab finds it:** the Authentication Expiry scenario, set to **Forbidden**, sends the account without access
in place of the valid token. The demo answers 200, so the finding is Failed with Critical severity, and the
recommendation is to check the caller's access on every operation.

**The sound version** checks the caller's permissions as well as their identity, as `get_order` does with
`full_access`, and answers 403 when access is missing.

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

**The sound version** looks the key up first. When it's already stored, it returns the stored result without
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

**The sound version** sets a short timeout on the call, and either answers 502 at once or quotes from a recent
cached rate.

**Try it:** start the demo with `RATES_URL=http://127.0.0.1:9` (nothing listens there), then
`curl -i -H "Authorization: Bearer demo-token" http://127.0.0.1:8090/orders/7/quote` answers 500.

## Tests

```sh
.venv/bin/pytest
```
