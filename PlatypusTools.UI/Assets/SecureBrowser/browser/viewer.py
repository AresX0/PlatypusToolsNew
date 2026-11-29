"""Authenticated local display and one-way guest audio, using websockify."""

import os
import subprocess
from urllib.parse import urlsplit

from websockify.auth_plugins import AuthenticationError, BasicHTTPAuth
from websockify.websocketproxy import ProxyRequestHandler, WebSocketProxy


def allowed_websocket_origin(origin: str, host: str) -> bool:
    try:
        parsed_origin = urlsplit(origin)
        parsed_host = urlsplit("http://" + host)
        return (
            parsed_origin.scheme == "http"
            and parsed_origin.hostname == "127.0.0.1"
            and parsed_host.hostname == "127.0.0.1"
            and parsed_host.port is not None
            and parsed_origin.port == parsed_host.port
            and not parsed_origin.username and not parsed_origin.password
            and not parsed_host.username and not parsed_host.password
            and not parsed_host.path and not parsed_host.query and not parsed_host.fragment
            and not parsed_origin.path and not parsed_origin.query and not parsed_origin.fragment
        )
    except ValueError:
        return False


class Viewer(ProxyRequestHandler):
    def do_GET(self) -> None:
        if self.headers.get("Upgrade", "").lower() == "websocket":
            if not allowed_websocket_origin(
                    self.headers.get("Origin", ""), self.headers.get("Host", "")):
                self.send_response(403)
                self.send_header("Connection", "close")
                self.end_headers()
                return
        if urlsplit(self.path).path != "/audio":
            super().do_GET()
            return
        try:
            self.auth_connection()
        except AuthenticationError:
            return
        with subprocess.Popen(
            ["ffmpeg", "-nostdin", "-loglevel", "error", "-f", "pulse", "-i", "research.monitor",
             "-f", "mp3", "-codec:a", "libmp3lame", "-b:a", "128k", "pipe:1"],
            stdout=subprocess.PIPE,
        ) as audio:
            try:
                self.send_response(200)
                self.send_header("Content-Type", "audio/mpeg")
                self.send_header("Cache-Control", "no-store")
                self.send_header("Connection", "close")
                self.end_headers()
                while chunk := audio.stdout.read(4096):
                    self.wfile.write(chunk)
                    self.wfile.flush()
                if audio.poll() not in (None, 0):
                    self.log_error("Guest audio encoder failed")
            except OSError:
                self.log_message("Guest audio listener disconnected")
            finally:
                audio.terminate()
                audio.wait(timeout=10)


if __name__ == "__main__":
    WebSocketProxy(
        RequestHandlerClass=Viewer, listen_host="0.0.0.0", listen_port=5800,
        target_host="127.0.0.1", target_port=5900, web="/usr/share/novnc",
        web_auth=True, auth_plugin=BasicHTTPAuth("researcher:" + os.environ["VIEW_PASSWORD"]),
    ).start_server()
