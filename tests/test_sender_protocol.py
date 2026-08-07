import io
import unittest
from unittest import mock

from PIL import Image

import send_stats


class SenderProtocolTests(unittest.TestCase):
    def test_usb_telemetry_does_not_duplicate_over_http(self):
        class Usb:
            def send_telemetry(self, payload):
                return True

            def drain_commands(self):
                return []

        fake_session = mock.Mock()
        with mock.patch.object(send_stats, "CONNECTION_MODE", "usb_preferred"), mock.patch.object(
            send_stats, "_connect_usb", return_value=Usb()
        ), mock.patch.object(send_stats, "session", fake_session):
            self.assertTrue(send_stats.send_telemetry({"version": 2}))
        fake_session.post.assert_not_called()

    def test_usb_preferred_falls_back_to_wifi(self):
        class Usb:
            def send_telemetry(self, payload):
                raise OSError("unplugged")

        response = mock.Mock()
        response.raise_for_status.return_value = None
        fake_session = mock.Mock()
        fake_session.post.return_value = response
        with mock.patch.object(send_stats, "CONNECTION_MODE", "usb_preferred"), mock.patch.object(
            send_stats, "_connect_usb", return_value=Usb()
        ), mock.patch.object(send_stats, "_select_wifi_after_usb_failure"), mock.patch.object(
            send_stats, "session", fake_session
        ):
            self.assertTrue(send_stats.send_telemetry({"version": 2}))
        fake_session.post.assert_called_once()

    def test_usb_only_never_falls_back_to_wifi(self):
        fake_session = mock.Mock()
        with mock.patch.object(send_stats, "CONNECTION_MODE", "usb_only"), mock.patch.object(
            send_stats, "_connect_usb", return_value=None
        ), mock.patch.object(send_stats, "session", fake_session):
            self.assertFalse(send_stats.send_telemetry({"version": 2}))
        fake_session.post.assert_not_called()

    def test_artwork_is_resized_bounded_jpeg_with_stable_hash(self):
        source = io.BytesIO()
        Image.new("RGB", (640, 480), (230, 20, 90)).save(source, format="PNG")
        first, first_id = send_stats.prepare_artwork(source.getvalue())
        second, second_id = send_stats.prepare_artwork(source.getvalue())
        self.assertEqual(first[:2], b"\xff\xd8")
        self.assertLessEqual(len(first), 24 * 1024)
        self.assertEqual((first, first_id), (second, second_id))
        with Image.open(io.BytesIO(first)) as image:
            self.assertEqual(image.size, (112, 112))

    def test_telemetry_contains_optional_artwork_id(self):
        payload = send_stats.build_telemetry(
            {"cpu": {}, "memory": {}, "network": {}, "disk": {}, "uptime_s": 1},
            {},
            {"state": "paused", "artwork_id": "abc123"},
        )
        self.assertEqual(payload["version"], 2)
        self.assertEqual(payload["media"]["artwork_id"], "abc123")
        self.assertNotIn("_artwork_bytes", payload["media"])

    def test_capability_negotiation_gates_optional_endpoints(self):
        class Response:
            def raise_for_status(self):
                return None

            def json(self):
                return {"capabilities": ["display_config", "media_artwork"]}

        class Session:
            def __init__(self):
                self.puts = 0

            def get(self, *args, **kwargs):
                return Response()

            def put(self, *args, **kwargs):
                self.puts += 1
                return Response()

        fake = Session()
        with mock.patch.object(send_stats, "session", fake), mock.patch.object(
            send_stats, "requests", object()
        ), mock.patch.object(send_stats, "_connect_usb", return_value=None), mock.patch.object(
            send_stats, "_active_transport", "wifi"
        ), mock.patch.object(send_stats, "_serial_transport", None):
            send_stats._device_capabilities = set()
            send_stats._capabilities_checked_at = 0
            send_stats._display_config_hash = None
            self.assertIn("media_artwork", send_stats.refresh_device_capabilities(force=True))
            self.assertTrue(send_stats.push_display_config(force=True))
            self.assertTrue(send_stats.push_display_config())
            self.assertEqual(fake.puts, 1)

    def test_artwork_is_resent_when_device_cache_was_lost(self):
        class Response:
            def raise_for_status(self):
                return None

            def json(self):
                return {"capabilities": ["media_artwork"], "cached_artwork_id": ""}

        class Session:
            def __init__(self):
                self.posts = 0

            def get(self, *args, **kwargs):
                return Response()

            def post(self, *args, **kwargs):
                self.posts += 1
                return Response()

        fake = Session()
        media = {"artwork_id": "same-id", "_artwork_bytes": b"\xff\xd8jpeg"}
        with mock.patch.object(send_stats, "session", fake), mock.patch.object(
            send_stats, "requests", object()
        ), mock.patch.object(send_stats, "_connect_usb", return_value=None), mock.patch.object(
            send_stats, "_active_transport", "wifi"
        ), mock.patch.object(send_stats, "_serial_transport", None):
            send_stats._device_capabilities = set()
            send_stats._device_artwork_id = None
            send_stats._capabilities_checked_at = 0
            send_stats._last_artwork_id = "same-id"
            self.assertTrue(send_stats.send_artwork(media))
            self.assertEqual(fake.posts, 1)
            self.assertEqual(send_stats._device_artwork_id, "same-id")


if __name__ == "__main__":
    unittest.main()
