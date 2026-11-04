#!/usr/bin/env python3
"""Local bridge for NESTRA Voice.

The bridge keeps OPENAI_API_KEY on the Mac instead of embedding it in the Quest APK.
It exposes:
  GET  /health
  POST /transcribe  multipart form with a WAV file
  POST /plan        JSON with {command, scene}
"""

from __future__ import annotations

import json
import os
import sys
import urllib.error
import urllib.request
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


HOST = os.getenv("NESTRA_HOST", "0.0.0.0")
PORT = int(os.getenv("NESTRA_PORT", "8787"))
API_KEY = os.getenv("OPENAI_API_KEY", "")
LLM_MODEL = os.getenv("NESTRA_LLM_MODEL", "gpt-4o-mini")
TRANSCRIBE_MODEL = os.getenv("NESTRA_TRANSCRIBE_MODEL", "gpt-4o-mini-transcribe")


ACTION_SCHEMA = {
    "type": "object",
    "additionalProperties": False,
    "properties": {
        "assistantMessage": {"type": "string"},
        "requiresConfirmation": {"type": "boolean"},
        "actions": {
            "type": "array",
            "maxItems": 12,
            "items": {
                "type": "object",
                "additionalProperties": False,
                "properties": {
                    "type": {"type": "string", "enum": ["replace", "move", "rotate", "scale", "recolor", "add", "remove"]},
                    "targetId": {"type": "string"},
                    "targetKind": {"type": "string", "enum": ["", "sofa", "table", "chair", "lamp"]},
                    "furnitureType": {"type": "string", "enum": ["", "sofa", "table", "chair", "lamp"]},
                    "color": {"type": "string", "enum": ["", "blue", "navy", "red", "orange", "yellow", "green", "white", "black", "grey", "beige", "brown", "pink", "purple"]},
                    "scaleFactor": {"type": "number", "minimum": 0.65, "maximum": 1.5},
                    "positionMode": {"type": "string", "enum": ["", "absolute", "relative"]},
                    "x": {"type": "number", "minimum": -3.65, "maximum": 3.65},
                    "z": {"type": "number", "minimum": -3.65, "maximum": 3.65},
                    "rotationY": {"type": "number", "minimum": -360, "maximum": 360},
                    "quantity": {"type": "integer", "minimum": 1, "maximum": 4},
                },
                "required": ["type", "targetId", "targetKind", "furnitureType", "color", "scaleFactor", "positionMode", "x", "z", "rotationY", "quantity"],
            },
        },
    },
    "required": ["assistantMessage", "requiresConfirmation", "actions"],
}


SYSTEM_PROMPT = """You are the NESTRA Voice planner for a VR interior-design application.
Convert an English request into a small, safe list of scene actions.
Use only object IDs and furniture kinds present in the scene unless the user asks to add an item.
Resolve "this" or an omitted target with gazeTargetId when possible.
Interpret vague preferences conservatively. For ambiguous choices, explain your assumption in assistantMessage.
Never generate code. Never use actions outside the schema.
All changes are previews, so requiresConfirmation should normally be true.
Keep objects within room bounds and avoid excessive scale. Use relative movement unless the user gives a clear location.
For "warmer" or "cozier", prefer warm colors and at most one additional lamp.
"""


