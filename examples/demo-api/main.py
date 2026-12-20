"""ChaosLab demo API: a small orders service to run chaos tests against, with weak spots left in on purpose.

Run it locally only. It keeps its data in memory and its tokens are public:

  demo-token          full access
  demo-expired-token  an expired session: always refused with 401
  demo-viewer-token   signed in, but without access to orders or reports

Each weak spot is a defect that DEFECTS turns on or off, so the demo can be the sound version of itself with one
defect seeded at a time (PROJECT.md 14.4). Left unset, DEFECTS is the three a first run is meant to find:

  reports-access          GET /reports forgets to check access, so the viewer token reads every report.
  idempotency-crash       POST /orders stores Idempotency-Key without checking it, so a repeat with the same key is a 500.
  quote-no-fallback       GET /orders/{order_id}/quote calls the rates service with no timeout, retry or fallback,
                          so its outage is a 500.

The others are off unless named, and each breaks one thing the sound version does right:

  expired-token-accepted  The token check skips the expiry, so demo-expired-token works like demo-token.
  drop-breaks-lookup      A dropped GET /orders/{order_id} returns its database connection to the pool mid-transaction,
                          and the next lookup that gets it fails with a 500.
  retry-no-backoff        The quote retries a failed rates call at once, with no pause in between.
  ignore-retry-after      The quote treats the rates service's 429 like any failure and calls again before its
                          Retry-After has passed.
  trust-rates-body        The quote uses the rates service's answer without checking it, so a broken body is a 500.

The last three change the sound quote, so they only show with quote-no-fallback off.
"""

import asyncio
import contextvars
import json
import os
import random
import threading
import time
import urllib.error
import urllib.request
from asyncio import sleep
from typing import Annotated

from fastapi import Body, Depends, FastAPI, Header, HTTPException, Path
from fastapi.security import HTTPAuthorizationCredentials, HTTPBearer
from pydantic import BaseModel, Field

KNOWN_DEFECTS = {
    "reports-access", "idempotency-crash", "quote-no-fallback", "expired-token-accepted", "drop-breaks-lookup",
    "retry-no-backoff", "ignore-retry-after", "trust-rates-body",
}
DEFAULT_DEFECTS = "reports-access,idempotency-crash,quote-no-fallback"


def parse_defects(value: str) -> frozenset[str]:
    """A comma-separated list of defect names; `none` or an empty value is the sound demo."""
    names = {name.strip() for name in value.split(",")} - {"", "none"}
    if unknown := names - KNOWN_DEFECTS:
        raise ValueError(f"Unknown DEFECTS: {', '.join(sorted(unknown))}. Known: {', '.join(sorted(KNOWN_DEFECTS))}.")
    return frozenset(names)


DEFECTS = parse_defects(os.environ.get("DEFECTS", DEFAULT_DEFECTS))

PORT = int(os.environ.get("PORT", "8090"))
# Where quotes get exchange rates. Point it at ChaosLab's simulator address to test the dependency path.
RATES_URL = os.environ.get("RATES_URL", f"http://127.0.0.1:{PORT}/rates-service").rstrip("/")

# Delays every request by a random 0 to JITTER_MS milliseconds, like a busy real API. 0 (the default) keeps it fast.
# The stand-in rates service is left out: it plays a separate dependency, and a quote would otherwise wait twice.
JITTER_MS = int(os.environ.get("JITTER_MS", "0"))

# The sound quote's budget for the rates service: each call may take RATES_TIMEOUT_S, and a failed one is tried again
# after BACKOFF_S, then twice that, up to RATES_ATTEMPTS calls. The whole budget stays well under ChaosLab's 10 s
# default request timeout.
RATES_TIMEOUT_S = 2.0
RATES_ATTEMPTS = 3
BACKOFF_S = 0.2
# How long a dropped lookup's database work takes: the window in which drop-breaks-lookup sees the drop.
LOOKUP_S = 0.05

TOKENS = {"demo-token": "full", "demo-viewer-token": "viewer"}
EXPIRED = "demo-expired-token"

app = FastAPI(
    title="ChaosLab Demo API",
    version="1.0.0",
    description="A small orders service with deliberate weak spots, for a first ChaosLab run. Never deploy it.",
    servers=[{"url": f"http://127.0.0.1:{PORT}"}],
)


@app.middleware("http")
async def jitter(request, call_next):
    if JITTER_MS > 0 and not request.url.path.startswith("/rates-service"):
        await sleep(random.uniform(0, JITTER_MS) / 1000)
    return await call_next(request)


