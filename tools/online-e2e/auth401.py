"""A local test endpoint that refuses every request with HTTP 401 (basic auth), for the Online login dialog check.
Usage: python tools/online-e2e/auth401.py PORT LOGFILE  -- logs each request's path and whether it carried an
Authorization header (the user name only, never the password)."""
import base64, sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

port, log = int(sys.argv[1]), sys.argv[2]

class H(BaseHTTPRequestHandler):
    def do_GET(self):
        auth = self.headers.get("Authorization", "")
        user = ""
        if auth.startswith("Basic "):
            try: user = base64.b64decode(auth[6:]).decode().split(":", 1)[0]
            except Exception: user = "?"
        with open(log, "a") as f: f.write(f"{self.path} auth_user={user or '-'}\n")
        self.send_response(401)
        self.send_header("WWW-Authenticate", 'Basic realm="h5reborn"')
        self.send_header("Content-Length", "0")
        self.end_headers()
    def log_message(self, *a): pass

ThreadingHTTPServer(("127.0.0.1", port), H).serve_forever()
