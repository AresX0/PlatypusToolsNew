import importlib.util
import sys
import types
import unittest
from pathlib import Path

sys.dont_write_bytecode = True

auth = types.ModuleType("websockify.auth_plugins")
auth.AuthenticationError = type("AuthenticationError", (Exception,), {})
auth.BasicHTTPAuth = object
proxy = types.ModuleType("websockify.websocketproxy")
proxy.ProxyRequestHandler = object
proxy.WebSocketProxy = object
sys.modules["websockify"] = types.ModuleType("websockify")
sys.modules["websockify.auth_plugins"] = auth
sys.modules["websockify.websocketproxy"] = proxy

viewer_path = (
    Path(__file__).resolve().parent.parent
    / "PlatypusTools.UI"
    / "Assets"
    / "SecureBrowser"
    / "browser"
    / "viewer.py"
)
spec = importlib.util.spec_from_file_location("secure_browser_viewer", viewer_path)
viewer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(viewer)


class ViewerOriginTests(unittest.TestCase):
    def test_only_same_origin_is_allowed(self):
        self.assertTrue(viewer.allowed_websocket_origin("http://127.0.0.1:8124", "127.0.0.1:8124"))
        for origin in (
            "http://127.0.0.1:8123",
            "http://attacker.example",
            "https://127.0.0.1:8124",
            "http://user@127.0.0.1:8124",
            "http://127.0.0.1:not-a-port",
            "null",
            "",
        ):
            with self.subTest(origin=origin):
                self.assertFalse(viewer.allowed_websocket_origin(origin, "127.0.0.1:8124"))


if __name__ == "__main__":
    unittest.main()