bearer = HTTPBearer(auto_error=False)
SEED_ORDERS = {7: {"id": 7, "item": "keyboard", "quantity": 1}}
orders: dict[int, dict] = {}
order_keys: set[str] = set()
# drop-breaks-lookup: set when a lookup was dropped, so the next one fails. `this_lookup` says whether the lookup
# being served is the dropped one: the drop can be seen before its own handler starts, and must break the next one.
pool_broken = False
this_lookup: contextvars.ContextVar[dict] = contextvars.ContextVar("this_lookup", default={"dropped": False})
# The sound quote: the last good rate, its fallback while the rates service is down, and until when (time.monotonic())
# the rates service asked not to be called again.
rates_lock = threading.Lock()
orders_lock = threading.Lock()
cached_rate: float | None = None
throttled_until = 0.0


def reset_state():
    global pool_broken, throttled_until
    orders.clear()
    orders.update({key: dict(value) for key, value in SEED_ORDERS.items()})
    order_keys.clear()
    pool_broken = False
    throttled_until = 0.0


reset_state()


class NewOrder(BaseModel):
    item: str = Field(min_length=1, max_length=100)
    quantity: int = Field(ge=1, le=100)


class Order(NewOrder):
    id: int


class Quote(BaseModel):
    order_id: int
    total_eur: float
    # True when the rates service was unavailable and the quote used the last rate it returned.
    stale_rate: bool = False


def caller(credentials: Annotated[HTTPAuthorizationCredentials | None, Depends(bearer)]) -> str:
    """The caller's access level, or 401 for a missing, unknown or expired token."""
    token = credentials.credentials if credentials else None
    if token == EXPIRED and "expired-token-accepted" in DEFECTS:
        # Seeded defect: the session is looked up without checking whether it has expired.
        return "full"
    if token not in TOKENS:
        detail = "The token has expired." if token == EXPIRED else "Sign in with a bearer token."
        raise HTTPException(401, detail, headers={"WWW-Authenticate": "Bearer"})
    return TOKENS[token]


def full_access(access: Annotated[str, Depends(caller)]) -> str:
    if access != "full":
        raise HTTPException(403, "This account has no access to orders.")
    return access


OrderId = Annotated[int, Path(ge=1, openapi_examples={"existing": {"summary": "The seeded order", "value": 7}})]
AUTH_ERRORS = {401: {"description": "Missing, unknown or expired token"}, 403: {"description": "No access"}}


class DroppedLookups:
    """drop-breaks-lookup: notices a GET /orders/{order_id} whose client hangs up before the answer, and breaks the pool.

    A pure ASGI middleware, since only the server's receive channel says that the client disconnected. A lookup has no
    body, so the app never reads past the first message and a watcher can wait on the channel for the disconnect.
    """

    def __init__(self, app):
        self.app = app

    async def __call__(self, scope, receive, send):
        if ("drop-breaks-lookup" not in DEFECTS or scope["type"] != "http" or scope["method"] != "GET"
                or not scope["path"].startswith("/orders/") or scope["path"].endswith("/quote")):
            return await self.app(scope, receive, send)
        first = await receive()
        handed = False

        async def replay():
            nonlocal handed
            if not handed:
                handed = True
                return first
            return await receive()

        answered = False
        lookup = {"dropped": False}
        this_lookup.set(lookup)

        def dropped(watch):
            # Marked at once, not when the lookup ends: the client's next request may already be on its way.
            global pool_broken
            if not answered and not watch.cancelled() and watch.result()["type"] == "http.disconnect":
                lookup["dropped"] = pool_broken = True

        watcher = asyncio.ensure_future(receive())
        watcher.add_done_callback(dropped)

        async def watched_send(message):
            nonlocal answered
            answered = True
            await send(message)

        try:
            await self.app(scope, replay, watched_send)
        finally:
            watcher.cancel()


app.add_middleware(DroppedLookups)


@app.get("/orders/{order_id}", response_model=Order, responses={**AUTH_ERRORS, 404: {"description": "No such order"}})
async def get_order(order_id: OrderId, _: Annotated[str, Depends(full_access)]):
    global pool_broken
    if "drop-breaks-lookup" in DEFECTS:
        # Seeded defect: a lookup dropped during this database work leaves its connection mid-transaction, and the
        # pool hands it to the next lookup, which fails. A sound pool rolls back a connection before reusing it.
        if pool_broken and not this_lookup.get()["dropped"]:
            pool_broken = False
            raise RuntimeError("current transaction is aborted, commands ignored until end of transaction block")
        await sleep(LOOKUP_S)
    if order_id not in orders:
        raise HTTPException(404, "No such order.")
    return orders[order_id]


@app.get("/reports", response_model=list[Order], responses=AUTH_ERRORS)
def list_reports(access: Annotated[str, Depends(caller)]):
    # Weak spot (reports-access): only checks that the caller is signed in, not that they may read reports.
    if "reports-access" not in DEFECTS:
        full_access(access)
    return list(orders.values())


