import json
import argparse
import getpass
import secrets
import sys
from pathlib import Path


_SOURCE_ROOT = Path(__file__).resolve().parent
_EXECUTABLE_ROOT = Path(sys.executable).resolve().parent
if getattr(sys, "frozen", False):
    # A one-file PyInstaller app extracts modules to a temporary directory.
    # Prefer the executable directory, falling back to the project directory
    # when the executable is in the usual project/dist folder.
    PROJECT_ROOT = _EXECUTABLE_ROOT
    if not (PROJECT_ROOT / "config").exists() and (PROJECT_ROOT.parent / "config").exists():
        PROJECT_ROOT = PROJECT_ROOT.parent
else:
    PROJECT_ROOT = _SOURCE_ROOT
SETTINGS_PATH = PROJECT_ROOT / "config" / "settings.json"
EXAMPLE_SETTINGS_PATH = PROJECT_ROOT / "config" / "settings.example.json"
FIRMWARE_HEADER_PATH = PROJECT_ROOT / "src" / "config.local.h"
DEFAULT_ESP32_IP = "192.168.1.22"
PROTOCOL_VERSION = 2
MIN_TOKEN_LENGTH = 16
WARSAW_TIMEZONE = "CET-1CEST,M3.5.0,M10.5.0/3"
THEMES = {"cyberpunk", "dark_neon", "monochrome"}
LAYOUTS = {"balanced", "performance", "media"}
BRIGHTNESS_MODES = {"auto", "manual"}
CONNECTION_MODES = {"wifi_only", "usb_only", "usb_preferred"}


def default_settings():
    return {
        "wifi": {
            "ssid": "",
            "password": "",
        },
        "time": {
            "ntp_server": "pool.ntp.org",
            "timezone": WARSAW_TIMEZONE,
            "gmt_offset_sec": 3600,
            "daylight_offset_sec": 0,
        },
        "esp32": {
            "ip": DEFAULT_ESP32_IP,
        },
        "connection": {
            "mode": "wifi_only",
            "serial_port": "auto",
        },
        "weather": {
            "enabled": False,
            "location": "Warsaw, Poland",
            "units": "celsius",
            "refresh_minutes": 10,
        },
        "display": {
            "theme": "cyberpunk",
            "layout": "balanced",
            "animations": True,
            "reduced_motion": False,
            "brightness_mode": "auto",
            "alert_thresholds": {
                "cpu_percent": 90,
                "gpu_percent": 90,
                "gpu_temperature_c": 75,
                "memory_percent": 90,
            },
            "sleep": {
                "enabled": False,
                "start": "23:00",
                "end": "07:00",
            },
        },
        "security": {
            "telemetry_token": "",
            "media_control_token": "",
        },
        "protocol": {
            "version": PROTOCOL_VERSION,
            "stale_after_ms": 5000,
        },
    }


def _deep_merge(base, override):
    merged = dict(base)
    for key, value in override.items():
        if isinstance(value, dict) and isinstance(merged.get(key), dict):
            merged[key] = _deep_merge(merged[key], value)
        else:
            merged[key] = value
    return merged


def load_settings(settings_path=SETTINGS_PATH, example_path=EXAMPLE_SETTINGS_PATH):
    source_path = Path(settings_path)
    if not source_path.exists():
        source_path = Path(example_path)

    settings = default_settings()
    if source_path.exists():
        with source_path.open("r", encoding="utf-8") as settings_file:
            loaded = json.load(settings_file)
        settings = _deep_merge(settings, loaded)

    return settings


def save_settings(
    settings,
    settings_path=SETTINGS_PATH,
    firmware_header_path=FIRMWARE_HEADER_PATH,
):
    settings_path = Path(settings_path)
    firmware_header_path = Path(firmware_header_path)
    validate_settings(settings)
    settings_path.parent.mkdir(parents=True, exist_ok=True)
    firmware_header_path.parent.mkdir(parents=True, exist_ok=True)

    with settings_path.open("w", encoding="utf-8") as settings_file:
        json.dump(settings, settings_file, indent=2)
        settings_file.write("\n")

    firmware_header_path.write_text(
        generate_firmware_header(settings),
        encoding="utf-8",
    )


def get_esp32_ip(settings_path=SETTINGS_PATH):
    settings = load_settings(settings_path=settings_path)
    return settings.get("esp32", {}).get("ip") or DEFAULT_ESP32_IP


