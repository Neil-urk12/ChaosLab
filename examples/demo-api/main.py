"""ChaosLab demo API: a small orders service to run chaos tests against, with weak spots left in on purpose.

Run it locally only. It keeps its data in memory and its tokens are public:

  demo-token          full access
  demo-expired-token  an expired session: always refused with 401
  demo-viewer-token   signed in, but without access to orders or reports

Sound:  GET /orders/{order_id} checks the token and the caller's access.
Weak, on purpose:
  GET  /reports                  forgets to check access, so the viewer token reads every report.
  POST /orders                   stores Idempotency-Key without checking it, so a repeat with the same key is a 500.
  GET  /orders/{order_id}/quote  calls the rates service with no timeout and no fallback, so its outage is a 500.
"""

import json
import os
import random
import urllib.request
from asyncio import sleep
from typing import Annotated

from fastapi import Body, Depends, FastAPI, Header, HTTPException, Path
from fastapi.security import HTTPAuthorizationCredentials, HTTPBearer
from pydantic import BaseModel, Field

PORT = int(os.environ.get("PORT", "8090"))
# Where quotes get exchange rates. Point it at ChaosLab's simulator address to test the dependency path.
RATES_URL = os.environ.get("RATES_URL", f"http://127.0.0.1:{PORT}/rates-service").rstrip("/")

# Delays every request by a random 0 to JITTER_MS milliseconds, like a busy real API. 0 (the default) keeps it fast.
# The stand-in rates service is left out: it plays a separate dependency, and a quote would otherwise wait twice.
JITTER_MS = int(os.environ.get("JITTER_MS", "0"))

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
orders: dict[int, dict] = {7: {"id": 7, "item": "keyboard", "quantity": 1}}
order_keys: set[str] = set()


class NewOrder(BaseModel):
    item: str = Field(min_length=1, max_length=100)
    quantity: int = Field(ge=1, le=100)


class Order(NewOrder):
    id: int


class Quote(BaseModel):
    order_id: int
    total_eur: float


def caller(credentials: Annotated[HTTPAuthorizationCredentials | None, Depends(bearer)]) -> str:
    """The caller's access level, or 401 for a missing, unknown or expired token."""
    token = credentials.credentials if credentials else None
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


@app.get("/orders/{order_id}", response_model=Order, responses={**AUTH_ERRORS, 404: {"description": "No such order"}})
def get_order(order_id: OrderId, _: Annotated[str, Depends(full_access)]):
    if order_id not in orders:
        raise HTTPException(404, "No such order.")
    return orders[order_id]


@app.get("/reports", response_model=list[Order], responses=AUTH_ERRORS)
def list_reports(_: Annotated[str, Depends(caller)]):
    # Weak spot: only checks that the caller is signed in, not that they may read reports.
    return list(orders.values())


@app.post("/orders", response_model=Order, status_code=201, responses=AUTH_ERRORS)
def place_order(
    order: Annotated[NewOrder, Body(openapi_examples={"keyboard": {"summary": "One keyboard", "value": {"item": "keyboard", "quantity": 1}}})],
    _: Annotated[str, Depends(full_access)],
    idempotency_key: Annotated[str | None, Header(alias="Idempotency-Key", max_length=100)] = None,
):
    if idempotency_key is not None:
        # Weak spot: the key is stored without checking it first, so a repeat crashes like a unique-index violation
        # instead of returning the first order. A sound API would look the key up and replay its result.
        if idempotency_key in order_keys:
            raise RuntimeError(f'duplicate key value violates unique constraint "order_keys": {idempotency_key}')
        order_keys.add(idempotency_key)
    created = {"id": max(orders, default=0) + 1, **order.model_dump()}
    orders[created["id"]] = created
    return created


# Declares 502 as a sound endpoint would, which tells ChaosLab it calls a dependency; the code never sends it.
@app.get("/orders/{order_id}/quote", response_model=Quote,
         responses={**AUTH_ERRORS, 404: {"description": "No such order"}, 502: {"description": "The rates service failed"}})
def quote(order_id: OrderId, _: Annotated[str, Depends(full_access)]):
    if order_id not in orders:
        raise HTTPException(404, "No such order.")
    # Weak spot: no timeout and no fallback rate, so a slow or failed rates service becomes a slow request or a 500.
    with urllib.request.urlopen(f"{RATES_URL}/rates/USD") as response:
        rate = json.load(response)["eur"]
    return {"order_id": order_id, "total_eur": round(orders[order_id]["quantity"] * 49.99 * rate, 2)}


@app.get("/rates-service/rates/{currency}", include_in_schema=False)
def rates(currency: str):
    """The stand-in rates service the quote calls, so the demo runs on its own."""
    return {"currency": currency, "eur": 0.92}
