"""Loopback-only dashboard server and atomic, read-only workflow status exporter."""
import argparse
import ctypes
import datetime as dt
import functools
import json
import os
from pathlib import Path
import re
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import threading
from urllib.parse import urlsplit

LOCK = threading.Lock()
UTC = dt.timezone.utc


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def stamp(value):
    try:
        return dt.datetime.fromisoformat(value.replace("Z", "+00:00"))
    except (ValueError, AttributeError):
        return None


def process_alive(pid):
    if os.name != "nt" or not isinstance(pid, int):
        return None
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.argtypes = [ctypes.c_ulong, ctypes.c_int, ctypes.c_ulong]
    kernel.OpenProcess.restype = ctypes.c_void_p
    kernel.GetExitCodeProcess.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_ulong)]
    kernel.CloseHandle.argtypes = [ctypes.c_void_p]
    handle = kernel.OpenProcess(0x1000, False, pid)
    if not handle:
        return False if ctypes.get_last_error() == 87 else None
    try:
        code = ctypes.c_ulong()
        return code.value == 259 if kernel.GetExitCodeProcess(handle, ctypes.byref(code)) else None
    finally:
        kernel.CloseHandle(handle)


def usage(log):
    """Input includes cached input; reasoning is a subset, never an extra bill."""
    totals = None
    if not log.exists():
        return None
    with log.open(encoding="utf-8-sig", errors="replace") as lines:
        for line in lines:
            try:
                event = json.loads(line)
            except ValueError:
                continue
            if event.get("type") != "turn.completed" or not isinstance(event.get("usage"), dict):
                continue
            entry = event["usage"]
            if totals is None:
                totals = {key: 0 for key in ("input_tokens", "cached_input_tokens", "output_tokens")}
            for key in totals:
                value = entry.get(key)
                if isinstance(value, int) and not isinstance(value, bool) and value >= 0:
                    totals[key] += value
                else:
                    totals[key] = None
            if any(v is None for v in totals.values()):
                return None
    return totals


def estimate(tokens, model, config):
    rate = config.get("pricing", {}).get(model)
    if tokens is None or not isinstance(rate, dict) or not config.get("priceDate"):
        return None
    keys = ("inputPerMillion", "cachedInputPerMillion", "outputPerMillion")
    if any(not isinstance(rate.get(k), (int, float)) or isinstance(rate[k], bool) or rate[k] < 0 for k in keys):
        return None
    if tokens["cached_input_tokens"] > tokens["input_tokens"]:
        return None
    return ((tokens["input_tokens"] - tokens["cached_input_tokens"]) * rate[keys[0]]
            + tokens["cached_input_tokens"] * rate[keys[1]]
            + tokens["output_tokens"] * rate[keys[2]]) / 1_000_000


def outcome(folder):
    final = folder / "last-message.txt"
    if not final.exists():
        return None
    message = final.read_text(encoding="utf-8-sig", errors="replace")
    match = re.search(r"\b(CHANGES_REQUIRED|APPROVED_FOR_PREUSE_RECOVERY_GATE|APPROVED_FOR_PREUSE|APPROVED_RECOVERY_PLAN_ONLY|BLOCKED|STOPPED|STOP)\b", message)
    return match.group(1) if match else None