def generate_firmware_header(settings):
    wifi = settings.get("wifi", {})
    time_settings = settings.get("time", {})
    ssid = _cpp_string(wifi.get("ssid", ""))
    password = _cpp_string(wifi.get("password", ""))
    ntp_server = _cpp_string(time_settings.get("ntp_server", "pool.ntp.org"))
    timezone_rule = _cpp_string(time_settings.get("timezone", WARSAW_TIMEZONE))
    gmt_offset = int(time_settings.get("gmt_offset_sec", 3600))
    daylight_offset = int(time_settings.get("daylight_offset_sec", 0))
    security = settings.get("security", {})
    telemetry_token = _cpp_string(security.get("telemetry_token", ""))
    media_control_token = _cpp_string(
        security.get("media_control_token", "")
    )
    protocol = settings.get("protocol", {})
    protocol_version = int(protocol.get("version", PROTOCOL_VERSION))
    stale_after_ms = int(protocol.get("stale_after_ms", 5000))
    connection_mode = _cpp_string((settings.get("connection", {}) or {}).get("mode", "wifi_only"))

    return "\n".join(
        [
            "#pragma once",
            "",
            "// Generated by pc_app.py. Do not commit this file.",
            f"const char *ssid = {ssid};",
            f"const char *password = {password};",
            f"const char *ntpServer = {ntp_server};",
            f"#define CYD_TIMEZONE_RULE {timezone_rule}",
            f"const long gmtOffset_sec = {gmt_offset};",
            f"const int daylightOffset_sec = {daylight_offset};",
            f"const int telemetryProtocolVersion = {protocol_version};",
            f"const uint32_t telemetryStaleAfterMs = {stale_after_ms};",
            f"const char *telemetryToken = {telemetry_token};",
            f"const char *mediaControlToken = {media_control_token};",
            f"#define CYD_DEFAULT_TRANSPORT_MODE {connection_mode}",
            "",
        ]
    )


def validate_settings(settings):
    """Validate the local settings before writing secrets to generated files.

    Empty values are intentional in settings.example.json, but a real local
    configuration must contain credentials and separate request tokens.
    """
    wifi = settings.get("wifi", {})
    security = settings.get("security", {})
    protocol = settings.get("protocol", {})
    weather = settings.get("weather", {}) or {}
    display = settings.get("display", {}) or {}
    connection = settings.get("connection", {}) or {}

    mode = str(connection.get("mode", "wifi_only"))
    if mode not in CONNECTION_MODES:
        raise ValueError("connection.mode must be wifi_only, usb_only, or usb_preferred")
    serial_port = str(connection.get("serial_port", "auto")).strip()
    if mode != "wifi_only" and not serial_port:
        raise ValueError("connection.serial_port must be auto or a COM port")
    if mode != "usb_only":
        if not str(wifi.get("ssid", "")).strip():
            raise ValueError("wifi.ssid must be configured")
        if not str(wifi.get("password", "")):
            raise ValueError("wifi.password must be configured")

    tokens = []
    for key in ("telemetry_token", "media_control_token"):
        token = str(security.get(key, ""))
        if len(token) < MIN_TOKEN_LENGTH:
            raise ValueError(
                f"security.{key} must be at least {MIN_TOKEN_LENGTH} characters"
            )
        tokens.append(token)
    if tokens[0] == tokens[1]:
        raise ValueError("telemetry and media-control tokens must be different")

    if int(protocol.get("version", PROTOCOL_VERSION)) != PROTOCOL_VERSION:
        raise ValueError(f"protocol.version must be {PROTOCOL_VERSION}")
    if int(protocol.get("stale_after_ms", 5000)) <= 0:
        raise ValueError("protocol.stale_after_ms must be positive")
    if len(str(weather.get("location", "")).strip()) < 2:
        raise ValueError("weather.location must contain a city or postal code")
    if weather.get("units", "celsius") not in {"celsius", "fahrenheit"}:
        raise ValueError("weather.units must be celsius or fahrenheit")
    if int(weather.get("refresh_minutes", 10)) < 5:
        raise ValueError("weather.refresh_minutes must be at least 5")

    if display.get("theme", "cyberpunk") not in THEMES:
        raise ValueError("display.theme must be cyberpunk, dark_neon, or monochrome")
    if display.get("layout", "balanced") not in LAYOUTS:
        raise ValueError("display.layout must be balanced, performance, or media")
    if display.get("brightness_mode", "auto") not in BRIGHTNESS_MODES:
        raise ValueError("display.brightness_mode must be auto or manual")
    for key, minimum, maximum in (
        ("cpu_percent", 1, 100),
        ("gpu_percent", 1, 100),
        ("gpu_temperature_c", 1, 120),
        ("memory_percent", 1, 100),
    ):
        value = int((display.get("alert_thresholds", {}) or {}).get(key, default_settings()["display"]["alert_thresholds"][key]))
        if value < minimum or value > maximum:
            raise ValueError(f"display.alert_thresholds.{key} must be between {minimum} and {maximum}")
    sleep = display.get("sleep", {}) or {}
    for key in ("start", "end"):
        value = str(sleep.get(key, ""))
        if not re_time(value):
            raise ValueError(f"display.sleep.{key} must use HH:MM")


