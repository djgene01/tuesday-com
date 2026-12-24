"""Private, single-tenant adapter for the installed NousResearch Hermes Agent."""
import base64
import hashlib
import importlib
import io
import hmac
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

ROOT = Path(os.environ["TUESDAY_HOME"])
ENGINE = os.environ["HERMES_ENGINE"]
sys.path.insert(0, ENGINE)
sys.path.insert(1, str(Path(__file__).resolve().parent))
import tuesday_codex as codex
import hermes_bootstrap
from hermes_cli import profiles
from hermes_cli.models import get_curated_nous_model_ids, static_catalog

PROVIDER_URL = "https://inference-api.nousresearch.com/v1"
KEY = ROOT / "nous.key"
LOCK = threading.RLock()
SLOTS = threading.BoundedSemaphore(2)
DEFAULT = "deepseek/deepseek-v4.1-flash-1214"


def atomic(path, content):
    tmp = path.with_suffix(".new")
    tmp.write_text(content, encoding="utf-8")
    tmp.replace(path)


def catalogue():
    models = get_curated_nous_model_ids() or static_catalog("nous")
    return sorted(set(m for m in models if not m.startswith(codex.PREFIX) and re.fullmatch(r"[\w./:+-]{1,150}", m)))


def profile_id(owner, name):
    return "tue-" + hashlib.sha256((owner + "\n" + name.casefold()).encode()).hexdigest()[:24]


def listed(owner):
    for file in (ROOT / "profiles").glob("tue-*/tuesday.json"):
        item = json.loads(file.read_text())
        if item["owner"] == owner and profile_id(owner, item["name"]) == file.parent.name:
            yield item


def provision(owner, name, model, instructions, revision):
    if not re.fullmatch(r"[\w][\w .&'-]{1,59}", name) or len(instructions) > 1800:
        raise ValueError()
    pid = profile_id(owner, name)
    folder = profiles.get_profile_dir(pid)
    if folder != ROOT / "profiles" / pid:
        raise RuntimeError("Profile root mismatch")
    record = folder / "tuesday.json"
    if record.exists():
        old = json.loads(record.read_text())
        if old["owner"] != owner or old["name"] != name or old["revision"] != revision:
            raise ValueError()
    elif revision or folder.exists() or len(list(listed(owner))) >= 40:
        raise ValueError()
    else:
        profiles.create_profile(pid, no_alias=True, no_skills=True, seed_model=False, description=name)
    item = dict(owner=owner, name=name, model=model, instructions=instructions, revision=revision+1, id=pid)
    provider = "openai-codex" if model.startswith(codex.PREFIX) else "nous"
    config = dict(model=dict(default=model.removeprefix(codex.PREFIX), provider=provider), platform_toolsets=dict(api_server=[]),
                  memory=dict(memory_enabled=False, user_profile_enabled=False), agent=dict(max_turns=1))
    # JSON is a YAML subset. No shell commands or user-provided file names.
    atomic(folder / "config.yaml", json.dumps(config))
    atomic(folder / "SOUL.md", f"You are {name}. Draft only. Never use tools.\n{instructions}")
    atomic(record, json.dumps(item))
    return item


def run_worker():
    from run_agent import AIAgent
    payload = json.load(sys.stdin)
    personal = payload["model"].startswith(codex.PREFIX)
    home = Path.cwd() if personal else Path(os.environ["HERMES_HOME"])
    record = json.loads((home / "tuesday.json").read_text())
    config = json.loads((home / "config.yaml").read_text())
    model = record["model"].removeprefix(codex.PREFIX)
    if record["model"] != payload["model"] or config["model"]["default"] != model or payload["revision"] != record["revision"]:
        raise ValueError()
    provider = codex.provider() if personal else dict(provider="nous", api_key=payload["key"], base_url=PROVIDER_URL)
    if config["model"]["provider"] != provider["provider"]:
        raise ValueError()
    agent = AIAgent(model=model, **provider, platform="api_server", max_iterations=1,
                    enabled_toolsets=[], skip_memory=True, skip_context_files=True,
                    skip_background_review=True, quiet_mode=True, save_trajectories=False,
                    run_budget_seconds=65, max_tokens=1800)
    try:
        if agent.tools or agent.valid_tool_names or agent.model != model:
            raise RuntimeError("Unexpected tool or model")
        result = agent.run_conversation(user_message=payload["prompt"],
            system_message=payload["system"] + "\n" + (home / "SOUL.md").read_text())
        answer = result.get("final_response")
        if result.get("failed") or result.get("error") or not answer or len(answer) > 10000 or agent.model != model:
            raise RuntimeError("Generation failed")
        print("TUESDAY_RESULT " + json.dumps(answer))
    finally:
        agent.close()