def request_json(url: str, payload: dict) -> dict:
    request = urllib.request.Request(
        url,
        data=json.dumps(payload).encode("utf-8"),
        headers={"Authorization": f"Bearer {API_KEY}", "Content-Type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(request, timeout=45) as response:
        return json.loads(response.read().decode("utf-8"))


def extract_output_text(response: dict) -> str:
    if isinstance(response.get("output_text"), str):
        return response["output_text"]
    for item in response.get("output", []):
        for content in item.get("content", []):
            if content.get("type") == "output_text" and isinstance(content.get("text"), str):
                return content["text"]
    raise ValueError("The model response did not contain output text")


def create_plan(command: str, scene: dict) -> dict:
    if not API_KEY:
        raise RuntimeError("OPENAI_API_KEY is not set")
    payload = {
        "model": LLM_MODEL,
        "instructions": SYSTEM_PROMPT,
        "input": "User request:\n" + command + "\n\nCurrent scene JSON:\n" + json.dumps(scene, ensure_ascii=False),
        "text": {
            "format": {
                "type": "json_schema",
                "name": "nestra_action_plan",
                "strict": True,
                "schema": ACTION_SCHEMA,
            }
        },
    }
    response = request_json("https://api.openai.com/v1/responses", payload)
    return json.loads(extract_output_text(response))


def split_multipart(content_type: str, body: bytes) -> tuple[bytes, str]:
    marker = "boundary="
    if marker not in content_type:
        raise ValueError("Missing multipart boundary")
    boundary = content_type.split(marker, 1)[1].strip().strip('"').encode()
    for part in body.split(b"--" + boundary):
        if b"Content-Disposition:" not in part or b'name="file"' not in part:
            continue
        header, separator, data = part.partition(b"\r\n\r\n")
        if not separator:
            continue
        filename = "command.wav"
        if b'filename="' in header:
            filename = header.split(b'filename="', 1)[1].split(b'"', 1)[0].decode("utf-8", "replace")
        return data.rstrip(b"\r\n"), filename
    raise ValueError("No file field found")


def transcribe(audio: bytes, filename: str) -> str:
    if not API_KEY:
        raise RuntimeError("OPENAI_API_KEY is not set")
    boundary = "----Nestra" + uuid.uuid4().hex
    parts = []

    def add_field(name: str, value: str) -> None:
        parts.append(f"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n".encode())

    add_field("model", TRANSCRIBE_MODEL)
    add_field("language", "en")
    parts.append(
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{filename}\"\r\nContent-Type: audio/wav\r\n\r\n".encode()
        + audio
        + b"\r\n"
    )
    parts.append(f"--{boundary}--\r\n".encode())
    request = urllib.request.Request(
        "https://api.openai.com/v1/audio/transcriptions",
        data=b"".join(parts),
        headers={
            "Authorization": f"Bearer {API_KEY}",
            "Content-Type": f"multipart/form-data; boundary={boundary}",
        },
        method="POST",
    )
    with urllib.request.urlopen(request, timeout=60) as response:
        result = json.loads(response.read().decode("utf-8"))
    return result.get("text", "").strip()


class Handler(BaseHTTPRequestHandler):
    server_version = "NestraBridge/1.0"

    def log_message(self, fmt: str, *args: object) -> None:
        print("[NESTRA] " + fmt % args)

    def send_json(self, status: int, payload: dict) -> None:
        data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Access-Control-Allow-Origin", "*")
        self.end_headers()
        self.wfile.write(data)

    def read_body(self) -> bytes:
        length = int(self.headers.get("Content-Length", "0"))
        if length > 15 * 1024 * 1024:
            raise ValueError("Request too large")
        return self.rfile.read(length)

    def do_GET(self) -> None:
        if self.path == "/health":
            self.send_json(200, {"ok": True, "llmConfigured": bool(API_KEY), "model": LLM_MODEL})
        else:
            self.send_json(404, {"error": "Not found"})

    def do_POST(self) -> None:
        try:
            body = self.read_body()
            if self.path == "/plan":
                payload = json.loads(body.decode("utf-8"))
                command = str(payload.get("command", "")).strip()
                if not command:
                    self.send_json(400, {"error": "command is required"})
                    return
                self.send_json(200, create_plan(command, payload.get("scene", {})))
                return
            if self.path == "/transcribe":
                audio, filename = split_multipart(self.headers.get("Content-Type", ""), body)
                self.send_json(200, {"text": transcribe(audio, filename)})
                return
            self.send_json(404, {"error": "Not found"})
        except urllib.error.HTTPError as exc:
            detail = exc.read().decode("utf-8", "replace")
            self.send_json(502, {"error": f"OpenAI API error {exc.code}", "detail": detail[:1000]})
        except Exception as exc:  # Keep local demo errors visible to Unity.
            self.send_json(500, {"error": str(exc)})


def self_test() -> None:
    assert ACTION_SCHEMA["properties"]["actions"]["maxItems"] == 12
    sample = {
        "assistantMessage": "Preview ready.",
        "requiresConfirmation": True,
        "actions": [{
            "type": "recolor", "targetId": "sofa-1", "targetKind": "sofa", "furnitureType": "",
            "color": "blue", "scaleFactor": 1.0, "positionMode": "", "x": 0.0, "z": 0.0,
            "rotationY": 0.0, "quantity": 1,
        }],
    }
    json.dumps(sample)
    print("NESTRA_BRIDGE_SELF_TEST_OK")


if __name__ == "__main__":
    if "--self-test" in sys.argv:
        self_test()
        raise SystemExit(0)
    print(f"NESTRA bridge listening on http://{HOST}:{PORT}")
    print(f"LLM model: {LLM_MODEL}; transcription model: {TRANSCRIBE_MODEL}")
    print("OPENAI_API_KEY is " + ("configured" if API_KEY else "missing; Unity will use its offline parser"))
    ThreadingHTTPServer((HOST, PORT), Handler).serve_forever()