def re_time(value):
    """Return True when value is a valid 24-hour HH:MM time."""
    try:
        hour, minute = str(value).split(":", 1)
        return len(hour) == 2 and len(minute) == 2 and 0 <= int(hour) <= 23 and 0 <= int(minute) <= 59
    except (TypeError, ValueError):
        return False


def _cpp_string(value):
    escaped = str(value).replace("\\", "\\\\").replace('"', '\\"')
    return f'"{escaped}"'


def _prompt(label, current="", secret=False, required=False):
    suffix = " [configured]" if current and secret else (f" [{current}]" if current else "")
    while True:
        value = (getpass.getpass(f"{label}{suffix}: ") if secret else input(f"{label}{suffix}: ")).strip()
        if not value and current:
            return current
        if value or not required:
            return value
        print(f"{label} is required.")


def _new_token():
    return secrets.token_urlsafe(24)


def configure_interactively():
    settings = load_settings(settings_path=SETTINGS_PATH)
    wifi = settings.setdefault("wifi", {})
    esp32 = settings.setdefault("esp32", {})
    security = settings.setdefault("security", {})
    connection = settings.setdefault("connection", {})

    print("CYD PC Stats configuration")
    print("Press Enter to keep an existing value.\n")
    mode = _prompt("Connection mode (wifi_only/usb_only/usb_preferred)", connection.get("mode", "wifi_only"), required=True)
    if mode not in CONNECTION_MODES:
        raise ValueError("unknown connection mode")
    connection["mode"] = mode
    connection["serial_port"] = _prompt("USB serial port", connection.get("serial_port", "auto")) or "auto"
    wifi["ssid"] = _prompt("Wi-Fi SSID", wifi.get("ssid", ""), required=mode != "usb_only")
    wifi["password"] = _prompt("Wi-Fi password", wifi.get("password", ""), secret=True, required=mode != "usb_only")
    esp32["ip"] = _prompt("CYD IP address", esp32.get("ip") or DEFAULT_ESP32_IP, required=mode != "usb_only")

    for key, label in (("telemetry_token", "telemetry"), ("media_control_token", "media control")):
        token = str(security.get(key, ""))
        if len(token) < MIN_TOKEN_LENGTH:
            token = _new_token()
            print(f"Generated new {label} token.")
        security[key] = token

    save_settings(settings)
    print(f"Saved settings: {SETTINGS_PATH}")
    print(f"Generated firmware header: {FIRMWARE_HEADER_PATH}")
    print("Restart/rebuild the sender and firmware to use the new configuration.")


def show_settings():
    settings = load_settings(settings_path=SETTINGS_PATH)
    redacted = json.loads(json.dumps(settings))
    for key in ("password",):
        if redacted.get("wifi", {}).get(key):
            redacted["wifi"][key] = "********"
    for key in ("telemetry_token", "media_control_token"):
        if redacted.get("security", {}).get(key):
            redacted["security"][key] = "********"
    print(json.dumps(redacted, indent=2))


def main(argv=None):
    parser = argparse.ArgumentParser(description="Configure CYD PC Stats and generate src/config.local.h")
    parser.add_argument("--show", action="store_true", help="show the current configuration with secrets redacted")
    parser.add_argument("--validate", action="store_true", help="validate the current configuration")
    args = parser.parse_args(argv)

    try:
        if args.show:
            show_settings()
        elif args.validate:
            validate_settings(load_settings(settings_path=SETTINGS_PATH))
            print("Configuration is valid.")
        else:
            configure_interactively()
    except (ValueError, OSError, EOFError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
