#!/usr/bin/env python3
"""Local bridge for NESTRA Voice.

The bridge keeps OPENAI_API_KEY on the Mac instead of embedding it in the Quest APK.
It exposes:
  GET  /health
  POST /transcribe  multipart form with a WAV file
  POST /plan        JSON with {command, scene}
"""

from __future__ import annotations

from email import policy
from email.parser import BytesParser
import json
import os
import re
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
        "responseType": {"type": "string", "enum": ["plan", "clarification"]},
        "actions": {
            "type": "array",
            "maxItems": 12,
            "items": {
                "type": "object",
                "additionalProperties": False,
                "properties": {
                    "type": {"type": "string", "enum": ["replace", "move", "rotate", "scale", "recolor", "add", "remove", "lighting"]},
                    "targetId": {"type": "string"},
                    "targetIds": {"type": "array", "maxItems": 12, "items": {"type": "string"}},
                    "targetKind": {"type": "string", "enum": ["", "sofa", "table", "chair", "lamp"]},
                    "furnitureType": {"type": "string", "enum": ["", "sofa", "table", "chair", "lamp"]},
                    "color": {"type": "string", "enum": ["", "blue", "navy", "red", "orange", "yellow", "green", "white", "black", "grey", "beige", "brown", "pink", "purple"]},
                    "scaleFactor": {"type": "number", "minimum": 0.65, "maximum": 1.5},
                    "positionMode": {"type": "string", "enum": ["", "absolute", "relative"]},
                    "x": {"type": "number", "minimum": -3.65, "maximum": 3.65},
                    "z": {"type": "number", "minimum": -3.65, "maximum": 3.65},
                    "rotationY": {"type": "number", "minimum": -360, "maximum": 360},
                    "quantity": {"type": "integer", "minimum": 1, "maximum": 4},
                    "relation": {"type": "string", "enum": ["", "near", "next_to", "in_front_of", "between", "face", "left_of", "right_of"]},
                    "moveDirection": {"type": "string", "enum": ["", "left", "right", "forward", "backward", "closer", "farther"]},
                    "moveDistance": {"type": "number", "minimum": 0, "maximum": 6},
                    "referenceId": {"type": "string"},
                    "referenceId2": {"type": "string"},
                    "lightPreset": {"type": "string", "enum": ["", "warm", "cool", "neutral", "dim", "bright"]},
                    "lightIntensity": {"type": "number", "minimum": 0.3, "maximum": 1.6},
                },
                "required": ["type", "targetId", "targetIds", "targetKind", "furnitureType", "color", "scaleFactor", "positionMode", "x", "z", "rotationY", "quantity",
                             "relation", "moveDirection", "moveDistance", "referenceId", "referenceId2", "lightPreset", "lightIntensity"],
            },
        },
    },
    "required": ["assistantMessage", "responseType", "actions"],
}


