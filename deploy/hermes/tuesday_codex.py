"""Personal ChatGPT sign-in for Tuesday's managed Hermes adapter."""
import hmac
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import threading
import time

ROOT = Path(os.environ["TUESDAY_HOME"]) / "subscriptions"
PREFIX = "openai-codex/"
BASE = "https://chatgpt.com/backend-api/codex"
LOCK = threading.RLock()
FLOWS = {}
LAST = {}
BUSY = set()


def location(owner):
    if not re.fullmatch("[a-f0-9]{64}", owner):
        raise ValueError()
    return ROOT / owner


def environment(home):
    # The engine resolves some paths at import time. Never switch a process
    # between users, or adopt a grant from the host's Codex CLI.
    return dict(os.environ, HOME=str(home), HERMES_HOME=str(home),
                CODEX_HOME=str(home / ".codex"), XDG_CONFIG_HOME=str(home / ".config"),
                XDG_CACHE_HOME=str(home / ".cache"))


def login():
    from hermes_cli import auth_codex as auth
    from hermes_cli.codex_models import _fetch_models_from_api, DEFAULT_CODEX_MODELS
    issuer, client = "https://auth.openai.com", auth.CODEX_OAUTH_CLIENT_ID
    device = auth._codex_request_device_code(issuer, client)
    code = device["user_code"]
    if not re.fullmatch("[A-Za-z0-9-]{4,32}", code):
        raise ValueError()
    print("TUESDAY_CODE " + code, flush=True)
    grant = auth._codex_poll_authorization_code(issuer, device_auth_id=device["device_auth_id"],
        user_code=code, poll_interval=device["interval"])
    tokens = auth._codex_exchange_authorization_code(issuer, client, grant)
    if not tokens.get("access_token") or not tokens.get("refresh_token"):
        raise ValueError()
    models = _fetch_models_from_api(tokens["access_token"], base_url=BASE) or DEFAULT_CODEX_MODELS
    models = [PREFIX + m for m in models if re.fullmatch(r"[A-Za-z0-9_.-]{1,100}", m)]
    if not models:
        raise ValueError()
    auth._save_codex_tokens({k: tokens[k] for k in ("access_token", "refresh_token")})
    (Path(os.environ["HERMES_HOME"]) / "models.json").write_text(json.dumps(models))


def provider():
    from hermes_cli.auth_codex import resolve_codex_runtime_credentials
    credentials = resolve_codex_runtime_credentials()
    if credentials["base_url"].rstrip("/") != BASE or not credentials["api_key"]:
        raise ValueError()
    return dict(provider="openai-codex", api_key=credentials["api_key"], base_url=BASE,
                api_mode="codex_responses")


def models(owner):
    with LOCK:
        home = location(owner)
        if not (home / "linked").is_file() or not (home / "auth.json").is_file():
            return []
        return json.loads((home / "models.json").read_text())


def clear(owner):
    home = location(owner)
    if home.exists():
        if home.resolve() != ROOT.resolve() / owner:
            raise ValueError()
        (home / "linked").unlink(missing_ok=True)
        shutil.rmtree(home)


def stop(owner, flow):
    if flow["process"].poll() is None:
        flow["process"].kill()
    flow["process"].wait(timeout=5)
    flow["timer"].cancel()
    del FLOWS[owner]
    clear(owner)


def expire(owner, flow):
    with LOCK:
        if FLOWS.get(owner) is flow:
            stop(owner, flow)


def monitor(owner, flow):
    process = flow["process"]
    with process.stdout:
        for line in process.stdout:
            if line.startswith("TUESDAY_CODE "):
                with LOCK:
                    flow["code"] = line.split(" ", 1)[1].strip()
                    flow["ready"].set()
    status = process.wait()
    with LOCK:
        if FLOWS.get(owner) is not flow:
            return
        if status == 0:
            (location(owner) / "linked").touch()
            del FLOWS[owner]
            flow["timer"].cancel()
        else:
            flow.update(code=None, failed=True)
            clear(owner)
        flow["ready"].set()


def begin(owner, nonce):
    clear(owner)
    home = location(owner)
    home.mkdir(mode=0o700, parents=True)
    process = subprocess.Popen([sys.executable, "-I", str(Path(__file__).with_name("bridge.py")), "login"],
        cwd=home, env=environment(home), stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True)
    flow = dict(nonce=nonce, process=process, ready=threading.Event(), code=None, failed=False)
    FLOWS[owner] = flow
    timer = flow["timer"] = threading.Timer(900, expire, args=(owner, flow))
    timer.daemon = True
    timer.start()
    threading.Thread(target=monitor, args=(owner, flow), daemon=True).start()
    return flow


def manage(owner, nonce, action):
    with LOCK:
        flow = FLOWS.get(owner)
        if action == "status":
            if models(owner):
                return dict(state="connected")
            if not flow:
                return dict(state="disconnected")
            if not hmac.compare_digest(flow["nonce"], nonce):
                return dict(state="elsewhere")
            if flow["failed"]:
                return dict(state="failed")
            return dict(state="pending" if flow["code"] else "starting", code=flow["code"])
        if action == "disconnect":
            if owner in BUSY:
                return dict(state="busy")
            if not flow:
                clear(owner)
            return manage(owner, nonce, "status")
        if action == "cancel":
            if flow and hmac.compare_digest(flow["nonce"], nonce):
                stop(owner, flow)
            return manage(owner, nonce, "status")
        if action != "start" or not re.fullmatch("[a-f0-9]{64}", nonce):
            raise ValueError()
        if models(owner) or flow and not flow["failed"]:
            return manage(owner, nonce, "status")
        if len(FLOWS) >= 8 or time.monotonic() - LAST.get(owner, -30) < 15:
            return dict(state="limited")
        if flow:
            stop(owner, flow)
        LAST[owner] = time.monotonic()
        flow = begin(owner, nonce)
    flow["ready"].wait(6)
    return manage(owner, nonce, "status")


def acquire(owner, model):
    with LOCK:
        if owner in BUSY or model not in models(owner):
            raise RuntimeError("Subscription unavailable")
        BUSY.add(owner)
        return environment(location(owner))


def release(owner):
    with LOCK:
        BUSY.discard(owner)