def generate(item, messages):
    if len(messages) != 2 or [m["role"] for m in messages] != ["system", "user"]:
        raise ValueError()
    if not SLOTS.acquire(blocking=False):
        raise RuntimeError("Busy")
    personal = item["model"].startswith(codex.PREFIX)
    env = None
    try:
        if personal:
            env = codex.acquire(item["owner"], item["model"])
        payload = dict(model=item["model"], revision=item["revision"], key=None if personal else KEY.read_text().strip(),
                       system=messages[0]["content"], prompt=messages[1]["content"])
        home = ROOT / "profiles" / item["id"]
        result = subprocess.run([sys.executable, "-I", __file__, "worker"], cwd=home,
            env=env or dict(os.environ, HERMES_HOME=str(home)), input=json.dumps(payload),
            text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=78)
        for line in reversed(result.stdout.splitlines()):
            if result.returncode == 0 and line.startswith("TUESDAY_RESULT "):
                return json.loads(line[15:])
        raise RuntimeError("Worker failed")
    finally:
        if env is not None:
            codex.release(item["owner"])
        SLOTS.release()


def image_worker(payload):
    # Use only the native text-to-image request. No agent tools, URL fetching,
    # source paths, external cache, provider selection or CLI credential fallback.
    from PIL import Image
    plugin = importlib.import_module("plugins.image_gen.openai-codex")
    credentials = codex.provider()
    result = plugin._post_image_request(credentials["api_key"], base_url=credentials["base_url"],
        prompt=payload["prompt"], size=plugin.size_for(payload["shape"]), quality=payload["quality"])
    data = result["data"][0]["b64_json"]
    if not isinstance(data, str) or len(data) > 24 * 1024 * 1024:
        raise ValueError()
    raw = base64.b64decode(data, validate=True)
    with Image.open(io.BytesIO(raw), formats=["JPEG", "PNG", "WEBP"]) as source:
        if source.width * source.height > 12000000 or source.width > 4096 or source.height > 4096:
            raise ValueError()
        pixels = source.convert("RGB")
    # Re-encode from pixels to strip metadata and stay within Tuesday's upload limit.
    pixels.info.clear()
    out = io.BytesIO()
    pixels.save(out, "PNG")
    if out.tell() <= 3145728:
        return "image/png", out.getvalue()
    for quality in (94, 85, 72):
        out = io.BytesIO()
        pixels.save(out, "JPEG", quality=quality, optimize=True)
        if out.tell() <= 3145728:
            return "image/jpeg", out.getvalue()
    raise ValueError()


