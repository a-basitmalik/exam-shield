"""Exercise device connection and candidate login from one isolated demo client."""

import http.cookiejar
import json
import os
import secrets
import socket
import sys
import urllib.error
import urllib.parse
import urllib.request


base = os.environ["EXAMSHIELD_DEMO_URL"].rstrip("/")
if urllib.parse.urlsplit(base).hostname not in {"127.0.0.1", "host.docker.internal", "localhost"}:
    raise SystemExit("Use a local disposable demo server.")

roll = sys.argv[1]
station = socket.gethostname()
opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
token = secrets.token_hex(32)
enrollment = os.environ["EXAMSHIELD_QA_ENROLLMENT"]


def request(path, body=None):
    headers = {
        "Content-Type": "application/json",
        "X-ExamShield-Device": token,
        "X-ExamShield-Client": "candidate",
    }
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(base + "/api/candidate/" + path, data, headers)
    try:
        with opener.open(req, timeout=8) as response:
            return response.status, json.load(response)
    except urllib.error.HTTPError as error:
        return error.code, {}


status, record = request("workstation", {"name": station, "platform": "Linux QA", "version": "1.3", "enrollmentCode": enrollment})
assert status == 200 and record["id"], (station, status)
again, second = request("workstation", {"name": station, "platform": "Linux QA", "version": "1.3"})
assert again == 200 and second["id"] == record["id"], (station, again)
status, who = request("login", {"number": roll, "pin": "1234"})
assert status == 200 and who["number"] == roll, (station, status)
status, profile = request("me")
assert status == 200 and not profile["identityVerified"], (station, status)
status, _ = request("tests")
assert status == 428, (station, status)
print(f"PASS {station} / {roll}: stable registration, isolated sign-in, check-in gate enforced")