@app.post("/orders", response_model=Order, status_code=201, responses=AUTH_ERRORS)
def place_order(
    order: Annotated[NewOrder, Body(openapi_examples={"keyboard": {"summary": "One keyboard", "value": {"item": "keyboard", "quantity": 1}}})],
    _: Annotated[str, Depends(full_access)],
    idempotency_key: Annotated[str | None, Header(alias="Idempotency-Key", max_length=100)] = None,
):
    if idempotency_key is not None:
        if "idempotency-crash" in DEFECTS:
            # Weak spot: the key is stored without checking it first, so a repeat crashes like a unique-index
            # violation instead of returning the first order.
            if idempotency_key in order_keys:
                raise RuntimeError(f'duplicate key value violates unique constraint "order_keys": {idempotency_key}')
            order_keys.add(idempotency_key)
        else:
            # Sound: look the key up first and replay the order it created. The lock makes the check and the insert
            # one step, as a transaction would.
            with orders_lock:
                for existing in orders.values():
                    if existing.get("_key") == idempotency_key:
                        return existing
                created = {"id": max(orders, default=0) + 1, **order.model_dump(), "_key": idempotency_key}
                orders[created["id"]] = created
                return created
    # The same lock as a keyed order, so two orders placed at once can't take the same id.
    with orders_lock:
        created = {"id": max(orders, default=0) + 1, **order.model_dump()}
        orders[created["id"]] = created
    return created


pause = time.sleep


class RatesUnavailable(Exception):
    pass


def fetch_rate() -> float:
    """One call to the rates service. Raises RatesUnavailable for an answer that isn't a usable rate."""
    with urllib.request.urlopen(f"{RATES_URL}/rates/USD", timeout=RATES_TIMEOUT_S) as response:
        body = response.read()
    if "trust-rates-body" in DEFECTS:
        # Seeded defect: the answer is used as it comes, so a broken body raises where nothing catches it.
        return json.loads(body)["eur"]
    try:
        rate = float(json.loads(body)["eur"])
    except (ValueError, KeyError, TypeError) as error:
        raise RatesUnavailable(f"The rates service sent an unusable answer: {error}") from error
    if not rate > 0:
        raise RatesUnavailable(f"The rates service sent a rate of {rate}.")
    return rate


def retry_after_seconds(error: urllib.error.HTTPError) -> float:
    try:
        return max(0.0, float(error.headers.get("Retry-After", "1")))
    except ValueError:
        return 1.0


def current_rate() -> tuple[float, bool]:
    """The rate and whether it is stale: the sound quote's call to the rates service, with its defects."""
    global cached_rate, throttled_until
    if time.monotonic() < throttled_until and cached_rate is not None:
        # Throttled: the rates service asked for a pause, so the last rate stands in without calling it.
        return cached_rate, True
    for attempt in range(RATES_ATTEMPTS):
        if attempt and "retry-no-backoff" not in DEFECTS:
            pause(BACKOFF_S * 2 ** (attempt - 1))
        try:
            rate = fetch_rate()
            with rates_lock:
                cached_rate = rate
            return rate, False
        except urllib.error.HTTPError as error:
            if error.code == 429 and "ignore-retry-after" not in DEFECTS:
                throttled_until = time.monotonic() + retry_after_seconds(error)
                break
            if error.code < 500 and error.code != 429:
                break
        except (OSError, RatesUnavailable):
            # Connection refused or closed, a timeout, or an unusable answer: worth another try.
            pass
    if cached_rate is None:
        raise HTTPException(502, "The rates service failed and there is no earlier rate to quote from.")
    return cached_rate, True


# Declares 502, which tells ChaosLab it calls a dependency.
@app.get("/orders/{order_id}/quote", response_model=Quote,
         responses={**AUTH_ERRORS, 404: {"description": "No such order"}, 502: {"description": "The rates service failed"}})
def quote(order_id: OrderId, _: Annotated[str, Depends(full_access)]):
    if order_id not in orders:
        raise HTTPException(404, "No such order.")
    if "quote-no-fallback" in DEFECTS:
        # Weak spot: no timeout and no fallback rate, so a slow or failed rates service becomes a slow request or a 500.
        with urllib.request.urlopen(f"{RATES_URL}/rates/USD") as response:
            rate, stale = json.load(response)["eur"], False
    else:
        rate, stale = current_rate()
    return {"order_id": order_id, "total_eur": round(orders[order_id]["quantity"] * 49.99 * rate, 2), "stale_rate": stale}


@app.get("/rates-service/rates/{currency}", include_in_schema=False)
def rates(currency: str):
    """The stand-in rates service the quote calls, so the demo runs on its own."""
    return {"currency": currency, "eur": 0.92}


@app.post("/test/reset", status_code=204, include_in_schema=False)
def reset():
    """Puts the orders back as they were at start, for ChaosLab's reset request. The rate cache stays: it's a cache."""
    reset_state()
