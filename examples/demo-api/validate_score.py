"""Checks that the Resilience Score reacts to each seeded defect (PROJECT.md 14.4, open decision 18).

Starts the demo once per variant (the sound demo, then each defect alone, then the default weak spots), runs the same
scenarios against it with a running ChaosLab, and prints each variant's score and category scores beside the sound
demo's. Needs only the Python standard library besides the demo's own requirements; run it with the demo's virtual
environment so it can start uvicorn:

    CHAOSLAB_PASSWORD=... .venv/bin/python validate_score.py --chaoslab http://127.0.0.1:5274 --username admin

It creates a new project each time, on the ChaosLab instance it's given: use a test instance. The demo listens on
--port (8090) for the length of the check, so stop any other demo first. If ChaosLab runs in a container, pass
--demo-url with the address it reaches the demo at, such as http://host.docker.internal:8090: the demo then listens on
every interface instead of 127.0.0.1 only, and on Linux the container needs host.docker.internal mapped to the host
(`--add-host=host.docker.internal:host-gateway`, or `extra_hosts` in compose.yaml). --runs repeats each variant, to see
whether a score moves between identical runs; --json writes every run's results to a file.
"""

import argparse
import json
import os
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent

# Each defect and the score categories it should lower; every other category should stay as the sound demo has it.
EXPECTED = {
    "drop-breaks-lookup": {"Timeout"},
    "retry-no-backoff": {"Retry"},
    "ignore-retry-after": {"RateLimit"},
    "trust-rates-body": {"ResponseValidation"},
    "expired-token-accepted": {"AuthenticationFailure"},
    "reports-access": {"AuthenticationFailure"},
    "idempotency-crash": {"Idempotency"},
    # Without a fallback every fault of the rates service becomes the quote's own 500, a 5xx Storm's included.
    "quote-no-fallback": {"DependencyFailure", "GracefulDegradation", "RateLimit", "ResponseValidation", "Retry"},
}
DEFAULT = "reports-access,idempotency-crash,quote-no-fallback"


class ChaosLab:
    def __init__(self, base_url, username, password):
        self.base_url = base_url.rstrip("/")
        token = self.call("POST", "/api/auth/token", {"identifier": username, "password": password}, auth=False)
        self.token = token["accessToken"]

    def call(self, method, path, body=None, auth=True):
        request = urllib.request.Request(self.base_url + path, method=method,
                                         data=None if body is None else json.dumps(body).encode())
        request.add_header("Content-Type", "application/json")
        if auth:
            request.add_header("Authorization", f"Bearer {self.token}")
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                text = response.read()
        except urllib.error.HTTPError as error:
            raise SystemExit(f"{method} {path} answered {error.code}: {error.read().decode(errors='replace')}") from None
        return json.loads(text) if text else None


