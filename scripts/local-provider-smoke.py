"""Offline contract smoke test for the local OpenAI-compatible provider."""
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import threading
import urllib.request


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/v1/models":
            payload = {"data": [{"id": "test-local-model"}]}
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.end_headers()
            self.wfile.write(json.dumps(payload).encode())
            return
        self.send_response(404)
        self.end_headers()

    def do_POST(self):
        if self.path == "/v1/chat/completions":
            payload = {"choices": [{"message": {"content": "LOCAL_PROVIDER_OK"}}]}
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.end_headers()
            self.wfile.write(json.dumps(payload).encode())
            return
        self.send_response(404)
        self.end_headers()

    def log_message(self, *_args):
        pass


server = HTTPServer(("127.0.0.1", 18765), Handler)
threading.Thread(target=server.serve_forever, daemon=True).start()
try:
    models = json.load(urllib.request.urlopen("http://127.0.0.1:18765/v1/models"))
    request = urllib.request.Request(
        "http://127.0.0.1:18765/v1/chat/completions",
        data=json.dumps({"model": "test-local-model", "messages": []}).encode(),
        headers={"Content-Type": "application/json"},
    )
    completion = json.load(urllib.request.urlopen(request))
    assert models["data"][0]["id"] == "test-local-model"
    assert completion["choices"][0]["message"]["content"] == "LOCAL_PROVIDER_OK"
    print("LOCAL_PROVIDER_SMOKE_OK")
finally:
    server.shutdown()
