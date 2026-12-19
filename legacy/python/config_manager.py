import argparse
import getpass
import hashlib
import ipaddress
import json
import os
import re
import secrets
import sys
import tempfile
from pathlib import Path
from urllib.parse import urlparse


_SOURCE_ROOT = Path(__file__).resolve().parent
_EXECUTABLE_ROOT = Path(sys.executable).resolve().parent
_BUNDLE_ROOT = Path(getattr(sys, "_MEIPASS", _SOURCE_ROOT))
if getattr(sys, "frozen", False):
    # A one-file PyInstaller app extracts modules to a temporary directory.
    # Prefer the executable directory, falling back to the project directory
    # when the executable is in the usual project/dist folder.
    PROJECT_ROOT = _EXECUTABLE_ROOT
    if not (PROJECT_ROOT / "config").exists() and (PROJECT_ROOT.parent / "config").exists():
        PROJECT_ROOT = PROJECT_ROOT.parent
else:
    PROJECT_ROOT = _SOURCE_ROOT.parents[1]
SETTINGS_PATH = PROJECT_ROOT / "config" / "settings.json"
EXAMPLE_SETTINGS_PATH = PROJECT_ROOT / "config" / "settings.example.json"
if getattr(sys, "frozen", False) and not EXAMPLE_SETTINGS_PATH.exists():
    _BUNDLED_EXAMPLE = _BUNDLE_ROOT / "config" / "settings.example.json"
    if _BUNDLED_EXAMPLE.exists():
        EXAMPLE_SETTINGS_PATH = _BUNDLED_EXAMPLE
FIRMWARE_HEADER_PATH = PROJECT_ROOT / "src" / "config.local.h"
DISPLAY_SYNC_PATH = SETTINGS_PATH.parent / ".display_sync.json"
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
        "sensors": {
            "lhm_enabled": True,
            "lhm_url": "http://localhost:8085/data.json",
        },
        "display": {
            "theme": "cyberpunk",
            "layout": "balanced",
            "animations": True,
            "reduced_motion": False,
            "brightness_mode": "auto",
            "manual_brightness": 70,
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
        if not isinstance(loaded, dict):
            raise ValueError(f"Settings file {source_path} must contain a JSON object")
        settings = _deep_merge(settings, loaded)

    return settings


def _write_text_atomic(path, content):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=f".{path.name}.", suffix=".tmp", dir=path.parent)
    tmp_path = Path(tmp_name)
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(content)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(tmp_path, path)
    except Exception:
        try:
            tmp_path.unlink(missing_ok=True)
        except OSError:
            pass
        raise


def save_settings(
    settings,
    settings_path=SETTINGS_PATH,
    firmware_header_path=FIRMWARE_HEADER_PATH,
):
    settings_path = Path(settings_path)
    firmware_header_path = Path(firmware_header_path)
    validate_settings(settings)
    serialized_settings = json.dumps(settings, indent=2) + "\n"
    firmware_header = generate_firmware_header(settings)
    _write_text_atomic(settings_path, serialized_settings)
    _write_text_atomic(firmware_header_path, firmware_header)


def get_esp32_ip(settings_path=SETTINGS_PATH):
    settings = load_settings(settings_path=settings_path)
    return settings.get("esp32", {}).get("ip") or DEFAULT_ESP32_IP


def display_sync_path(settings_path=SETTINGS_PATH):
    return Path(settings_path).parent / ".display_sync.json"


