"""Exercise authenticated CYD v2 endpoints after flashing physical hardware."""

import sys
from io import BytesIO
from pathlib import Path

import requests
from PIL import Image

PROJECT_ROOT = Path(__file__).resolve().parents[1]
if str(PROJECT_ROOT) not in sys.path:
    sys.path.insert(0, str(PROJECT_ROOT))

import config_manager


def expect(response, status, label):
    if response.status_code != status:
        raise AssertionError(f"{label}: expected HTTP {status}, got {response.status_code}: {response.text}")
    print(f"PASS {label}: HTTP {status}")


def main():
    settings = config_manager.load_settings()
    config_manager.validate_settings(settings)
    mode = (settings.get("connection") or {}).get("mode", "wifi_only")
    if mode == "usb_only":
        raise RuntimeError("device_acceptance.py requires Wi-Fi; switch out of usb_only mode first")

    address = settings["esp32"]["ip"]
    root = f"http://{address}"
    telemetry_token = settings["security"]["telemetry_token"]
    media_token = settings["security"]["media_control_token"]
    auth = {"Authorization": f"Bearer {telemetry_token}"}
    media_auth = {"Authorization": f"Bearer {media_token}"}

    status = requests.get(root + "/status", timeout=3)
    expect(status, 200, "status")
    status_payload = status.json()
    capabilities = set(status_payload.get("capabilities") or [])
    required = {"display_config", "media_artwork", "animations"}
    if not required.issubset(capabilities):
        raise AssertionError(f"missing capabilities: {sorted(required - capabilities)}")
    performance = status_payload.get("performance") or {}
    performance_fields = {"full_redraws", "partial_redraws", "max_render_ms", "max_loop_gap_ms", "min_free_heap"}
    if not performance_fields.issubset(performance):
        raise AssertionError(f"missing performance diagnostics: {sorted(performance_fields - set(performance))}")

    expect(requests.post(root + "/api/v2/telemetry", json={}, timeout=3), 401, "telemetry authentication")
    expect(requests.put(root + "/api/v2/display/config", json={}, timeout=3), 401, "display config authentication")
    expect(requests.post(root + "/api/v2/media/artwork", data=b"\xff\xd8", timeout=3), 401, "artwork authentication")
    expect(requests.get(root + "/api/v2/media/control", params={"action": "play_pause"}, timeout=3), 401, "media control authentication")
    expect(requests.get(root + "/ir/on_off", timeout=3), 401, "IR endpoint authentication")

    expect(requests.post(root + "/api/v2/telemetry", json={"version": 2}, headers=auth, timeout=3), 400, "malformed telemetry")

    invalid_config = {"version": 2, "theme": "invalid", "layout": "balanced"}
    expect(requests.put(root + "/api/v2/display/config", json=invalid_config, headers=auth, timeout=3), 400, "invalid display config")

    expect(requests.get(root + "/api/v2/media/control", params={"action": "invalid"}, headers=media_auth, timeout=3), 400, "invalid media control action")
    expect(requests.get(root + "/api/v2/media/control", params={"action": "play_pause"}, headers=media_auth, timeout=3), 202, "media control request")

    artwork_headers = {**auth, "Content-Type": "image/jpeg", "X-Artwork-ID": "oversized"}
    expect(requests.post(root + "/api/v2/media/artwork", data=b"\xff\xd8" + b"x" * (24 * 1024), headers=artwork_headers, timeout=3), 400, "oversized artwork")
    invalid_type_headers = {**auth, "Content-Type": "image/png", "X-Artwork-ID": "wrong-type"}
    expect(requests.post(root + "/api/v2/media/artwork", data=b"\x89PNG", headers=invalid_type_headers, timeout=3), 400, "artwork content type")

    artwork_id = "acceptance-artwork"
    image_buffer = BytesIO()
    Image.new("RGB", (112, 112), (255, 0, 180)).save(image_buffer, format="JPEG", quality=80)
    valid_artwork_headers = {**auth, "Content-Type": "image/jpeg", "X-Artwork-ID": artwork_id}
    expect(requests.post(root + "/api/v2/media/artwork", data=image_buffer.getvalue(), headers=valid_artwork_headers, timeout=3), 200, "valid artwork")

    display = {"version": 2, **settings["display"]}
    initial_trend_seconds = status_payload["display"]["trend_seconds"]
    if initial_trend_seconds not in (60, 300):
        raise AssertionError("status trend_seconds must be 60 or 300")
    if display.get("trend_seconds") is None:
        display["trend_seconds"] = initial_trend_seconds
    config_url = root + "/api/v2/display/config"
    probe = {**display, "trend_seconds": 60 if initial_trend_seconds == 300 else 300}
    try:
        expect(requests.put(config_url, json=probe, headers=auth, timeout=3), 200, "change legacy trend_seconds")
        status = requests.get(root + "/status", timeout=3)
        expect(status, 200, "status after legacy setting change")
        if status.json()["display"]["trend_seconds"] != probe["trend_seconds"]:
            raise AssertionError("status did not report the changed trend_seconds")
    finally:
        expect(requests.put(config_url, json=display, headers=auth, timeout=3), 200, "restore intended display config")

    telemetry = {
        "version": 2,
        "sent_at": "2026-08-04T00:00:00Z",
        "uptime_ms": 1000,
        "sender": {},
        "system": {
            "cpu_percent": 10, "cpu_temperature_c": None, "memory_percent": 20,
            "memory_used_bytes": 1, "memory_total_bytes": 2,
            "network_rx_bytes_per_sec": 0, "network_tx_bytes_per_sec": 0,
            "disk_read_bytes_per_sec": 0, "disk_write_bytes_per_sec": 0,
        },
        "gpu": {
            "utilization_percent": None, "temperature_c": None,
            "memory_used_bytes": None, "memory_total_bytes": None,
            "fan_percent": None, "power_watts": None,
        },
        "media": {"title": "Zażółć gęślą jaźń", "artist": "Test UTF-8", "album": "Acceptance", "source": "test", "state": "paused", "position_s": 1, "duration_s": 10, "artwork_id": artwork_id},
        "weather": {},
    }
    expect(requests.post(root + "/api/v2/telemetry", json=telemetry, headers=auth, timeout=3), 200, "valid telemetry")
    status = requests.get(root + "/status", timeout=3)
    expect(status, 200, "updated status")
    final_status = status.json()
    if final_status["display"]["trend_seconds"] != display["trend_seconds"]:
        raise AssertionError("status did not report the restored trend_seconds")
    print("PASS legacy trend_seconds round trip")
    render = final_status["performance"]
    print(f"PASS render diagnostics: {render['full_redraws']} full, {render['partial_redraws']} partial, max {render['max_render_ms']} ms")
    print("API acceptance passed. Continue with the physical display/touch checklist in README.md.")


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        print(f"FAIL: {error}", file=sys.stderr)
        raise SystemExit(1)