class Demo:
    """The demo API with the given DEFECTS, for the length of a `with` block."""

    def __init__(self, port, defects, rates_url, host="127.0.0.1"):
        self.port, self.defects, self.rates_url, self.host = port, defects, rates_url, host

    def __enter__(self):
        env = {**os.environ, "PORT": str(self.port), "DEFECTS": self.defects or "none"}
        if self.rates_url:
            env["RATES_URL"] = self.rates_url
        self.process = subprocess.Popen(
            [sys.executable, "-m", "uvicorn", "main:app", "--host", self.host, "--port", str(self.port),
             "--log-level", "warning"],
            cwd=HERE, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(100):
            try:
                urllib.request.urlopen(f"http://127.0.0.1:{self.port}/openapi.json", timeout=1).close()
                return self
            except OSError:
                time.sleep(0.1)
        self.process.kill()
        raise SystemExit("The demo didn't start.")

    def __exit__(self, *_):
        self.process.terminate()
        self.process.wait(10)


def set_up(chaoslab, local_url, demo_url):
    """A project for the demo with the scenarios the check runs. Returns its id and the ids of the enabled scenarios."""
    project = chaoslab.call("POST", "/api/projects", {"name": f"Demo API seeded defects {time.strftime('%Y-%m-%d %H:%M')}"})
    pid = project["id"]
    spec = urllib.request.urlopen(f"{local_url}/openapi.json").read().decode()
    chaoslab.call("POST", f"/api/projects/{pid}/spec", {"source": "Paste", "content": spec})
    chaoslab.call("PUT", f"/api/projects/{pid}/environment", {
        "baseUrl": demo_url, "kind": "Test", "requestTimeoutSeconds": 10, "verifyTls": True, "authorized": True,
        "dependencyUrl": f"{demo_url}/rates-service",
        # Lets writes send three baseline samples like reads (open decision 19), each from the same orders.
        "resetRequest": "POST /test/reset"})
    chaoslab.call("PUT", f"/api/projects/{pid}/environment/credentials/HTTPBearer",
                  {"authType": "Bearer", "secret": "demo-token"})
    chaoslab.call("PUT", f"/api/projects/{pid}/environment/credentials/HTTPBearer/expired", {"secret": "demo-expired-token"})
    chaoslab.call("PUT", f"/api/projects/{pid}/environment/credentials/HTTPBearer/forbidden", {"secret": "demo-viewer-token"})
    chaoslab.call("POST", f"/api/projects/{pid}/scenarios/generate")
    scenarios = chaoslab.call("GET", f"/api/projects/{pid}/scenarios")["scenarios"]

    def change(path, kind, **fields):
        row = next(s for s in scenarios if (s["httpMethod"], s["path"], s["type"]) == ("GET", path, kind))
        chaoslab.call("PATCH", f"/api/projects/{pid}/scenarios/{row['id']}", fields)
        row.update(fields)

    # As the README sets up a run, and the quote's dependency faults in the dependency path, where the target meets them.
    change("/reports", "AuthExpiry", parameters={"credential": "forbidden"})
    quote = "/orders/{order_id}/quote"
    change(quote, "DnsFailure", enabled=True)
    change(quote, "ServerErrorStorm", parameters={"status": 503, "count": 3, "probability": 1.0, "path": "dependency"})
    change(quote, "Throttle429", enabled=True, parameters={"retryAfterSeconds": 2, "path": "dependency"})
    change(quote, "MalformedJson", parameters={"variant": "truncated", "path": "dependency"})
    change(quote, "EmptyResponse", parameters={"path": "dependency"})
    environment = chaoslab.call("GET", f"/api/projects/{pid}/environment")
    token = environment["target"]["simulatorToken"]
    return pid, [s["id"] for s in scenarios if s["enabled"]], f"{chaoslab.base_url}/api/simulator/{token}"


def run(chaoslab, pid, scenario_ids):
    created = chaoslab.call("POST", f"/api/projects/{pid}/runs", {
        "scenarioIds": scenario_ids, "concurrency": 1, "runnerRetries": 0, "baselineRequests": True,
        "confirmStateChanging": True})
    while True:
        result = chaoslab.call("GET", f"/api/projects/{pid}/runs/{created['id']}")
        if result["status"] not in ("Queued", "Running"):
            return result
        time.sleep(3)


def summary(result):
    findings = {}
    for row in result.get("scenarios") or []:
        for index, finding in enumerate(row["findings"]):
            findings[f"{row['httpMethod']} {row['path']} {row['scenarioType']} #{index + 1}"] = finding["outcome"]
    return {
        "status": result["status"], "score": result["score"], "coverage": result["evidenceCoverage"],
        "categories": {c["category"]: c["score"] for c in result["categories"] or []},
        "findings": findings, "run": result["number"],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--chaoslab", default="http://127.0.0.1:5274")
    parser.add_argument("--username", required=True)
    parser.add_argument("--port", type=int, default=8090)
    parser.add_argument("--demo-url",
                        help="The demo's address as ChaosLab reaches it, when that differs from http://127.0.0.1:--port, "
                             "for example http://host.docker.internal:8090 when ChaosLab runs in a container.")
    parser.add_argument("--runs", type=int, default=1)
    parser.add_argument("--variants", default=",".join(["none", *EXPECTED, "default"]),
                        help="Comma-separated variants, each run on its own: a defect's name, `none` for the sound "
                             "demo (always run first, as the comparison), or `default` for the three default weak spots.")
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    password = os.environ.get("CHAOSLAB_PASSWORD")
    if not password:
        raise SystemExit("Set CHAOSLAB_PASSWORD.")
    variants = [name.strip() for name in args.variants.split(",") if name.strip()]
    if unknown := [name for name in variants if name not in EXPECTED and name not in ("none", "default")]:
        raise SystemExit(f"Unknown variants: {', '.join(unknown)}")
    variants = ["none", *[name for name in variants if name != "none"]]

    chaoslab = ChaosLab(args.chaoslab, args.username, password)
    local_url = f"http://127.0.0.1:{args.port}"
    demo_url = (args.demo_url or local_url).rstrip("/")
    # A ChaosLab in a container reaches the demo from outside the host's loopback, so it listens on every interface then.
    host = "127.0.0.1" if demo_url == local_url else "0.0.0.0"
    with Demo(args.port, "none", None, host):
        pid, scenario_ids, simulator = set_up(chaoslab, local_url, demo_url)
    print(f"Project {pid}: {len(scenario_ids)} scenarios per run.", flush=True)

    results = {}
    for variant in variants:
        defects = {"none": "none", "default": DEFAULT}.get(variant, variant)
        results[variant] = []
        for _ in range(args.runs):
            with Demo(args.port, defects, simulator, host):
                results[variant].append(summary(run(chaoslab, pid, scenario_ids)))
            last = results[variant][-1]
            print(f"{variant:24} run {last['run']:3}  {last['status']:20} score {last['score']}  "
                  f"coverage {last['coverage']}", flush=True)

    sound = results["none"][0]
    print("\nAgainst the sound demo (score " + str(sound["score"]) + "):")
    ok = True
    for variant, runs in results.items():
        if variant == "none":
            continue
        for result in runs:
            moved = {c: (sound["categories"].get(c), result["categories"].get(c))
                     for c in set(sound["categories"]) | set(result["categories"])
                     if sound["categories"].get(c) != result["categories"].get(c)}
            changed = {k: (sound["findings"].get(k), v) for k, v in result["findings"].items() if sound["findings"].get(k) != v}
            defects = DEFAULT.split(",") if variant == "default" else [variant]
            expected = set().union(*(EXPECTED[d] for d in defects))
            # Only a lower score counts as lowered. A category that drops out of the score (no conclusive finding left)
            # costs nothing, so it is reported and makes the variant unexpected rather than passing for a drop.
            lowered = {c for c, (before, after) in moved.items() if None not in (before, after) and after < before}
            verdict = "as expected" if lowered == expected == set(moved) else "UNEXPECTED"
            ok &= verdict == "as expected"
            print(f"- {variant}: {sound['score']} -> {result['score']}, {verdict}")
            for category, (before, after) in sorted(moved.items()):
                print(f"    {category}: {before} -> {'left out of the score' if after is None else after}")
            for key, (before, after) in sorted(changed.items()):
                print(f"    {key}: {before} -> {after}")
    for result in results["none"][1:]:
        if result["score"] != sound["score"]:
            ok = False
            print(f"- none: run {result['run']} scored {result['score']}, not {sound['score']}")
    if args.json:
        args.json.write_text(json.dumps(results, indent=2))
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