def display_config_digest(display_settings):
    payload = {"version": PROTOCOL_VERSION, **(display_settings or {})}
    encoded = json.dumps(payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(encoded).hexdigest()


def load_display_sync(sync_path=None):
    path = Path(sync_path) if sync_path is not None else DISPLAY_SYNC_PATH
    if not path.exists():
        return None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        if isinstance(data, dict):
            digest = data.get("digest")
            return str(digest) if isinstance(digest, str) and digest else None
    except (OSError, ValueError):
        return None
    return None


def save_display_sync(digest, sync_path=None):
    path = Path(sync_path) if sync_path is not None else DISPLAY_SYNC_PATH
    try:
        _write_text_atomic(path, json.dumps({"digest": str(digest)}) + "\n")
        return True
    except OSError:
        return False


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


_HOSTNAME_RE = re.compile(r"^[A-Za-z0-9](?:[A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$")


def _require_dict(mapping, key):
    value = mapping.get(key)
    if value is None:
        return {}
    if not isinstance(value, dict):
        raise ValueError(f"{key} must be an object")
    return value


def _require_int(value, field_name):
    if isinstance(value, bool):
        raise ValueError(f"{field_name} must be an integer")
    try:
        if isinstance(value, float) and not value.is_integer():
            raise ValueError
        return int(value)
    except (TypeError, ValueError) as exc:
        raise ValueError(f"{field_name} must be an integer") from exc


def _valid_host_or_ip(value):
    try:
        ipaddress.ip_address(value)
        return True
    except ValueError:
        return bool(_HOSTNAME_RE.match(value))


def validate_settings(settings):
    """Validate the local settings before writing secrets to generated files.

    Empty values are intentional in settings.example.json, but a real local
    configuration must contain credentials and separate request tokens.
    """
    if not isinstance(settings, dict):
        raise ValueError("settings must be a JSON object")
    wifi = _require_dict(settings, "wifi")
    time_settings = _require_dict(settings, "time")
    esp32 = _require_dict(settings, "esp32")
    security = _require_dict(settings, "security")
    protocol = _require_dict(settings, "protocol")
    weather = _require_dict(settings, "weather")
    sensors = _require_dict(settings, "sensors")
    display = _require_dict(settings, "display")
    connection = _require_dict(settings, "connection")
    media = _require_dict(settings, "media")

    mode = str(connection.get("mode", "wifi_only"))
    if mode not in CONNECTION_MODES:
        raise ValueError("connection.mode must be wifi_only, usb_only, or usb_preferred")
    serial_port = str(connection.get("serial_port", "auto")).strip()
    if mode != "wifi_only" and not serial_port:
        raise ValueError("connection.serial_port must be auto or a COM port")

    ip_value = str(esp32.get("ip", DEFAULT_ESP32_IP) or "").strip()
    if mode != "usb_only":
        if not ip_value or not _valid_host_or_ip(ip_value):
            raise ValueError("esp32.ip must be a valid IP address or hostname")
        if not str(wifi.get("ssid", "")).strip():
            raise ValueError("wifi.ssid must be configured")
        if not str(wifi.get("password", "")):
            raise ValueError("wifi.password must be configured")
    elif ip_value and not _valid_host_or_ip(ip_value):
        raise ValueError("esp32.ip must be a valid IP address or hostname")

    ntp_server = str(time_settings.get("ntp_server", "pool.ntp.org") or "").strip()
    if not ntp_server or any(ch.isspace() for ch in ntp_server):
        raise ValueError("time.ntp_server must be a valid host without whitespace")
    timezone_rule = str(time_settings.get("timezone", WARSAW_TIMEZONE) or "")
    if "\n" in timezone_rule or "\r" in timezone_rule:
        raise ValueError("time.timezone must not contain line breaks")
    gmt_offset = _require_int(time_settings.get("gmt_offset_sec", 3600), "time.gmt_offset_sec")
    if gmt_offset < -43200 or gmt_offset > 50400:
        raise ValueError("time.gmt_offset_sec must be between -43200 and 50400")
    daylight_offset = _require_int(time_settings.get("daylight_offset_sec", 0), "time.daylight_offset_sec")
    if daylight_offset < -7200 or daylight_offset > 7200:
        raise ValueError("time.daylight_offset_sec must be between -7200 and 7200")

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

    if _require_int(protocol.get("version", PROTOCOL_VERSION), "protocol.version") != PROTOCOL_VERSION:
        raise ValueError(f"protocol.version must be {PROTOCOL_VERSION}")
    if _require_int(protocol.get("stale_after_ms", 5000), "protocol.stale_after_ms") <= 0:
        raise ValueError("protocol.stale_after_ms must be positive")
    weather_location = str(weather.get("location", "")).strip()
    if bool(weather.get("enabled", False)) and len(weather_location) < 2:
        raise ValueError("weather.location must contain a city or postal code")
    if weather.get("units", "celsius") not in {"celsius", "fahrenheit"}:
        raise ValueError("weather.units must be celsius or fahrenheit")
    if _require_int(weather.get("refresh_minutes", 10), "weather.refresh_minutes") < 5:
        raise ValueError("weather.refresh_minutes must be at least 5")

    lhm_url = str(sensors.get("lhm_url", "http://localhost:8085/data.json") or "").strip()
    if lhm_url:
        parsed_lhm = urlparse(lhm_url)
        if parsed_lhm.scheme not in {"http", "https"} or not parsed_lhm.netloc:
            raise ValueError("sensors.lhm_url must be a valid http or https URL")

    if "command_port" in media and media["command_port"] is not None:
        command_port = _require_int(media["command_port"], "media.command_port")
        if command_port < 1 or command_port > 65535:
            raise ValueError("media.command_port must be between 1 and 65535")
    if "command_bind" in media and media["command_bind"] is not None:
        command_bind = str(media["command_bind"]).strip()
        if not command_bind or any(ch.isspace() for ch in command_bind):
            raise ValueError("media.command_bind must be a valid bind address")

    if display.get("theme", "cyberpunk") not in THEMES:
        raise ValueError("display.theme must be cyberpunk, dark_neon, or monochrome")
    if display.get("layout", "balanced") not in LAYOUTS:
        raise ValueError("display.layout must be balanced, performance, or media")
    if display.get("brightness_mode", "auto") not in BRIGHTNESS_MODES:
        raise ValueError("display.brightness_mode must be auto or manual")
    manual_brightness = _require_int(display.get("manual_brightness", 70), "display.manual_brightness")
    if manual_brightness < 20 or manual_brightness > 100:
        raise ValueError("display.manual_brightness must be between 20 and 100")
    if "trend_seconds" in display and display["trend_seconds"] is not None:
        trend_seconds = _require_int(display["trend_seconds"], "display.trend_seconds")
        if trend_seconds not in {60, 300}:
            raise ValueError("display.trend_seconds must be 60 or 300")
    alerts = display.get("alert_thresholds")
    if alerts is not None and not isinstance(alerts, dict):
        raise ValueError("display.alert_thresholds must be an object")
    alerts = alerts or {}
    for key, minimum, maximum in (
        ("cpu_percent", 1, 100),
        ("gpu_percent", 1, 100),
        ("gpu_temperature_c", 1, 120),
        ("memory_percent", 1, 100),
    ):
        value = _require_int(
            alerts.get(key, default_settings()["display"]["alert_thresholds"][key]),
            f"display.alert_thresholds.{key}",
        )
        if value < minimum or value > maximum:
            raise ValueError(f"display.alert_thresholds.{key} must be between {minimum} and {maximum}")
    sleep = display.get("sleep")
    if sleep is not None and not isinstance(sleep, dict):
        raise ValueError("display.sleep must be an object")
    sleep = sleep or {}
    for key in ("start", "end"):
        value = str(sleep.get(key, ""))
        if not re_time(value):
            raise ValueError(f"display.sleep.{key} must use HH:MM")


def re_time(value):
    """Return True when value is a valid 24-hour HH:MM time."""
    if not isinstance(value, str) or len(value) != 5 or value[2] != ":":
        return False
    hour, minute = value[:2], value[3:]
    if not (hour.isascii() and hour.isdigit() and minute.isascii() and minute.isdigit()):
        return False
    return 0 <= int(hour) <= 23 and 0 <= int(minute) <= 59


def _cpp_string(value):
    escaped = (
        str(value)
        .replace("\\", "\\\\")
        .replace('"', '\\"')
        .replace("\r", "\\r")
        .replace("\n", "\\n")
        .replace("\t", "\\t")
    )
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
    while security["media_control_token"] == security["telemetry_token"]:
        security["media_control_token"] = _new_token()
        print("Regenerated distinct media control token.")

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
