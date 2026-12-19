"""Deterministic stand-in for Ollama, used only by the end-to-end tests.

Implements the three endpoints ragnarok-local calls, with the Python standard library only:

    GET  /api/tags   -> health check
    POST /api/embed  -> hashed bag-of-words vector (similar words -> similar vectors)
    POST /api/chat   -> streams an answer that quotes source [1] from the system prompt
                        (a follow-up rewrite request gets the follow-up question back,
                        a query translation request the query unchanged)

No model, no GPU, starts in a second, and always gives the same answer, so UI tests can
assert on it. A question containing "#langsam" streams slowly so the stop button can be tested.
"""

from __future__ import annotations

import hashlib
import json
import math
import re
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

DIMENSIONS = 256
REWRITE = "You rewrite a follow-up question"
TRANSLATE = "You translate a search query"
NO_CONTEXT = "Dazu finde ich in den hochgeladenen Dokumenten keine Information."
WORD = re.compile(r"\w+", re.UNICODE)
SOURCE = re.compile(r"\[1\] (?P<file>[^\n]+?), page (?P<page>\d+).*?<source>\n(?P<text>.*?)\n</source>", re.S)


def embed(text: str) -> list[float]:
    vector = [0.0] * DIMENSIONS
    for word in WORD.findall(text.lower()):
        if len(word) < 3:
            continue
        bucket = int.from_bytes(hashlib.sha1(word.encode()).digest()[:4], "big") % DIMENSIONS
        vector[bucket] += 1.0
    vector[0] += 0.01  # never a zero vector (cosine would be undefined)
    norm = math.sqrt(sum(v * v for v in vector))
    return [v / norm for v in vector]


def answer_for(messages: list[dict]) -> tuple[list[str], float]:
    system = next((m["content"] for m in messages if m.get("role") == "system"), "")
    question = next((m["content"] for m in reversed(messages) if m.get("role") == "user"), "")

    if system.startswith(REWRITE):
        # Follow-up rewriting: search with the follow-up question itself, so tests stay predictable.
        follow_up = question.rsplit("Follow-up question:", 1)[-1].strip()
        return follow_up.split(" "), 0.0
    if system.startswith(TRANSLATE):
        # Query translation: return the query unchanged, so the search stays as without translation.
        query = question.rsplit("Query:", 1)[-1].strip()
        return query.split(" "), 0.0
    slow = "#langsam" in question

    match = SOURCE.search(system)
    if not match:
        text = NO_CONTEXT
    else:
        excerpt = " ".join(match.group("text").split())[:160]
        text = f"Laut Quelle [1] ({match.group('file')}, Seite {match.group('page')}): {excerpt}"
    if slow:
        text = " ".join([text] * 20)

    return text.split(" "), (0.25 if slow else 0.02)


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):  # keep CI logs readable
        pass

    def _json(self, status: int, body: dict) -> None:
        data = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def _body(self) -> dict:
        # .NET's JsonContent has no Content-Length, so HttpClient sends the body chunked.
        if "chunked" in (self.headers.get("Transfer-Encoding") or "").lower():
            data = b""
            while True:
                size = int(self.rfile.readline().split(b";")[0].strip(), 16)
                if size == 0:
                    self.rfile.readline()  # blank line after the last chunk
                    break
                data += self.rfile.read(size)
                self.rfile.readline()  # CRLF after each chunk
        else:
            data = self.rfile.read(int(self.headers.get("Content-Length") or 0))
        return json.loads(data or b"{}")

    def do_GET(self):
        if self.path == "/api/tags":
            self._json(200, {"models": [{"name": "fake"}]})
        else:
            self._json(404, {"error": "not found"})

    def do_POST(self):
        if self.path == "/api/embed":
            body = self._body()
            inputs = body.get("input")
            texts = inputs if isinstance(inputs, list) else [inputs or ""]
            self._json(200, {"model": body.get("model"), "embeddings": [embed(t) for t in texts]})
            return

        if self.path == "/api/chat":
            words, delay = answer_for(self._body().get("messages", []))
            self.send_response(200)
            self.send_header("Content-Type", "application/x-ndjson")
            self.send_header("Transfer-Encoding", "chunked")
            self.end_headers()
            try:
                for i, word in enumerate(words):
                    token = word if i == 0 else " " + word
                    self._chunk({"message": {"role": "assistant", "content": token}, "done": False})
                    time.sleep(delay)
                self._chunk({"message": {"role": "assistant", "content": ""}, "done": True})
                self.wfile.write(b"0\r\n\r\n")
            except (BrokenPipeError, ConnectionResetError):
                pass  # client pressed stop
            return

        self._json(404, {"error": "not found"})

    def _chunk(self, obj: dict) -> None:
        data = (json.dumps(obj) + "\n").encode()
        self.wfile.write(f"{len(data):x}\r\n".encode() + data + b"\r\n")
        self.wfile.flush()


if __name__ == "__main__":
    print("fake ollama listening on :11434", flush=True)
    ThreadingHTTPServer(("0.0.0.0", 11434), Handler).serve_forever()