def render_image(owner, body):
    if (set(body) != {"prompt", "shape", "quality"} or
            body["shape"] not in ("square", "portrait", "landscape") or
            body["quality"] not in ("low", "medium", "high") or
            not isinstance(body["prompt"], str) or not 1 <= len(body["prompt"].strip()) <= 6000):
        raise ValueError()
    models = codex.models(owner)
    if not models or not SLOTS.acquire(blocking=False):
        raise RuntimeError("Image provider unavailable")
    env = None
    try:
        env = codex.acquire(owner, models[0])
        result = subprocess.run([sys.executable, "-I", __file__, "image"], cwd=codex.location(owner),
            env=env, input=json.dumps(body), text=True, stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL, timeout=330, check=True)
        for line in reversed(result.stdout.splitlines()):
            if line.startswith("TUESDAY_IMAGE "):
                return json.loads(line[14:])
        raise RuntimeError("Missing image")
    finally:
        if env is not None:
            codex.release(owner)
        SLOTS.release()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, code, value):
        data = json.dumps(value).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def handle_api(self):
        if not hmac.compare_digest(self.headers.get("Authorization", ""), "Bearer " + TOKEN):
            return self.reply(401, {})
        owner = self.headers.get("X-Tuesday-Owner", "")
        if not re.fullmatch("[0-9a-f]{64}", owner):
            return self.reply(403, {})
        personal = self.headers.get("X-Tuesday-Codex") == "personal"
        nonce = self.headers.get("X-Tuesday-Session", "")
        if self.path in ("/v1/codex", "/v1/images") and not personal:
            return self.reply(403, {})
        if self.command == "GET":
            if self.path == "/v1/codex":
                return self.reply(200, codex.manage(owner, nonce, "status"))
            if self.path == "/v1/toolsets":
                return self.reply(200, {"data": []})
            if self.path == "/v1/agents":
                with LOCK:
                    extra = codex.models(owner) if personal else []
                    return self.reply(200, dict(models=extra + MODELS, codexConnected=bool(extra), defaultModel=DEFAULT, connected=KEY.exists(),
                                                agents=list(listed(owner))))
            return self.reply(404, {})
        length = int(self.headers.get("Content-Length", 0))
        if not 0 < length <= 524288:
            return self.reply(400, {})
        body = json.loads(self.rfile.read(length))
        if self.path == "/v1/codex":
            return self.reply(200, codex.manage(owner, nonce, body["action"]))
        if self.path == "/v1/images":
            return self.reply(200, render_image(owner, body))
        if self.path == "/v1/provider":
            import httpx
            key = body["key"].strip()
            if not re.fullmatch(r"[!-~]{12,4096}", key) or body["model"] not in MODELS:
                raise ValueError()
            # /models is public. Verify the key with the explicit, bounded test requested by the admin.
            probe = httpx.post(PROVIDER_URL + "/chat/completions", timeout=25, follow_redirects=False,
                headers={"Authorization": "Bearer " + key}, json={"model": body["model"], "max_tokens": 8,
                "messages": [{"role": "user", "content": "Reply with hello."}]})
            if probe.status_code != 200 or not probe.json().get("choices"):
                raise ValueError()
            with LOCK:
                atomic(KEY, key)
            return self.reply(200, {})
        name = body["name"]
        with LOCK:
            subscription = body["model"].startswith(codex.PREFIX)
            if subscription and (not personal or body["model"] not in codex.models(owner)):
                return self.reply(403, {})
            if self.path == "/v1/agents":
                if not subscription and body["model"] not in MODELS:
                    raise ValueError()
                item = provision(owner, name, body["model"], body["instructions"], body["revision"])
                return self.reply(200, item)
            if self.path != "/v1/chat/completions" or (not subscription and not KEY.exists()):
                return self.reply(503, {})
            item = next((i for i in listed(owner) if i["name"] == name), None)
            if item is None and body.get("builtin") and body["model"] == DEFAULT and body["revision"] == 0:
                item = provision(owner, name, DEFAULT, "", 0)
            elif item is None or (item["revision"], item["model"]) != (body["revision"], body["model"]):
                return self.reply(409, {})
        answer = generate(item, body["messages"])
        return self.reply(200, dict(model=item["model"], choices=[dict(message=dict(content=answer))]))

    def do_GET(self):
        try:
            self.handle_api()
        except (ValueError, TypeError, KeyError, AttributeError):
            self.reply(400, {})
        except Exception as exc:
            print("Hermes request failed", type(exc).__name__, file=sys.stderr)
            self.reply(503, {})

    do_POST = do_GET


if __name__ == "__main__":
    if sys.argv[1:] == ["login"]:
        codex.login()
    elif sys.argv[1:] == ["image"]:
        mime, raw = image_worker(json.load(sys.stdin))
        print("TUESDAY_IMAGE " + json.dumps(dict(mime=mime, data=base64.b64encode(raw).decode("ascii"))))
    elif sys.argv[1:] == ["worker"]:
        run_worker()
    else:
        TOKEN = (ROOT / "bridge.key").read_text().strip()
        MODELS = catalogue()
        if not MODELS or len(TOKEN) < 40:
            raise RuntimeError("Missing catalogue or key")
        if DEFAULT not in MODELS:
            DEFAULT = MODELS[0]
        ThreadingHTTPServer(("127.0.0.1", 18642), Handler).serve_forever()