def export_status(ai):
    now = dt.datetime.now(UTC)
    repo = ai.parent.parent
    config = read_json(ai / "dashboard" / "config.json")
    plan = (ai / "PLAN.md").read_text(encoding="utf-8-sig")
    state = (ai / "STATE.md").read_text(encoding="utf-8-sig")
    packages = []
    for line in plan.splitlines():
        columns = [x.strip() for x in line.split("|")[1:-1]]
        if len(columns) != 4 or not re.fullmatch(r"WP-\d{3}", columns[0]):
            continue
        wp_path = ai / "work" / (columns[0] + ".md")
        text = wp_path.read_text(encoding="utf-8-sig") if wp_path.exists() else ""
        checks = re.findall(r"^\s*- \[([ xX])\]", text, flags=re.M)
        round_values = re.findall(r"(?:round|varv)\s*(\d+)", text, flags=re.I)
        packages.append({"id": columns[0], "title": columns[1], "status": columns[2],
                         "boundary": columns[3], "criteriaDone": sum(x.lower() == "x" for x in checks),
                         "criteriaTotal": len(checks), "round": max(map(int, round_values), default=None),
                         "maxRounds": 5, "estimatedCost": None})
    jobs = []
    warnings = []
    for path in sorted((repo / "artifacts" / "ai").glob("**/dispatch.json")):
        try:
            item = read_json(path)
        except (ValueError, OSError):
            warnings.append("One worker receipt could not be read; totals may be incomplete.")
            continue
        start, end = stamp(item.get("startedUtc")), stamp(item.get("finishedUtc"))
        tokens = usage(path.parent / "events.jsonl")
        actual = item.get("runtimeModel")
        cost = estimate(tokens, actual or item.get("requestedModel"), config)
        jobs.append({"id": path.parent.relative_to(repo / "artifacts" / "ai").as_posix(),
                     "packageId": item.get("workId"), "role": item.get("role"),
                     "requestedModel": item.get("requestedModel"), "actualModel": actual,
                     "requestedEffort": item.get("requestedEffort"), "actualEffort": item.get("runtimeEffort"),
                     "startedAt": item.get("startedUtc"), "finishedAt": item.get("finishedUtc"),
                     "durationSeconds": max(0, ((end or now) - start).total_seconds()) if start else None,
                     "status": item.get("status", "unknown"), "exitCode": item.get("exitCode"),
                     "outcome": outcome(path.parent),
                     "processAlive": process_alive(item.get("pid")) if not end else False,
                     "tokens": tokens, "estimatedCost": cost,
                     "costBasis": "observed model" if actual else "requested model; runtime unconfirmed"})
    jobs.sort(key=lambda j: j.get("startedAt") or "", reverse=True)
    current = next((j for j in jobs if j["status"] in ("running", "starting") and not j["finishedAt"]), None)
    alerts = [{"level": "warning", "text": msg} for msg in dict.fromkeys(warnings)]
    if current and current["processAlive"] is False:
        alerts.append({"level": "danger", "text": "Worker receipt says running, but its process has exited. Conductor reconciliation is required."})
    if current is None and jobs:
        alerts.append({"level": "info", "text": "No worker is currently recorded as active. The conductor advances work after reading the handoff."})
    if "No actual MF/audio/LAN/hardware acceptance" in state:
        alerts.append({"level": "warning", "text": "Real audio and hardware acceptance remain open. Code or pure-test approval does not close these gates."})
    package_map = {p["id"]: p for p in packages}
    if current and current["packageId"] in package_map:
        package = package_map[current["packageId"]]
        current = dict(current, round=package["round"], maxRounds=package["maxRounds"],
                       criteriaDone=package["criteriaDone"], criteriaTotal=package["criteriaTotal"])
        if package["round"] and package["round"] >= package["maxRounds"]:
            alerts.append({"level": "warning", "text": "The active package is at its final permitted review round."})
    for package in packages:
        values = [j["estimatedCost"] for j in jobs if j["packageId"] == package["id"]]
        package["estimatedCost"] = sum(values) if values and all(v is not None for v in values) else None
    costs = [j["estimatedCost"] for j in jobs]
    known_sum = sum(c for c in costs if c is not None)
    return {"schemaVersion": 1, "generatedAt": now.isoformat(), "refreshSeconds": 300,
            "project": "RoomFlow", "packages": packages, "jobs": jobs, "currentJob": current,
            "alerts": alerts, "milestones": [{"id": p, "status": "done"} for p in ("P00", "P01", "P02")],
            "budget": {"amount": config.get("budgetAmount"), "currency": config.get("currency", "USD"),
                       "estimatedCost": sum(costs) if costs and all(c is not None for c in costs) else None,
                       "knownSubtotal": known_sum, "pricedJobs": sum(c is not None for c in costs), "jobs": len(jobs),
                       "priceDate": config.get("priceDate"), "creditsRemaining": None},
            "scope": "Only saved receipts in this workflow; historical unrecorded jobs and conductor usage are excluded."}


def publish(ai):
    data = export_status(ai)
    target = ai / "status.json"
    temporary = ai / ".status.json.tmp"
    temporary.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    os.replace(temporary, target)
    return data


class Handler(SimpleHTTPRequestHandler):
    def do_GET(self):
        request = urlsplit(self.path).path
        if request == "/status.json":
            try:
                with LOCK:
                    publish(Path(self.directory))
            except Exception as error:
                self.log_error("status refresh failed: %s", error)
                self.send_error(503, "Status is temporarily unavailable")
                return
        if not (request == "/status.json" or request in ("/dashboard", "/dashboard/", "/dashboard/index.html",
                                                       "/dashboard/app.js", "/dashboard/style.css")):
            self.send_error(404)
            return
        super().do_GET()

    def end_headers(self):
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Content-Security-Policy", "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'")
        super().end_headers()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--export-only", action="store_true")
    parser.add_argument("--port", type=int, default=8765)
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    if args.export_only:
        publish(root)
        print("status.json updated; no AI, tests or worker sessions started.")
    else:
        server = ThreadingHTTPServer(("127.0.0.1", args.port), functools.partial(Handler, directory=str(root)))
        print(f"RoomFlow dashboard: http://127.0.0.1:{args.port}/dashboard/", flush=True)
        server.serve_forever()
