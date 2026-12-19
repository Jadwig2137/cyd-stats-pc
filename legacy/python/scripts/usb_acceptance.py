"""Exercise the framed USB protocol after flashing a physical CYD."""

import sys
from io import BytesIO
from pathlib import Path

from PIL import Image

PROJECT_ROOT = Path(__file__).resolve().parents[1]
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

import config_manager
import device_transport


def expect_nack(callable_fn, label):
    try:
        callable_fn()
    except device_transport.TransportError as exc:
        print(f"PASS {label}: rejected ({exc})")
        return
    raise AssertionError(f"{label}: expected device rejection (NACK)")


def main():
    settings = config_manager.load_settings()
    config_manager.validate_settings(settings)
    connection = settings["connection"]
    mode = connection["mode"]
    if mode == "wifi_only":
        raise RuntimeError("select USB only or USB preferred in pc_app.py first")

    port = connection.get("serial_port", "auto")
    expect_nack(
        lambda: device_transport.SerialTransport("wrong-token-00000000", port, timeout=1.0).connect(),
        "USB authentication",
    )

    transport = device_transport.SerialTransport(
        settings["security"]["telemetry_token"],
        port,
    ).connect()
    try:
        transport.configure(mode)
        status = transport.status()
        required = {"display_config", "media_artwork", "serial_transport", "transport_mode"}
        missing = required - set(status.get("capabilities") or [])
        if missing:
            raise AssertionError(f"missing capabilities: {sorted(missing)}")
        performance_fields = {"full_redraws", "partial_redraws", "max_render_ms", "max_loop_gap_ms", "min_free_heap"}
        performance = status.get("performance") or {}
        if not performance_fields.issubset(performance):
            raise AssertionError(f"missing performance diagnostics: {sorted(performance_fields - set(performance))}")
        if status.get("transport_mode") != mode:
            raise AssertionError(f"device mode is {status.get('transport_mode')}, expected {mode}")
        if mode == "usb_only" and status.get("wifi_enabled"):
            raise AssertionError("Wi-Fi is still enabled in USB-only mode")

        expect_nack(lambda: transport.send_telemetry({"version": 2}), "malformed USB telemetry")
        expect_nack(
            lambda: transport.send_display_config({"version": 2, "theme": "invalid", "layout": "balanced"}),
            "invalid USB display config",
        )
        expect_nack(
            lambda: transport.send_artwork("usb-oversized", b"\xff\xd8" + b"x" * (24 * 1024)),
            "oversized USB artwork",
        )

        transport.send_display_config({"version": 2, **settings["display"]})
        image_buffer = BytesIO()
        Image.new("RGB", (112, 112), (0, 220, 255)).save(image_buffer, format="JPEG", quality=80)
        transport.send_artwork("usb-acceptance", image_buffer.getvalue())
        transport.send_telemetry(
            {
                "version": 2,
                "sent_at": "2026-08-04T00:00:00Z",
                "uptime_ms": 1000,
                "sender": {"hostname": "USB acceptance"},
                "system": {
                    "cpu_percent": 12,
                    "cpu_temperature_c": None,
                    "memory_percent": 34,
                    "memory_used_bytes": 1,
                    "memory_total_bytes": 2,
                    "network_rx_bytes_per_sec": 0,
                    "network_tx_bytes_per_sec": 0,
                    "disk_read_bytes_per_sec": 0,
                    "disk_write_bytes_per_sec": 0,
                },
                "gpu": {
                    "utilization_percent": 56,
                    "temperature_c": 67,
                    "memory_used_bytes": None,
                    "memory_total_bytes": None,
                    "fan_percent": None,
                    "power_watts": None,
                },
                "media": {
                    "title": "USB acceptance",
                    "artist": "CYD PC Stats",
                    "album": "Framed serial",
                    "source": "test",
                    "state": "paused",
                    "position_s": 1,
                    "duration_s": 10,
                    "artwork_id": "usb-acceptance",
                },
                "weather": {},
            }
        )
        final_status = transport.status()
        if final_status.get("cached_artwork_id") != "usb-acceptance":
            raise AssertionError("artwork was not cached over USB")
        print(f"PASS USB acceptance on {transport.port}: firmware {final_status.get('firmware')}, mode {mode}")
        render = final_status["performance"]
        print(f"PASS render diagnostics: {render['full_redraws']} full, {render['partial_redraws']} partial, max {render['max_render_ms']} ms")
        print("Tap Previous, Play/Pause, and Next while the normal sender runs to verify return commands.")
    finally:
        transport.close()


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        print(f"FAIL: {error}", file=sys.stderr)
        raise SystemExit(1)
