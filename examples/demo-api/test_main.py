"""Pins the demo's behavior: the sound endpoint and each deliberate weak spot. Run with `pytest` in this folder."""

import urllib.error

import pytest
from fastapi.testclient import TestClient

import main

client = TestClient(main.app, raise_server_exceptions=False)


def auth(token):
    return {"Authorization": f"Bearer {token}"}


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
    def down(*args, **kwargs):
        raise urllib.error.URLError("rates service down")

    monkeypatch.setattr(main.urllib.request, "urlopen", down)
    assert client.get("/orders/7/quote", headers=auth("demo-token")).status_code == 500


def test_the_spec_gives_chaoslab_what_it_needs():
    spec = client.get("/openapi.json").json()
    assert spec["components"]["securitySchemes"]["HTTPBearer"] == {"type": "http", "scheme": "bearer"}
    # ChaosLab fills required values from named examples, so the path parameter and the body carry one.
    order_id = spec["paths"]["/orders/{order_id}"]["get"]["parameters"][0]
    assert order_id["examples"]["existing"]["value"] == 7
    body = spec["paths"]["/orders"]["post"]["requestBody"]["content"]["application/json"]
    assert body["examples"]["keyboard"]["value"] == {"item": "keyboard", "quantity": 1}
    assert "/rates-service/rates/{currency}" not in spec["paths"]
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
