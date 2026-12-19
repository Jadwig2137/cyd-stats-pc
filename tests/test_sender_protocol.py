import importlib.util
import io
import logging
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest import mock

from PIL import Image

import config_manager
import send_stats


class SenderProtocolTests(unittest.TestCase):
    def test_import_does_not_configure_file_logging_and_missing_requests_has_all_verbs(self):
        spec = importlib.util.spec_from_file_location(
            "send_stats_isolated_test",
            Path(__file__).resolve().parents[1] / "send_stats.py",
        )
        module = importlib.util.module_from_spec(spec)
        with mock.patch.dict(sys.modules, {"requests": None}), mock.patch.object(
            logging, "basicConfig"
        ) as basic_config:
            spec.loader.exec_module(module)
        basic_config.assert_not_called()
        self.assertIsNone(module.requests)
        self.assertIsNone(module._last_weather_check)
        self.assertIsNone(module._last_temperature_check)
        self.assertIsNone(module._sender_address_checked_at)
        self.assertIsNone(module._capabilities_checked_at)
        for verb in ("get", "post", "put"):
            with self.assertRaisesRegex(RuntimeError, "requests"):
                getattr(module.session, verb)("http://example.invalid")

    def test_smtc_playback_status_mapping_and_timeline_sanitization(self):
        expected = {0: "none", 1: "stopped", 2: "stopped", 3: "stopped", 4: "playing", 5: "paused", 99: "unknown"}
        for raw, label in expected.items():
            self.assertEqual(send_stats._map_playback_status(raw), label)

        self.assertEqual(send_stats._sanitize_media_timeline(120.5, 100.0), (100.0, 100.0))
        self.assertEqual(send_stats._sanitize_media_timeline(-1.0, 0.0), (None, None))
        self.assertEqual(send_stats._sanitize_media_timeline(700000.0, 700000.0), (None, None))

    def test_await_winrt_op_cancels_and_closes_on_timeout(self):
        async_status = types.SimpleNamespace(COMPLETED=1, STARTED=0)
        op = mock.Mock()
        op.wait.return_value = 0
        with self.assertRaises(TimeoutError):
            send_stats._await_winrt_op(op, async_status, timeout=0.1)
        op.cancel.assert_called_once()
        op.close.assert_called_once()

    def test_read_media_thumbnail_sync_closes_stream_and_rejects_oversized(self):
        async_status = types.SimpleNamespace(COMPLETED=1)

        class FakeOp:
            def __init__(self, result):
                self._result = result

            def wait(self, _timeout):
                return 1

            def get_results(self):
                return self._result

            def close(self):
                return None

        zero_stream = mock.Mock(size=0)
        thumb = mock.Mock()
        thumb.open_read_async.return_value = FakeOp(zero_stream)
        self.assertEqual(send_stats._read_media_thumbnail_sync(thumb, mock.Mock(), async_status), (None, None))
        zero_stream.close.assert_called_once()

        big_stream = mock.Mock(size=2 * 1024 * 1024 + 1)
        thumb.open_read_async.return_value = FakeOp(big_stream)
        reader_cls = mock.Mock()
        self.assertEqual(send_stats._read_media_thumbnail_sync(thumb, reader_cls, async_status), (None, None))
        reader_cls.assert_not_called()
        big_stream.close.assert_called_once()

        err_stream = mock.Mock(size=64)
        thumb.open_read_async.return_value = FakeOp(err_stream)
        reader_instance = mock.MagicMock()
        reader_instance.__enter__.return_value = reader_instance
        reader_instance.load_async.side_effect = RuntimeError("stream reset")
        reader_cls = mock.Mock(return_value=reader_instance)
        self.assertEqual(send_stats._read_media_thumbnail_sync(thumb, reader_cls, async_status), (None, None))
        reader_instance.__exit__.assert_called_once()
        err_stream.close.assert_called_once()

    def test_usb_telemetry_does_not_duplicate_over_http_and_drains_commands(self):
        class Usb:
            def send_telemetry(self, payload):
                return True

            def drain_commands(self):
                return ["next", "invalid-ignored"]

        fake_session = mock.Mock()
        with mock.patch.object(send_stats, "CONNECTION_MODE", "usb_preferred"), mock.patch.object(
            send_stats, "_connect_usb", return_value=Usb()
        ), mock.patch.object(send_stats, "session", fake_session), mock.patch.object(
            send_stats.threading, "Thread"
        ) as thread_cls:
            self.assertTrue(send_stats.send_telemetry({"version": 2}))
        fake_session.post.assert_not_called()
        thread_cls.assert_called_once_with(target=send_stats._media_command, args=("next",), daemon=True)
        thread_cls.return_value.start.assert_called_once()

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

    def test_successful_usb_operations_break_timeout_streak(self):
        usb = mock.Mock(connected=True)
        usb.status.return_value = {"capabilities": ["display_config", "media_artwork"]}
        timeout = send_stats.device_transport.TransportError("serial response timed out")
        usb.send_telemetry.side_effect = timeout
        with mock.patch.multiple(
            send_stats, CONNECTION_MODE="usb_preferred", _serial_transport=None,
            _active_transport="usb", _usb_retry_after=0, _usb_consecutive_timeouts=0,
            _capabilities_checked_at=None, _device_capabilities=set(), _device_artwork_id=None,
            _last_artwork_id=None, _display_config_hash=None,
        ), mock.patch.object(send_stats.device_transport, "SerialTransport") as transport, mock.patch.object(
            send_stats, "_connect_usb", return_value=usb
        ), mock.patch.object(config_manager, "load_display_sync", return_value=None), mock.patch.object(
            config_manager, "save_display_sync"
        ), mock.patch.object(
            send_stats, "_select_wifi_after_usb_failure"
        ) as fallback, mock.patch.object(send_stats, "session"):
            transport.return_value.connect.return_value = usb
            for operation, action in (
                ("connect", lambda: send_stats._connect_usb_sync(force=True)),
                ("status", lambda: send_stats.refresh_device_capabilities(force=True)),
                ("display", send_stats.push_display_config),
                ("artwork", lambda: send_stats.send_artwork({"artwork_id": "cover", "_artwork_bytes": b"jpg"})),
            ):
                with self.subTest(operation=operation):
                    send_stats._usb_consecutive_timeouts = 2
                    self.assertTrue(action())
                    self.assertFalse(send_stats.send_telemetry({"version": 2}))
                    self.assertEqual(send_stats._usb_consecutive_timeouts, 1)
                    fallback.assert_not_called()
            usb.status.assert_called_once()
            usb.send_display_config.assert_called_once()
            usb.send_artwork.assert_called_once()

    def test_usb_preferred_keeps_usb_across_transient_timeouts(self):
        class FlakyUsb:
            def __init__(self):
                self.fail = True

            def send_telemetry(self, payload):
                if self.fail:
                    raise send_stats.device_transport.TransportError("serial response timed out")
                return True

            def drain_commands(self):
                return []

        usb = FlakyUsb()
        ok_resp = mock.Mock()
        ok_resp.raise_for_status.return_value = None
        fake_session = mock.Mock()
        fake_session.post.return_value = ok_resp

        with mock.patch.object(send_stats, "CONNECTION_MODE", "usb_preferred"), mock.patch.object(
            send_stats, "_connect_usb", return_value=usb
        ), mock.patch.object(send_stats, "_usb_consecutive_timeouts", 0), mock.patch.object(
            send_stats, "_select_wifi_after_usb_failure"
        ) as fallback, mock.patch.object(send_stats, "session", fake_session):
            self.assertFalse(send_stats.send_telemetry({"version": 2}))
            self.assertFalse(send_stats.send_telemetry({"version": 2}))
            fallback.assert_not_called()
            fake_session.post.assert_not_called()

            usb.fail = False
            self.assertTrue(send_stats.send_telemetry({"version": 2}))
            self.assertEqual(send_stats._usb_consecutive_timeouts, 0)

            usb.fail = True
            self.assertFalse(send_stats.send_telemetry({"version": 2}))
            self.assertFalse(send_stats.send_telemetry({"version": 2}))
            fallback.assert_not_called()
            self.assertTrue(send_stats.send_telemetry({"version": 2}))
            fallback.assert_called_once()
            fake_session.post.assert_called_once()

    def test_usb_only_never_falls_back_to_wifi(self):
        fake_session = mock.Mock()
        with mock.patch.object(send_stats, "CONNECTION_MODE", "usb_only"), mock.patch.object(
            send_stats, "_connect_usb", return_value=None
        ), mock.patch.object(send_stats, "session", fake_session):
            self.assertFalse(send_stats.send_telemetry({"version": 2}))
        fake_session.post.assert_not_called()

    def test_mdns_fallback_switches_after_three_failures_and_rechecks_primary(self):
        fake_session = mock.Mock()
        fake_session.post.side_effect = OSError("unreachable")
        with mock.patch.object(send_stats, "ESP32_IP", "192.168.1.22"), mock.patch.object(
            send_stats, "_active_http_host", "192.168.1.22"
        ), mock.patch.object(send_stats, "_http_failures", 0), mock.patch.object(
            send_stats, "_primary_host_retry_at", 0.0
        ), mock.patch.object(send_stats, "CONNECTION_MODE", "wifi_only"), mock.patch.object(
            send_stats, "session", fake_session
        ), mock.patch.object(
            send_stats.time, "monotonic", return_value=100.0
        ):
            for _ in range(3):
                self.assertFalse(send_stats.send_telemetry({"version": 2}))
            self.assertEqual(send_stats._current_http_host(), send_stats.MDNS_HOST)

            with mock.patch.object(send_stats.time, "monotonic", return_value=161.0):
                self.assertEqual(send_stats._current_http_host(), "192.168.1.22")
                ok_resp = mock.Mock()
                ok_resp.raise_for_status.return_value = None
                fake_session.post.side_effect = None
                fake_session.post.return_value = ok_resp
                self.assertTrue(send_stats.send_telemetry({"version": 2}))
            self.assertEqual(send_stats._active_http_host, "192.168.1.22")
            self.assertEqual(send_stats._http_failures, 0)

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

    def test_telemetry_gates_http_commands_when_listener_is_not_running(self):
        with mock.patch.object(send_stats, "COMMAND_TOKEN", "token-12345678901234"), mock.patch.object(
            send_stats, "_command_server", None
        ), mock.patch.object(send_stats, "_active_transport", "wifi"):
            payload = send_stats.build_telemetry(
                {"cpu": {}, "memory": {}, "network": {}, "disk": {}, "uptime_s": 1},
                {},
                {"state": "paused", "artwork_id": "abc123"},
            )
        self.assertEqual(payload["version"], 2)
        self.assertEqual(payload["media"]["artwork_id"], "abc123")
        self.assertNotIn("_artwork_bytes", payload["media"])
        self.assertIsNone(payload["sender"]["media_command_port"])
        self.assertIsNone(payload["sender"]["media_command_url"])

    def test_local_sender_address_runs_when_uptime_is_below_refresh_interval(self):
        fake_sock = mock.MagicMock()
        fake_sock.__enter__.return_value = fake_sock
        fake_sock.getsockname.return_value = ("192.168.1.10", 12345)
        with mock.patch.object(send_stats, "_sender_address_checked_at", None), mock.patch.object(
            send_stats, "_cached_sender_address", None
        ), mock.patch.object(send_stats.time, "monotonic", return_value=5.0), mock.patch.object(
            send_stats.socket, "socket", return_value=fake_sock
        ):
            self.assertEqual(send_stats._local_sender_address(), "192.168.1.10")
        fake_sock.__exit__.assert_called_once()

    def test_capability_negotiation_and_non_clobbering_display_sync(self):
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
        display_cfg = dict(config_manager.default_settings()["display"])
        with tempfile.TemporaryDirectory() as tmpdir:
            sync_file = Path(tmpdir) / ".display_sync.json"
            with mock.patch.object(config_manager, "DISPLAY_SYNC_PATH", sync_file), mock.patch.object(
                send_stats, "_display_settings", display_cfg
            ), mock.patch.object(send_stats, "session", fake), mock.patch.object(
                send_stats, "requests", object()
            ), mock.patch.object(send_stats, "CONNECTION_MODE", "wifi_only"), mock.patch.object(
                send_stats, "_connect_usb", return_value=None
            ), mock.patch.object(
                send_stats, "_active_transport", "wifi"
            ), mock.patch.object(send_stats, "_serial_transport", None), mock.patch.object(
                send_stats, "_device_capabilities", set()
            ), mock.patch.object(
                send_stats, "_capabilities_checked_at", None
            ), mock.patch.object(
                send_stats, "_display_config_hash", None
            ):
                self.assertIn("media_artwork", send_stats.refresh_device_capabilities(force=True))
                self.assertTrue(send_stats.push_display_config(force=True))
                self.assertEqual(fake.puts, 1)
                self.assertTrue(sync_file.exists())

                # Simulate sender restart (_display_config_hash reset to None): skips push
                send_stats._display_config_hash = None
                self.assertTrue(send_stats.push_display_config(force=False))
                self.assertEqual(fake.puts, 1)

                # Changing display settings triggers push and updates sync file
                changed = dict(display_cfg, theme="monochrome")
                with mock.patch.object(send_stats, "_display_settings", changed):
                    self.assertTrue(send_stats.push_display_config(force=False))
                self.assertEqual(fake.puts, 2)
                self.assertEqual(
                    config_manager.load_display_sync(sync_file),
                    config_manager.display_config_digest(changed),
                )

    def test_push_display_config_uses_usb_transport_when_connected(self):
        usb = mock.Mock(connected=True)
        usb.status.return_value = {"capabilities": ["display_config"]}
        with tempfile.TemporaryDirectory() as tmpdir:
            sync_file = Path(tmpdir) / ".display_sync.json"
            with mock.patch.object(config_manager, "DISPLAY_SYNC_PATH", sync_file), mock.patch.object(
                send_stats, "CONNECTION_MODE", "usb_only"
            ), mock.patch.object(
                send_stats, "_connect_usb", return_value=usb
            ), mock.patch.object(send_stats, "_active_transport", "usb"), mock.patch.object(
                send_stats, "_serial_transport", usb
            ), mock.patch.object(send_stats, "_device_capabilities", set()), mock.patch.object(
                send_stats, "_capabilities_checked_at", None
            ), mock.patch.object(send_stats, "_display_config_hash", None):
                self.assertTrue(send_stats.push_display_config(force=True))
        usb.send_display_config.assert_called_once()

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
        ), mock.patch.object(send_stats, "CONNECTION_MODE", "wifi_only"), mock.patch.object(
            send_stats, "_connect_usb", return_value=None
        ), mock.patch.object(
            send_stats, "_active_transport", "wifi"
        ), mock.patch.object(send_stats, "_serial_transport", None), mock.patch.object(
            send_stats, "_device_capabilities", set()
        ), mock.patch.object(
            send_stats, "_device_artwork_id", None
        ), mock.patch.object(
            send_stats, "_capabilities_checked_at", None
        ), mock.patch.object(
            send_stats, "_last_artwork_id", "same-id"
        ):
            self.assertTrue(send_stats.send_artwork(media))
            self.assertEqual(fake.posts, 1)
            self.assertEqual(send_stats._device_artwork_id, "same-id")


if __name__ == "__main__":
    unittest.main()
