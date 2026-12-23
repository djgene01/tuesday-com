"""Run as a throwaway user inside a private network namespace. No OpenAI requests."""
import os
from pathlib import Path
import sys
import tempfile
import json
import threading
import time
import io
from unittest.mock import patch
from http.server import ThreadingHTTPServer
from urllib.request import urlopen, Request
from urllib.error import HTTPError

sys.path.insert(0, str(Path(__file__).resolve().parent))
with tempfile.TemporaryDirectory() as folder:
    os.environ.update(TUESDAY_HOME=folder, HOME=folder, HERMES_HOME=folder, CODEX_HOME=folder + "/.codex")
    os.chdir(folder)
    import bridge
    import tuesday_codex as c
    from hermes_cli import auth_codex as auth, codex_models
    bridge.TOKEN = "test"
    bridge.MODELS = [bridge.DEFAULT]
    server = ThreadingHTTPServer(("127.0.0.1", 0), bridge.Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    owner = "a"*64
    nonce = "b"*64
    def call(path="codex", body=None, user=owner, session=nonce, admin=True, expected=200):
        headers = {"Authorization":"Bearer test", "X-Tuesday-Owner":user, "X-Tuesday-Session":session}
        if admin:
            headers["X-Tuesday-Codex"] = "personal"
        req = Request("http://127.0.0.1:%s/v1/%s" % (server.server_port, path),
                      json.dumps(body).encode() if body else None, headers=headers)
        try:
            with urlopen(req) as res:
                assert res.status == expected
                return json.load(res)
        except HTTPError as e:
            assert e.code == expected, e.code
    call(admin=False, expected=403)
    assert call() == {"state":"disconnected"}
    proc = c.subprocess.Popen
    def pending(args, **kwargs):
        return proc([sys.executable, "-I", "-c", "import time; print('TUESDAY_CODE TEST-1234',flush=True); time.sleep(60)"], **kwargs)
    with patch.object(c.subprocess, "Popen", pending):
        status = call(body={"action":"start"})
    assert status == {"state":"pending", "code":"TEST-1234"}
    assert call(session="") == {"state":"elsewhere"}
    assert call(user="e"*64) == {"state":"disconnected"}
    assert call(body={"action":"cancel"}) == {"state":"disconnected"}
    home = c.location(owner)
    home.mkdir()
    model = codex_models.DEFAULT_CODEX_MODELS[0]
    # Test the installed engine's real token store with synthetic grants.
    with patch.dict(os.environ, c.environment(home)), \
         patch.object(auth, "_codex_request_device_code", return_value=dict(user_code="TEST-1234",device_auth_id="fake",interval=3)), \
         patch.object(auth, "_codex_poll_authorization_code",return_value={}), \
         patch.object(auth, "_codex_exchange_authorization_code",return_value=dict(access_token="offline",refresh_token="placeholder")), \
         patch.object(codex_models, "_fetch_models_from_api",return_value=[model]):
        c.login()
        assert (home / "auth.json").exists()
        assert auth.resolve_codex_runtime_credentials(read_only=True)["api_key"] == "offline"
    (home / "linked").touch()
    assert call() == {"state":"connected"}
    assert call("agents")["codexConnected"]
    assert not call("agents",admin=False)["codexConnected"]
    assert not call("agents",user="c"*64)["codexConnected"]
    data=dict(name="Pilot", model=c.PREFIX + model, instructions="Answer in plain English", revision=0)
    call("agents", data, admin=False, expected=403)
    item = call("agents", data)
    call("chat/completions", item, admin=False, expected=403)
    from run_agent import AIAgent
    def simulate(agent, **kwargs):
        assert agent.model == model
        assert agent.provider == "openai-codex"
        assert agent.api_mode == "codex_responses"
        assert "Answer in plain English" in kwargs["system_message"]
        return dict(final_response="Offline pilot passed")
    with patch.dict(os.environ,c.environment(home)), \
         patch.object(auth, "resolve_codex_runtime_credentials",return_value=dict(api_key="offline",base_url=c.BASE)), \
         patch.object(AIAgent, "run_conversation", simulate), \
         patch.object(sys, "stdin", io.StringIO(json.dumps(dict(model=item["model"], revision=1, system="Test",prompt="Hello")))):
        os.chdir(bridge.ROOT / "profiles" / item["id"])
        bridge.run_worker()
        os.chdir(folder)
    c.acquire(owner, item["model"])
    assert call(body={"action":"disconnect"})["state"] == "busy"
    c.release(owner)
    assert call(body={"action":"disconnect"})["state"] == "disconnected"
    assert not home.exists()
    call("chat/completions", item, expected=403)
    assert call("agents")["agents"][0]["model"] == item["model"]
    server.shutdown()
    print("Subscription and isolation checks passed")
