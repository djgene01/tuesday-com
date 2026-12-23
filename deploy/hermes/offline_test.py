"""Offline contract test. Run in an isolated network namespace with a test profile."""
import importlib.util
import json
import os
import sys
from pathlib import Path
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer
import io

spec = importlib.util.spec_from_file_location("bridge", Path(__file__).with_name("bridge.py"))
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)
seen = []


class Model(BaseHTTPRequestHandler):
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if not self.path.endswith("/chat/completions"):
            self.send_error(404)
            return
        seen.append(body["model"])
        assert not body.get("tools")
        assert "Answer in plain English" in str(body["messages"])
        response = json.dumps(dict(id="local", object="chat.completion", model=body["model"], created=1,
            choices=[dict(index=0, finish_reason="stop", message=dict(role="assistant", content="Pilot passed"))],
            usage=dict(prompt_tokens=20, completion_tokens=3, total_tokens=23))).encode()
        if body.get("stream"):
            chunk = json.loads(response)
            chunk["object"] = "chat.completion.chunk"
            row = chunk["choices"][0]
            row["delta"] = row.pop("message")
            response = ("data: " + json.dumps(chunk) + "\n\ndata: [DONE]\n\n").encode()
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream" if body.get("stream") else "application/json")
        self.send_header("Content-Length", str(len(response)))
        self.end_headers()
        self.wfile.write(response)


server = HTTPServer(("127.0.0.1", 0), Model)
threading.Thread(target=server.serve_forever, daemon=True).start()
bridge.PROVIDER_URL = "http://127.0.0.1:%s/v1" % server.server_port
profile = json.loads((Path(os.environ["HERMES_HOME"]) / "tuesday.json").read_text())
sys.stdin = io.StringIO(json.dumps(dict(model=profile["model"], revision=profile["revision"], key="offline",
                                        system="Draft a greeting", prompt="Say hello")))
bridge.run_worker()
assert seen == [profile["model"]]
print("Model verified:", seen)
