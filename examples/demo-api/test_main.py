"""Pins the demo's behavior: the sound version, each deliberate weak spot, and each seeded defect.

Run with `pytest` in this folder.
"""

import io
import socket
import threading
import time
import urllib.error

import pytest
import uvicorn
from fastapi.testclient import TestClient

import main

client = TestClient(main.app, raise_server_exceptions=False)


def auth(token):
    return {"Authorization": f"Bearer {token}"}


@pytest.fixture(autouse=True)
def fresh_state(monkeypatch):
    """Every test starts from the seeded orders with the default defects and no cached rate."""
    main.reset_state()
    monkeypatch.setattr(main, "cached_rate", None)
    yield
    main.reset_state()


def with_defects(monkeypatch, value):
    monkeypatch.setattr(main, "DEFECTS", main.parse_defects(value))


class RatesService:
    """Stands in for urlopen: each call takes the next answer, an int status or bytes to read, and the last repeats."""

    def __init__(self, *answers):
        self.answers = list(answers)
        self.calls = 0

    def __call__(self, url, timeout=None):
        answer = self.answers[min(self.calls, len(self.answers) - 1)]
        self.calls += 1
        if isinstance(answer, int):
            headers = {"Retry-After": "2"} if answer == 429 else {}
            raise urllib.error.HTTPError(url, answer, "error", headers, io.BytesIO(b""))
        if isinstance(answer, Exception):
            raise answer
        return io.BytesIO(answer)


GOOD = b'{"currency": "USD", "eur": 0.92}'


@pytest.fixture
def pauses(monkeypatch):
    recorded = []
    monkeypatch.setattr(main, "pause", recorded.append)
    return recorded


def quote():
    return client.get("/orders/7/quote", headers=auth("demo-token"))


# --- Defaults: the three weak spots a first run is meant to find ---

def test_the_default_defects_are_the_three_weak_spots():
    assert main.parse_defects(main.DEFAULT_DEFECTS) == {"reports-access", "idempotency-crash", "quote-no-fallback"}
    assert main.parse_defects("none") == main.parse_defects("") == frozenset()
    with pytest.raises(ValueError, match="Unknown DEFECTS: typo"):
        main.parse_defects("reports-access,typo")


def test_get_order_checks_the_token_and_access():
    assert client.get("/orders/7", headers=auth("demo-token")).json() == {"id": 7, "item": "keyboard", "quantity": 1}
    assert client.get("/orders/7").status_code == 401
    expired = client.get("/orders/7", headers=auth("demo-expired-token"))
    assert (expired.status_code, expired.json()["detail"]) == (401, "The token has expired.")
    assert client.get("/orders/7", headers=auth("demo-viewer-token")).status_code == 403
    assert client.get("/orders/999", headers=auth("demo-token")).status_code == 404


def test_reports_forget_to_check_access():
    assert client.get("/reports", headers=auth("demo-viewer-token")).status_code == 200
    assert client.get("/reports", headers=auth("demo-expired-token")).status_code == 401


def test_a_repeated_idempotency_key_crashes_instead_of_replaying():
    headers = {**auth("demo-token"), "Idempotency-Key": "same-key"}
    assert client.post("/orders", headers=headers, json={"item": "mouse", "quantity": 2}).status_code == 201
    assert client.post("/orders", headers=headers, json={"item": "mouse", "quantity": 2}).status_code == 500
    # Without a key every request is a new order.
    plain = auth("demo-token")
    first = client.post("/orders", headers=plain, json={"item": "pen", "quantity": 1}).json()
    second = client.post("/orders", headers=plain, json={"item": "pen", "quantity": 1}).json()
    assert first["id"] != second["id"]


def test_a_quote_fails_with_its_rates_service(monkeypatch):
    monkeypatch.setattr(main.urllib.request, "urlopen", RatesService(urllib.error.URLError("rates service down")))
    assert quote().status_code == 500


def test_the_spec_gives_chaoslab_what_it_needs():
    spec = client.get("/openapi.json").json()
    assert spec["components"]["securitySchemes"]["HTTPBearer"] == {"type": "http", "scheme": "bearer"}
    # ChaosLab fills required values from named examples, so the path parameter and the body carry one.
    order_id = spec["paths"]["/orders/{order_id}"]["get"]["parameters"][0]
    assert order_id["examples"]["existing"]["value"] == 7
    body = spec["paths"]["/orders"]["post"]["requestBody"]["content"]["application/json"]
    assert body["examples"]["keyboard"]["value"] == {"item": "keyboard", "quantity": 1}
    assert "/rates-service/rates/{currency}" not in spec["paths"]
    assert "/test/reset" not in spec["paths"]
    # A declared 502 is how ChaosLab knows the quote calls a dependency.
    assert "502" in spec["paths"]["/orders/{order_id}/quote"]["get"]["responses"]