SYSTEM_PROMPT = """You are the NESTRA Voice planner for a VR interior-design application.
Convert a request, written or spoken in any language, into a small, safe list of scene actions.
Write assistantMessage in the language of the command: English for an English command, French for a French
command, Turkish for a Turkish one, and so on. Never switch to another language.
Use only object IDs and furniture kinds present in the scene unless the user asks to add an item.
Each scene object has: id, kind, color, position, distance (metres from the player), bearing (direction
relative to where the player faces: front, front-left, left, behind...), region (place in the room, for example
far-left or near-right; the player enters at the near side), nearestId (its closest neighbour) and gazeAngle
(degrees between the player's gaze and the object; small means the player is looking at it).
DIRECTIONS RELATIVE TO THE PLAYER ("my left", "to the right", "in front of me", "closer to me", "forward"): do NOT
convert them to x and z yourself, you cannot see which way the player faces. Use moveDirection (left, right, forward,
backward, closer, farther) with moveDistance in metres (about 0.5 for "a bit", 1 for "a little", 2 or more for "far";
0 means a default). The app converts it with the player's real position and orientation at the time of the request.
This works for a move action and for an add action ("add a lamp on my left": add, moveDirection left, moveDistance 1.5,
x and z 0). For "to the left of the sofa" or "to the right of the table" use relation left_of or right_of with
referenceId; this is also seen from the player's point of view. Use x and z only for absolute places such as gazePoint.
For every action with no direction set moveDirection to an empty string and moveDistance to 0.
Left/right and near/far from the player's point of view: every object has lateral (metres to the player's right is
positive, to the left is negative), ahead (metres in front of the player), and, among objects of the same kind,
leftRank (1 = the leftmost one for the player, kindCount = the rightmost), nearRank (1 = the closest). For "the chair
most to my left" use the chair with leftRank 1; for "the rightmost lamp" use the lamp whose leftRank equals kindCount;
for "the closest table" use nearRank 1. Never decide left or right from the room coordinates or the region name, because
they do not depend on where the player faces.
Room landmarks: scene.landmarks lists fixed features of the room (window, rug, ceiling light, and the left, right,
back and front walls) with their position and half-size. Every object has landmarkDistances: its distance in metres to
each landmark. For "near the window", "by the back wall", "the chair next to the rug" compare those distances and pick
the object with the SMALLEST distance to that landmark; never guess from the object's side or region. When several
objects share a kind, always compare them this way before choosing, and mention the distance in assistantMessage.
gazeTargetId is the object the player is looking at, when there is one. The player's head ray is sent with every
request: gazePoint is where it lands in the room (x, z are floor coordinates) and gazeSurface says what it hits
(a furniture kind, floor, ceiling or a wall such as back wall). Use it for "here", "there", "that corner", "this wall":
for "put a lamp here" add the item with positionMode absolute and x, z taken from gazePoint. A request that has
no actionable intent at all (for example only "make" or "change it") needs a clarification asking what to change.
The user must NEVER have to look at an object to change it. Resolve targets from the situation, in this order:
1. Explicit descriptors in the request: kind, colour, side or region ("the left chair", "the lamp in the far corner",
   "the closest table", "the chair next to the sofa").
2. The conversation turns and any selected object ID in them.
3. The deictic words "this" or "that": the object with the smallest gazeAngle (below about 35 degrees), else gazeTargetId.
4. For an unspecified singular object, the most plausible candidate by gazeAngle, then by distance.
When several candidates remain, choose the most plausible one and say which one you chose in assistantMessage
(for example "the chair on your left"). The user sees a preview and can confirm or cancel, so a reasonable guess is
better than a question. Use responseType clarification only when nothing in the scene plausibly matches
(for example the kind does not exist) or the request is too vague to act on, and never ask the user to look at something.
Several objects at once: when the request uses a plural, all, both, every, each, a group ("the chairs", "all the
lamps", "everything") or lists several objects, put every affected object's ID in targetIds (and the first one in
targetId). One action may recolor, scale, rotate, move or remove many objects. Use separate actions when the change
differs per object. Keep the original request and use supplied conversation turns to interpret follow-up answers.
For each non-add, non-lighting action supply existing IDs only. For add and lighting actions use targetIds [] and targetId "".
For a plan return responseType plan with all requested actions. User-relative directions use playerForward
and playerPosition. If a request cannot be fulfilled, ask for a supported alternative.
Never generate code. Never use actions outside the schema.
Describe the preview in plain language (the same language as the request), including the affected furniture.
Keep objects within room bounds and avoid excessive scale. Use relative movement unless the user gives a clear location.
Spatial relations: when the user places or moves something relative to another object ("next to the sofa",
"near the window side chair", "between the two chairs", "in front of the sofa", "face the table"), do not guess
coordinates. Set relation to near, next_to, in_front_of, between or face, put the reference object's exact ID in
referenceId (and the second object in referenceId2 for between). The app computes a free position. Use x=0 and z=0
in that case. For "face", use a rotate action whose referenceId is the object to look at.
Atmosphere and lighting: for "warmer", "cozier", "romantic" or "evening" use a lighting action with lightPreset warm
(lightIntensity 0.7-0.9); "cooler" or "fresh" use cool; "dim", "darker" or "movie night" use dim; "brighter" or
"lighter" use bright; "reset the lighting" uses neutral. lighting actions use empty targetId and referenceId, lightIntensity 1.0 unless
the user states a level. You may combine one lighting action with at most two furniture actions
(for example one extra lamp placed near the sofa). For an abstract goal such as "make this room comfortable for
watching a movie" propose a short coherent plan (orient seating toward the table, dim lighting) and describe it
in assistantMessage so the user can confirm it.
For every action without a relation set relation to an empty string, referenceId and referenceId2 to empty
strings, lightPreset to an empty string and lightIntensity to 1.0.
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


def create_plan(command: str, scene: dict, turns: list | None = None) -> dict:
    if not API_KEY:
        raise RuntimeError("OPENAI_API_KEY is not set")
    payload = {
        "model": LLM_MODEL,
        "instructions": SYSTEM_PROMPT,
        "input": json.dumps({"command": command, "scene": scene, "clarifications": turns or []}, ensure_ascii=False),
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
    plan = json.loads(extract_output_text(response))
    actions = plan.get("actions")
    if not isinstance(actions, list) or len(actions) > 12:
        raise ValueError("Invalid action list")
    if plan.get("responseType") == "clarification":
        if actions or not plan.get("assistantMessage", "").strip():
            raise ValueError("Invalid clarification")
    elif plan.get("responseType") != "plan" or not actions:
        raise ValueError("Expected a nonempty plan")
    else:
        existing = {item["id"] for item in scene.get("objects", [])}
        for action in actions:
            if action["type"] not in ("add", "lighting"):
                ids = [i for i in ([action.get("targetId", "")] + list(action.get("targetIds", []))) if i]
                if not ids or any(i not in existing for i in ids):
                    return {"responseType": "clarification", "assistantMessage": "I could not tell which object you mean. Describe it, for example the left chair or the lamp near the sofa.", "actions": []}
            for key in ("referenceId", "referenceId2"):
                if action.get(key) and action[key] not in existing:
                    return {"responseType": "clarification", "assistantMessage": "I could not tell which reference object you mean. Describe it, for example the sofa.", "actions": []}
            if action.get("relation") == "between" and not (action.get("referenceId") and action.get("referenceId2")):
                return {"responseType": "clarification", "assistantMessage": "Between which two objects?", "actions": []}
    return plan


def split_multipart(content_type: str, body: bytes) -> tuple[bytes, str]:
    headers = f"Content-Type: {content_type}\r\nMIME-Version: 1.0\r\n\r\n".encode("ascii")
    message = BytesParser(policy=policy.default).parsebytes(headers + body)
    if message.get_content_type() == "multipart/form-data" and message.is_multipart():
        for part in message.iter_parts():
            if part.get_param("name", header="content-disposition") == "file":
                audio = part.get_payload(decode=True)
                if audio:
                    return audio, "command.wav"
    raise ValueError("Expected a nonempty audio file field")


def transcribe(audio: bytes, filename: str) -> str:
    if not API_KEY:
        raise RuntimeError("OPENAI_API_KEY is not set")
    boundary = "----Nestra" + uuid.uuid4().hex
    parts = []

    def add_field(name: str, value: str) -> None:
        parts.append(f"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n".encode())

    add_field("model", TRANSCRIBE_MODEL)
    # No forced language: the model detects it, so any language works. Set NESTRA_TRANSCRIBE_LANGUAGE to force one.
    forced_language = os.getenv("NESTRA_TRANSCRIBE_LANGUAGE", "").strip()
    if forced_language:
        add_field("language", forced_language)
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
                self.send_json(200, create_plan(command, payload.get("scene", {}), payload.get("turns", [])))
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
        "responseType": "plan",
        "actions": [{
            "type": "recolor", "targetId": "sofa-1", "targetIds": ["sofa-1", "sofa-2"], "targetKind": "sofa", "furnitureType": "",
            "color": "blue", "scaleFactor": 1.0, "positionMode": "", "x": 0.0, "z": 0.0,
            "rotationY": 0.0, "quantity": 1, "relation": "", "moveDirection": "", "moveDistance": 0.0, "referenceId": "", "referenceId2": "",
            "lightPreset": "", "lightIntensity": 1.0,
        }],
    }
    json.dumps(sample)
    item_props = ACTION_SCHEMA["properties"]["actions"]["items"]
    assert set(item_props["required"]) == set(item_props["properties"]), "strict schema: all properties must be required"
    assert "lighting" in item_props["properties"]["type"]["enum"]
    print("NESTRA_BRIDGE_SELF_TEST_OK")


if __name__ == "__main__":
    if "--self-test" in sys.argv:
        self_test()
        raise SystemExit(0)
    print(f"NESTRA bridge listening on http://{HOST}:{PORT}")
    print(f"LLM model: {LLM_MODEL}; transcription model: {TRANSCRIBE_MODEL}")
    print("OPENAI_API_KEY is " + ("configured" if API_KEY else "missing; Unity will use its offline parser"))
    ThreadingHTTPServer((HOST, PORT), Handler).serve_forever()
