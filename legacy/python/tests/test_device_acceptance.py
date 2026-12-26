import unittest
from contextlib import redirect_stdout
from io import StringIO
from types import SimpleNamespace
from unittest.mock import patch

from scripts import device_acceptance


class DeviceAcceptanceTests(unittest.TestCase):
    def run_acceptance(self, initial, intended, ignored_writes=()):
        display = {"theme": "cyberpunk", "layout": "balanced"}
        if intended is not None:
            display["trend_seconds"] = intended
        settings = {
            "esp32": {"ip": "192.0.2.1"},
            "security": {"telemetry_token": "fake-telemetry", "media_control_token": "fake-media"},
            "display": display,
        }
        trend_seconds = initial
        writes = []

        def response(code, payload=None):
            return SimpleNamespace(status_code=code, text="", json=lambda: payload)

        def get(url, headers=None, params=None, timeout=None):
            if url.endswith("/status"):
                return response(200, {
                    "display": {"trend_seconds": trend_seconds},
                    "capabilities": ["display_config", "media_artwork", "animations"],
                    "performance": dict.fromkeys(
                        ("full_redraws", "partial_redraws", "max_render_ms", "max_loop_gap_ms", "min_free_heap"), 0
                    ),
                })
            if not headers:
                return response(401)
            return response(400 if params["action"] == "invalid" else 202)

        def put(url, json, headers=None, timeout=None):
            nonlocal trend_seconds
            if not headers:
                return response(401)
            if json["theme"] == "invalid":
                return response(400)
            writes.append(json["trend_seconds"])
            if len(writes) not in ignored_writes:
                trend_seconds = json["trend_seconds"]
            return response(200)

        replies = [response(code) for code in (401, 401, 400, 400, 400, 200, 200)]
        output = StringIO()
        with (
            patch.object(device_acceptance.config_manager, "load_settings", return_value=settings),
            patch.object(device_acceptance.config_manager, "validate_settings"),
            patch.object(device_acceptance.requests, "get", side_effect=get),
            patch.object(device_acceptance.requests, "put", side_effect=put),
            patch.object(device_acceptance.requests, "post", side_effect=replies),
            redirect_stdout(output),
        ):
            error = None
            try:
                device_acceptance.main()
            except AssertionError as caught:
                error = str(caught)
        return writes, trend_seconds, output.getvalue(), error

    def test_ignored_probe_fails_even_when_intended_value_matches_initial_status(self):
        for intended in (None, 300):
            with self.subTest(intended=intended):
                writes, final, output, error = self.run_acceptance(300, intended, ignored_writes=(1,))
                self.assertEqual(writes, [60, 300])
                self.assertEqual(final, 300)
                self.assertEqual(error, "status did not report the changed trend_seconds")
                self.assertNotIn("PASS legacy trend_seconds round trip", output)

    def test_changed_value_is_read_back_and_intended_value_is_restored(self):
        for initial, intended in ((300, None), (60, 60), (60, 300)):
            with self.subTest(initial=initial, intended=intended):
                writes, final, output, error = self.run_acceptance(initial, intended)
                self.assertEqual(writes, [60 if initial == 300 else 300, intended or initial])
                self.assertEqual(final, intended or initial)
                self.assertIsNone(error)
                self.assertIn("PASS legacy trend_seconds round trip", output)

    def test_ignored_restoration_fails(self):
        writes, final, output, error = self.run_acceptance(300, None, ignored_writes=(2,))
        self.assertEqual(writes, [60, 300])
        self.assertEqual(final, 60)
        self.assertEqual(error, "status did not report the restored trend_seconds")
        self.assertNotIn("PASS legacy trend_seconds round trip", output)