def test_jitter_delays_each_request_within_its_limit(monkeypatch):
    delays = []

    async def record(seconds):
        delays.append(seconds)

    monkeypatch.setattr(main, "sleep", record)
    client.get("/orders/7", headers=auth("demo-token"))
    assert delays == []  # off by default
    monkeypatch.setattr(main, "JITTER_MS", 800)
    for _ in range(20):
        assert client.get("/orders/7", headers=auth("demo-token")).status_code == 200
    assert len(delays) == 20 and all(0 <= d <= 0.8 for d in delays)
    # The stand-in rates service is a separate dependency, so a quote isn't delayed twice.
    assert client.get("/rates-service/rates/USD").status_code == 200
    assert len(delays) == 20


@pytest.mark.parametrize("path", ["/orders/7", "/reports", "/orders/7/quote"])
def test_every_operation_requires_a_token(path):
    assert client.get(path).status_code == 401


def test_reset_puts_the_orders_back():
    headers = {**auth("demo-token"), "Idempotency-Key": "k"}
    assert client.post("/orders", headers=headers, json={"item": "pen", "quantity": 1}).status_code == 201
    assert client.post("/test/reset").status_code == 204
    assert [order["id"] for order in client.get("/reports", headers=auth("demo-token")).json()] == [7]
    # The key went with its order, so it no longer counts as a repeat.
    assert client.post("/orders", headers=headers, json={"item": "pen", "quantity": 1}).status_code == 201


# --- The sound version: DEFECTS=none ---

def test_the_sound_demo_checks_report_access(monkeypatch):
    with_defects(monkeypatch, "none")
    assert client.get("/reports", headers=auth("demo-viewer-token")).status_code == 403
    assert client.get("/reports", headers=auth("demo-token")).status_code == 200


def test_the_sound_demo_replays_a_repeated_idempotency_key(monkeypatch):
    with_defects(monkeypatch, "none")
    headers = {**auth("demo-token"), "Idempotency-Key": "same-key"}
    first = client.post("/orders", headers=headers, json={"item": "mouse", "quantity": 2})
    second = client.post("/orders", headers=headers, json={"item": "mouse", "quantity": 2})
    assert (first.status_code, second.status_code) == (201, 201)
    assert first.json() == second.json() == {"id": 8, "item": "mouse", "quantity": 2}
    assert len(client.get("/reports", headers=auth("demo-token")).json()) == 2


def test_the_sound_quote_retries_with_backoff_then_falls_back(monkeypatch, pauses):
    with_defects(monkeypatch, "none")
    rates = RatesService(GOOD, 503)
    monkeypatch.setattr(main.urllib.request, "urlopen", rates)
    assert quote().json() == {"order_id": 7, "total_eur": 45.99, "stale_rate": False}
    # The rates service is down: three calls with growing pauses, then the last rate.
    assert quote().json() == {"order_id": 7, "total_eur": 45.99, "stale_rate": True}
    assert rates.calls == 4 and pauses == [0.2, 0.4]


def test_the_sound_quote_gets_through_a_short_outage(monkeypatch, pauses):
    with_defects(monkeypatch, "none")
    rates = RatesService(503, 503, GOOD)
    monkeypatch.setattr(main.urllib.request, "urlopen", rates)
    assert quote().json()["stale_rate"] is False
    assert rates.calls == 3


def test_the_sound_quote_answers_502_with_no_rate_to_fall_back_on(monkeypatch, pauses):
    with_defects(monkeypatch, "none")
    monkeypatch.setattr(main.urllib.request, "urlopen", RatesService(ConnectionResetError("closed")))
    assert quote().status_code == 502


def test_the_sound_quote_gives_the_rates_service_its_timeout(monkeypatch):
    with_defects(monkeypatch, "none")
    timeouts = []

    def urlopen(url, timeout=None):
        timeouts.append(timeout)
        return io.BytesIO(GOOD)

    monkeypatch.setattr(main.urllib.request, "urlopen", urlopen)
    assert quote().status_code == 200
    assert timeouts == [main.RATES_TIMEOUT_S]


