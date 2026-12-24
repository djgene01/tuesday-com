"""Offline compatibility check for the installed Hermes image provider."""
import base64
import importlib
import io
from pathlib import Path
import sys
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import bridge
from PIL import Image

plugin = importlib.import_module("plugins.image_gen.openai-codex")
assert plugin.size_for("portrait") == "1024x1536"
assert plugin.size_for("landscape") == "1536x1024"
fixture = io.BytesIO()
Image.new("RGB", (32, 24), "navy").save(fixture, "PNG")
data = base64.b64encode(fixture.getvalue()).decode()
payload = dict(prompt="Synthetic test", shape="square", quality="medium")
with patch.object(bridge.codex, "provider", return_value=dict(api_key="fake", base_url=bridge.codex.BASE)), \
        patch.object(plugin, "_post_image_request", autospec=True, return_value={"data": [{"b64_json": data}]}) as request:
    mime, body = bridge.image_worker(payload)
    assert mime == "image/png" and Image.open(io.BytesIO(body)).size == (32, 24)
    request.assert_called_once_with("fake", base_url=bridge.codex.BASE, prompt="Synthetic test",
                                    size="1024x1024", quality="medium")
for invalid in [dict(payload, image_url="invalid"), dict(payload, quality="other"), dict(payload, prompt="")]:
    try:
        bridge.render_image("0"*64, invalid)
        raise AssertionError("Unexpected image request")
    except ValueError:
        pass
print("Offline Codex image compatibility OK")