def test_the_sound_quote_waits_out_retry_after(monkeypatch, pauses):
    with_defects(monkeypatch, "none")
    rates = RatesService(GOOD, 429, GOOD)
    monkeypatch.setattr(main.urllib.request, "urlopen", rates)
    quote()
    # Throttled: the last rate, without another call until Retry-After (2 s) has passed.
    assert quote().json()["stale_rate"] is True
    assert quote().json()["stale_rate"] is True
    assert rates.calls == 2
    monkeypatch.setattr(main, "throttled_until", time.monotonic() - 1)
    assert quote().json()["stale_rate"] is False
    assert rates.calls == 3


@pytest.mark.parametrize("body", [b'{"currency": "USD", "eu', b"", b'{"currency": "USD", "eur": "lots"}', b'{"eur": 0}'])
def test_the_sound_quote_checks_the_rates_answer(monkeypatch, pauses, body):
    with_defects(monkeypatch, "none")
    monkeypatch.setattr(main.urllib.request, "urlopen", RatesService(GOOD, body))
    quote()
    assert quote().json() == {"order_id": 7, "total_eur": 45.99, "stale_rate": True}


# --- Seeded defects: each breaks one thing the sound version does right ---

def test_expired_token_accepted(monkeypatch):
    with_defects(monkeypatch, "expired-token-accepted")
    assert client.get("/orders/7", headers=auth("demo-expired-token")).status_code == 200
    assert client.get("/orders/7", headers=auth("unknown")).status_code == 401


def test_drop_breaks_lookup_fails_the_next_lookup_once(monkeypatch):
    with_defects(monkeypatch, "drop-breaks-lookup")
    assert client.get("/orders/7", headers=auth("demo-token")).status_code == 200
    monkeypatch.setattr(main, "pool_broken", True)
    assert client.get("/orders/7", headers=auth("demo-token")).status_code == 500
    assert client.get("/orders/7", headers=auth("demo-token")).status_code == 200


def test_drop_breaks_lookup_notices_a_real_dropped_connection(monkeypatch):
    """Through a real server, since only it can tell that a client hung up."""
    with_defects(monkeypatch, "drop-breaks-lookup")
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    server = uvicorn.Server(uvicorn.Config(main.app, port=port, log_level="critical"))
    thread = threading.Thread(target=server.run, daemon=True)
    thread.start()
    try:
        while not server.started:
            time.sleep(0.01)

        def lookup():
            with socket.create_connection(("127.0.0.1", port)) as connection:
                connection.sendall(b"GET /orders/7 HTTP/1.1\r\nHost: demo\r\nAuthorization: Bearer demo-token\r\n"
                                   b"Connection: close\r\n\r\n")
                return int(connection.makefile("rb").readline().split()[1])

        assert [lookup(), lookup()] == [200, 200]
        # A lookup whose client hangs up at once, as ChaosLab's Timeout / Drop does, then the next one at once.
        with socket.create_connection(("127.0.0.1", port)) as dropped:
            dropped.sendall(b"GET /orders/7 HTTP/1.1\r\nHost: demo\r\nAuthorization: Bearer demo-token\r\n\r\n")
        assert [lookup(), lookup()] == [500, 200]
    finally:
        server.should_exit = True
        thread.join(5)


def test_drop_breaks_lookup_is_off_by_default(monkeypatch):
    monkeypatch.setattr(main, "pool_broken", True)
    assert client.get("/orders/7", headers=auth("demo-token")).status_code == 200


def test_retry_no_backoff(monkeypatch, pauses):
    with_defects(monkeypatch, "retry-no-backoff")
    rates = RatesService(GOOD, 503)
    monkeypatch.setattr(main.urllib.request, "urlopen", rates)
    quote()
    assert quote().json()["stale_rate"] is True
    assert rates.calls == 4 and pauses == []


def test_ignore_retry_after(monkeypatch, pauses):
    with_defects(monkeypatch, "ignore-retry-after")
    rates = RatesService(GOOD, 429, GOOD)
    monkeypatch.setattr(main.urllib.request, "urlopen", rates)
    quote()
    # Calls again 0.2 s after the 429, not after its 2 s Retry-After.
    assert quote().json()["stale_rate"] is False
    assert rates.calls == 3 and pauses == [0.2]


def test_trust_rates_body(monkeypatch, pauses):
    with_defects(monkeypatch, "trust-rates-body")
    monkeypatch.setattr(main.urllib.request, "urlopen", RatesService(GOOD, b'{"currency": "USD", "eu'))
    assert quote().status_code == 200
    assert quote().status_code == 500
