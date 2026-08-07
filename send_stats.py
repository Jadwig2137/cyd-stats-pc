#!/usr/bin/env python3
"""Send versioned Windows telemetry and media state to the CYD display.

Optional Windows/NVML/media dependencies are deliberately imported lazily so
the sender remains importable and syntax-valid on machines without them.
"""

import asyncio
from datetime import datetime, timezone
import hashlib
import io
import json
import logging
import os
import re
import sys
import threading
import time
import unicodedata
from concurrent.futures import ThreadPoolExecutor
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse

try:
    import requests
except ImportError:  # Keep text normalization and static tooling usable without extras.
    requests = None

import config_manager
import device_transport


UPDATE_INTERVAL = 1.0
MUSIC_UPDATE_INTERVAL = 2.0
PROCESS_LIST_REFRESH_INTERVAL = 10.0
PROCESS_STATS_BATCH_SIZE = 24
TEMPERATURE_UPDATE_INTERVAL = 10.0
SENDER_ADDRESS_REFRESH_INTERVAL = 60.0
TELEMETRY_VERSION = 2
TELEMETRY_TIMEOUT = (1.0, 2.5)
DEFAULT_COMMAND_PORT = 8765
DEFAULT_WEATHER_REFRESH_MINUTES = 10

RUNTIME_DIR = os.path.dirname(os.path.abspath(sys.executable if getattr(sys, "frozen", False) else __file__))
LOG_FILE = os.path.join(RUNTIME_DIR, "esp32_stats.log")
logging.basicConfig(
    level=logging.INFO,
    format="%(asctime)s - %(levelname)s - %(message)s",
    handlers=[logging.FileHandler(LOG_FILE, encoding="utf-8")],
)
logger = logging.getLogger(__name__)

try:
    SETTINGS = config_manager.load_settings()
except Exception as exc:
    logger.warning("Could not load settings: %s", exc)
    SETTINGS = {}

ESP32_IP = (SETTINGS.get("esp32", {}).get("ip") or config_manager.DEFAULT_ESP32_IP)
_security = SETTINGS.get("security", {}) or {}
_media_settings = SETTINGS.get("media", {}) or {}
_weather_settings = SETTINGS.get("weather", {}) or {}
_display_settings = SETTINGS.get("display", {}) or {}
_connection_settings = SETTINGS.get("connection", {}) or {}
CONNECTION_MODE = str(_connection_settings.get("mode") or "wifi_only")
SERIAL_PORT = str(_connection_settings.get("serial_port") or "auto")
COMMAND_TOKEN = str(_security.get("media_control_token") or "")
TELEMETRY_TOKEN = str(_security.get("telemetry_token") or "")
COMMAND_BIND = str(_media_settings.get("command_bind") or "0.0.0.0")
COMMAND_PORT = int(_media_settings.get("command_port") or DEFAULT_COMMAND_PORT)

if requests is not None:
    session = requests.Session()
    session.headers.update({"Connection": "close"})
else:
    class _MissingRequestsSession:
        def post(self, *args, **kwargs):
            raise RuntimeError("requests is required to send telemetry")

    session = _MissingRequestsSession()
_cache = {}
_media_executor = ThreadPoolExecutor(max_workers=1, thread_name_prefix="media")
_media_future = None
_last_media_check = 0.0
_last_media_data = {}
_command_server = None
_started_at = time.monotonic()
_last_weather_check = 0.0
_last_weather_data = {}
_weather_coordinates = None
_cached_process_stats = []
_process_handles = []
_process_stats_by_pid = {}
_process_stats_cursor = 0
_process_list_checked_at = 0.0
_last_temperature_check = 0.0
_cached_temperature = None
_serial_transport = None
_active_transport = "wifi" if CONNECTION_MODE == "wifi_only" else None
_usb_retry_after = 0.0
_sender_address_checked_at = 0.0
_cached_sender_address = None
_device_capabilities = set()
_device_artwork_id = None
_capabilities_checked_at = 0.0
_display_config_hash = None
_last_artwork_id = None

JAPANESE_TEXT_RE = re.compile(
    r"[\u3005\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff\uff66-\uff9f]+"
)
ASCII_REPLACEMENTS = {"â€“": "-", "â€”": "-", "â€™": "'", "â€¦": "..."}


def _optional_import(name):
    try:
        return __import__(name)
    except Exception:
        return None


_MOJIBAKE_JP = {
    "\u013a\u00a4\u015b": "yo",
    "\u0103\u0081\u00ab": "ni",
    "\u00e9\u00a7\u2020": "ka",
    "\u0103\u0081\u2018": "ke",
    "\u0103\u201a\u2039": "ru",
}
_romanizer = None
_romanizer_checked = False


def romanize_japanese_text(text):
    global _romanizer, _romanizer_checked
    if not JAPANESE_TEXT_RE.search(text):
        return text
    if not _romanizer_checked:
        _romanizer_checked = True
        try:
            from pykakasi import kakasi
            _romanizer = kakasi()
        except Exception:
            _romanizer = None
    if _romanizer is None:
        return text

    def convert(match):
        try:
            converted = _romanizer.convert(match.group(0))
            return " ".join(item.get("hepburn") or item.get("kana") or item.get("orig", "") for item in converted)
        except Exception:
            return match.group(0)

    return JAPANESE_TEXT_RE.sub(convert, text)


def normalize_display_text(value):
    """Return text supported by the bundled Latin/Polish display fonts."""
    if not value:
        return ""
    text = str(value).strip()
    for old, new in ASCII_REPLACEMENTS.items():
        text = text.replace(old, new)
    for old, new in _MOJIBAKE_JP.items():
        text = text.replace(old, new)
    text = text.replace("\u2013", "-").replace("\u2014", "-")
    text = romanize_japanese_text(text)
    text = unicodedata.normalize("NFC", text)
    result = []
    for char in text:
        code = ord(char)
        if 32 <= code <= 0x017F:
            result.append(char)
        elif char in {"\u2018", "\u2019"}:
            result.append("'")
        elif char in {"\u201c", "\u201d"}:
            result.append('"')
        elif char == "\u2026":
            result.append("...")
        else:
            result.append("?")
    return re.sub(r"\s+", " ", "".join(result)).strip()


def get_cpu_usage():
    psutil = _optional_import("psutil")
    if psutil is None:
        return None
    try:
        if not _cache.get("cpu_initialized"):
            psutil.cpu_percent(interval=None)
            _cache["cpu_initialized"] = True
            return 0.0
        return round(float(psutil.cpu_percent(interval=None)), 1)
    except Exception as exc:
        logger.debug("CPU usage unavailable: %s", exc)
        return None


def _temperature_from_psutil(psutil):
    try:
        for entries in psutil.sensors_temperatures().values():
            for entry in entries:
                label = (entry.label or "").lower()
                if any(word in label for word in ("cpu", "package", "core")):
                    return round(float(entry.current), 1)
    except Exception:
        pass
    return None


def _nvml_stats():
    pynvml = _optional_import("pynvml")
    if pynvml is None:
        return {}
    try:
        if not _cache.get("nvml_initialized"):
            pynvml.nvmlInit()
            _cache["nvml_initialized"] = True
            _cache["nvml_handle"] = pynvml.nvmlDeviceGetHandleByIndex(0)
        handle = _cache["nvml_handle"]
        utilization = pynvml.nvmlDeviceGetUtilizationRates(handle)
        memory = pynvml.nvmlDeviceGetMemoryInfo(handle)
        values = {
            "usage_percent": round(float(utilization.gpu), 1),
            "temperature_c": float(pynvml.nvmlDeviceGetTemperature(handle, pynvml.NVML_TEMPERATURE_GPU)),
            "vram_used_bytes": int(memory.used),
            "vram_total_bytes": int(memory.total),
        }
        for key, getter in (
            ("fan_percent", pynvml.nvmlDeviceGetFanSpeed),
            ("power_watts", lambda h: pynvml.nvmlDeviceGetPowerUsage(h) / 1000.0),
        ):
            try:
                values[key] = round(float(getter(handle)), 1)
            except Exception:
                values[key] = None
        return values
    except Exception as exc:
        logger.debug("NVML unavailable: %s", exc)
        _cache["nvml_initialized"] = False
        return {}


def get_gpu_stats():
    stats = _nvml_stats()
    if stats:
        return stats
    gputil = _optional_import("GPUtil")
    if gputil is not None:
        try:
            gpu = gputil.getGPUs()[0]
            return {"usage_percent": round(float(gpu.load) * 100, 1), "temperature_c": float(gpu.temperature),
                    "vram_used_bytes": None, "vram_total_bytes": None, "fan_percent": None, "power_watts": None}
        except Exception as exc:
            logger.debug("GPUtil unavailable: %s", exc)
    return {"usage_percent": None, "temperature_c": None, "vram_used_bytes": None,
            "vram_total_bytes": None, "fan_percent": None, "power_watts": None}


def _rate(counter_name, value, now):
    previous = _cache.get(counter_name)
    _cache[counter_name] = (value, now)
    if not previous:
        return 0.0
    old_value, old_time = previous
    elapsed = now - old_time
    return round(max(0.0, value - old_value) / elapsed, 1) if elapsed > 0 else 0.0


def _update_process_stats(psutil, now):
    """Amortize expensive Windows per-process CPU queries across sender cycles."""
    global _cached_process_stats, _process_handles, _process_stats_by_pid
    global _process_stats_cursor, _process_list_checked_at
    if not _process_handles or now - _process_list_checked_at >= PROCESS_LIST_REFRESH_INTERVAL:
        try:
            _process_handles = list(psutil.process_iter(["name"]))
            live_pids = {process.pid for process in _process_handles}
            _process_stats_by_pid = {
                pid: stats for pid, stats in _process_stats_by_pid.items() if pid in live_pids
            }
            _process_stats_cursor %= max(1, len(_process_handles))
            _process_list_checked_at = now
        except Exception as exc:
            logger.debug("Process list unavailable: %s", exc)
            return _cached_process_stats

    if not _process_handles:
        _cached_process_stats = []
        return _cached_process_stats

    count = min(PROCESS_STATS_BATCH_SIZE, len(_process_handles))
    for offset in range(count):
        process = _process_handles[(_process_stats_cursor + offset) % len(_process_handles)]
        try:
            _process_stats_by_pid[process.pid] = {
                "process": process,
                "name": process.info.get("name") or "?",
                "cpu_percent": round(float(process.cpu_percent(interval=None) or 0), 1),
            }
        except Exception:
            _process_stats_by_pid.pop(process.pid, None)
    _process_stats_cursor = (_process_stats_cursor + count) % len(_process_handles)

    top = sorted(
        _process_stats_by_pid.values(), key=lambda item: item["cpu_percent"], reverse=True
    )[:5]
    result = []
    for item in top:
        try:
            memory_bytes = int(item["process"].memory_info().rss or 0)
        except Exception:
            memory_bytes = 0
        result.append({
            "name": item["name"],
            "cpu_percent": item["cpu_percent"],
            "memory_bytes": memory_bytes,
        })
    _cached_process_stats = result
    return _cached_process_stats


def get_system_stats():
    global _last_temperature_check, _cached_temperature
    psutil = _optional_import("psutil")
    if psutil is None:
        return {"cpu": {"usage_percent": None, "temperature_c": None}, "memory": {}, "network": {},
                "disk": {}, "uptime_s": None, "top_processes": []}
    now = time.monotonic()
    try:
        memory = psutil.virtual_memory()
        memory_data = {"used_bytes": int(memory.used), "total_bytes": int(memory.total), "available_bytes": int(memory.available),
                       "usage_percent": round(float(memory.percent), 1)}
    except Exception:
        memory_data = {"used_bytes": None, "total_bytes": None, "available_bytes": None, "usage_percent": None}
    try:
        net = psutil.net_io_counters()
        network = {"send_bytes_per_sec": _rate("net_sent", net.bytes_sent, now),
                   "receive_bytes_per_sec": _rate("net_recv", net.bytes_recv, now)}
    except Exception:
        network = {"send_bytes_per_sec": None, "receive_bytes_per_sec": None}
    try:
        disk = psutil.disk_io_counters()
        disk_data = {"read_bytes_per_sec": _rate("disk_read", disk.read_bytes, now),
                     "write_bytes_per_sec": _rate("disk_write", disk.write_bytes, now)}
    except Exception:
        disk_data = {"read_bytes_per_sec": None, "write_bytes_per_sec": None}
    _update_process_stats(psutil, now)
    if now - _last_temperature_check >= TEMPERATURE_UPDATE_INTERVAL:
        _last_temperature_check = now
        _cached_temperature = _temperature_from_psutil(psutil)
    try:
        uptime = max(0.0, time.time() - psutil.boot_time())
    except Exception:
        uptime = None
    return {"cpu": {"usage_percent": get_cpu_usage(), "temperature_c": _cached_temperature},
            "memory": memory_data, "network": network, "disk": disk_data, "uptime_s": round(uptime, 1) if uptime is not None else None,
            "top_processes": _cached_process_stats}


async def _get_system_media_info():
    try:
        from winrt.windows.media.control import GlobalSystemMediaTransportControlsSessionManager as MediaManager
        sessions = await MediaManager.request_async()
        current = sessions.get_current_session()
        if not current:
            return {"title": "", "artist": "", "album": "", "source": "", "state": "stopped", "position_s": None, "duration_s": None}
        info = await current.try_get_media_properties_async()
        playback = current.get_playback_info()
        status = int(playback.playback_status)
        state = {4: "playing", 3: "paused", 5: "stopped"}.get(status, "unknown")
        timeline = current.get_timeline_properties()
        position = getattr(timeline, "position", None)
        duration = getattr(timeline, "end_time", None)
        position_s = position.total_seconds() if position else None
        duration_s = duration.total_seconds() if duration else None
        source_id = str(getattr(current, "source_app_user_model_id", "") or "")
        source = source_id.split("!")[-1].split(".")[-1] if source_id else "Media"
        artwork_bytes, artwork_id = await _read_media_thumbnail(getattr(info, "thumbnail", None))
        return {"title": normalize_display_text(info.title), "artist": normalize_display_text(info.artist),
                "album": normalize_display_text(info.album_title), "source": normalize_display_text(source), "state": state,
                "position_s": round(position_s, 1) if position_s is not None else None,
                "duration_s": round(duration_s, 1) if duration_s is not None and duration_s > 0 else None,
                "artwork_id": artwork_id, "_artwork_bytes": artwork_bytes}
    except Exception as exc:
        logger.debug("Media info unavailable: %s", exc)
        return {"title": "", "artist": "", "album": "", "source": "", "state": "stopped", "position_s": None, "duration_s": None}


async def _read_media_thumbnail(thumbnail):
    """Return a bounded JPEG and stable ID from a Windows SMTC thumbnail."""
    if thumbnail is None:
        return None, None
    try:
        stream = await thumbnail.open_read_async()
        size = min(int(stream.size), 2 * 1024 * 1024)
        if size <= 0:
            return None, None
        from winrt.windows.storage.streams import DataReader
        reader = DataReader(stream)
        await reader.load_async(size)
        data = bytearray(size)
        reader.read_bytes(data)
        reader.close()
        stream.close()
        return prepare_artwork(bytes(data))
    except Exception as exc:
        logger.debug("Media artwork unavailable: %s", exc)
        return None, None


def prepare_artwork(data):
    """Normalize arbitrary image bytes into the firmware artwork contract."""
    from PIL import Image, ImageOps
    with Image.open(io.BytesIO(data)) as image:
        image = ImageOps.fit(image.convert("RGB"), (112, 112), method=Image.Resampling.LANCZOS)
        output = io.BytesIO()
        image.save(output, format="JPEG", quality=72, optimize=True)
    encoded = output.getvalue()
    if len(encoded) > 24 * 1024:
        return None, None
    return encoded, hashlib.sha256(encoded).hexdigest()[:20]


def _run_media_query():
    loop = asyncio.new_event_loop()
    try:
        asyncio.set_event_loop(loop)
        return loop.run_until_complete(_get_system_media_info())
    finally:
        loop.close()


def get_media_info():
    global _media_future
    if _media_future is None:
        _media_future = _media_executor.submit(_run_media_query)
        return None
    if not _media_future.done():
        return None
    try:
        return _media_future.result()
    except Exception as exc:
        logger.debug("Media query failed: %s", exc)
    finally:
        _media_future = None
    return None


def _weather_code_description(code):
    descriptions = {
        0: "Clear", 1: "Mostly clear", 2: "Partly cloudy", 3: "Overcast",
        45: "Fog", 48: "Rime fog", 51: "Light drizzle", 53: "Drizzle",
        55: "Heavy drizzle", 61: "Light rain", 63: "Rain", 65: "Heavy rain",
        71: "Light snow", 73: "Snow", 75: "Heavy snow", 80: "Showers",
        81: "Showers", 82: "Heavy showers", 95: "Thunderstorm",
        96: "Storm + hail", 99: "Storm + hail",
    }
    return descriptions.get(int(code), "Weather")


def _resolve_weather_location(location):
    response = session.get(
        "https://geocoding-api.open-meteo.com/v1/search",
        params={"name": location, "count": 1, "language": "en", "format": "json"},
        timeout=(1.0, 4.0),
    )
    response.raise_for_status()
    results = response.json().get("results") or []
    if not results:
        raise ValueError("location not found")
    result = results[0]
    logger.info("Weather location resolved: %s, %s", result.get("name", location), result.get("country", ""))
    return {
        "latitude": float(result["latitude"]),
        "longitude": float(result["longitude"]),
        "name": str(result.get("name") or location),
        "country": str(result.get("country") or ""),
    }


def get_weather():
    """Fetch current weather from Open-Meteo; no API key is required."""
    if requests is None or not _weather_settings.get("enabled", False):
        return {}
    global _weather_coordinates
    try:
        location = str(_weather_settings.get("location") or "").strip()
        if _weather_coordinates is None or _weather_coordinates.get("query") != location:
            resolved = _resolve_weather_location(location)
            resolved["query"] = location
            _weather_coordinates = resolved
        latitude = _weather_coordinates["latitude"]
        longitude = _weather_coordinates["longitude"]
        units = str(_weather_settings.get("units", "celsius"))
        temperature_unit = "fahrenheit" if units == "fahrenheit" else "celsius"
        response = session.get(
            "https://api.open-meteo.com/v1/forecast",
            params={
                "latitude": latitude,
                "longitude": longitude,
                "current": "temperature_2m,apparent_temperature,weather_code,wind_speed_10m,is_day",
                "temperature_unit": temperature_unit,
                "wind_speed_unit": "kmh",
                "timezone": "auto",
            },
            timeout=(1.0, 4.0),
        )
        response.raise_for_status()
        current = response.json().get("current", {})
        code = current.get("weather_code")
        if current.get("temperature_2m") is None or code is None:
            return {}
        return {
            "temperature": round(float(current["temperature_2m"]), 1),
            "apparent_temperature": round(float(current.get("apparent_temperature")), 1)
            if current.get("apparent_temperature") is not None else None,
            "weather_code": int(code),
            "description": _weather_code_description(code),
            "wind_kmh": round(float(current.get("wind_speed_10m")), 1)
            if current.get("wind_speed_10m") is not None else None,
            "is_day": bool(current.get("is_day", 1)),
            "units": units,
            "location": ", ".join(value for value in (_weather_coordinates["name"], _weather_coordinates["country"]) if value),
        }
    except Exception as exc:
        logger.warning("Weather lookup failed: %s", exc)
        return {}


def _media_command(command):
    async def invoke():
        from winrt.windows.media.control import GlobalSystemMediaTransportControlsSessionManager as MediaManager
        sessions = await MediaManager.request_async()
        current = sessions.get_current_session()
        if not current:
            return False
        methods = {"previous": "try_skip_previous_async", "play-pause": "try_toggle_play_pause_async", "next": "try_skip_next_async"}
        method = getattr(current, methods[command])
        result = await method()
        return bool(result) if result is not None else True
    loop = asyncio.new_event_loop()
    try:
        asyncio.set_event_loop(loop)
        return loop.run_until_complete(invoke())
    except Exception as exc:
        logger.warning("Media command %s failed: %s", command, exc)
        return False
    finally:
        loop.close()


class _CommandHandler(BaseHTTPRequestHandler):
    def do_POST(self):
        if urlparse(self.path).path != "/media/command":
            self.send_error(404)
            return
        supplied = self.headers.get("Authorization", "")
        expected = "Bearer " + COMMAND_TOKEN
        if not COMMAND_TOKEN or not __import__("hmac").compare_digest(supplied, expected):
            self.send_error(401)
            return
        try:
            length = min(max(int(self.headers.get("Content-Length", "0")), 0), 256)
            payload = json.loads(self.rfile.read(length))
            command = payload.get("command")
            if command not in {"previous", "play-pause", "next"}:
                self.send_error(400, "unsupported command")
                return
            success = _media_command(command)
            body = json.dumps({"ok": success}).encode("utf-8")
            self.send_response(200 if success else 503)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        except Exception:
            self.send_error(400, "invalid request")

    def log_message(self, fmt, *args):
        logger.info("media-command: " + fmt, *args)


def start_command_listener():
    global _command_server
    if not COMMAND_TOKEN:
        logger.warning("Media command listener disabled: no token configured in settings")
        return None
    try:
        _command_server = ThreadingHTTPServer((COMMAND_BIND, COMMAND_PORT), _CommandHandler)
        thread = threading.Thread(target=_command_server.serve_forever, name="media-command", daemon=True)
        thread.start()
        logger.info("Media command listener on %s:%d", COMMAND_BIND, COMMAND_PORT)
        return _command_server
    except Exception as exc:
        logger.warning("Could not start media command listener: %s", exc)
        return None


def _local_sender_address():
    global _sender_address_checked_at, _cached_sender_address
    now = time.monotonic()
    if now - _sender_address_checked_at < SENDER_ADDRESS_REFRESH_INTERVAL:
        return _cached_sender_address
    _sender_address_checked_at = now
    try:
        import socket
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        sock.connect((ESP32_IP, 1))
        _cached_sender_address = sock.getsockname()[0]
        sock.close()
        return _cached_sender_address
    except Exception:
        _cached_sender_address = None
        return None


def _close_serial():
    global _serial_transport
    if _serial_transport is not None:
        _serial_transport.close()
    _serial_transport = None


def _connect_usb(force=False):
    """Connect/probe USB, with a short retry interval for preferred mode."""
    global _serial_transport, _active_transport, _usb_retry_after
    if CONNECTION_MODE == "wifi_only":
        return None
    if _serial_transport is not None and _serial_transport.connected:
        return _serial_transport
    now = time.monotonic()
    if not force and now < _usb_retry_after:
        return None
    _usb_retry_after = now + 5.0
    _close_serial()
    try:
        transport = device_transport.SerialTransport(TELEMETRY_TOKEN, SERIAL_PORT).connect()
        transport.configure(CONNECTION_MODE)
        _serial_transport = transport
        if _active_transport != "usb":
            logger.info("Using USB telemetry on %s", transport.port)
            _reset_transport_cache()
        _active_transport = "usb"
        return transport
    except Exception as exc:
        logger.debug("USB connection unavailable: %s", exc)
        if CONNECTION_MODE == "usb_only":
            logger.warning("USB connection unavailable: %s", exc)
        return None


def _enable_wifi_over_attached_usb():
    """Recover a CYD persisted in USB-only mode before using Wi-Fi."""
    if CONNECTION_MODE != "wifi_only":
        return
    try:
        transport = device_transport.SerialTransport(TELEMETRY_TOKEN, SERIAL_PORT, timeout=1.0).connect()
        transport.configure("wifi_only")
        logger.info("Applied Wi-Fi-only mode over attached USB on %s", transport.port)
        transport.close()
    except Exception as exc:
        logger.debug("No attached USB mode-control channel: %s", exc)


def _reset_transport_cache():
    global _device_capabilities, _device_artwork_id, _capabilities_checked_at
    global _display_config_hash, _last_artwork_id
    _device_capabilities = set()
    _device_artwork_id = None
    _capabilities_checked_at = 0
    _display_config_hash = None
    _last_artwork_id = None


def _select_wifi_after_usb_failure(exc):
    global _active_transport
    logger.warning("USB transfer failed: %s", exc)
    _close_serial()
    if CONNECTION_MODE == "usb_preferred":
        if _active_transport != "wifi":
            logger.info("Falling back to Wi-Fi telemetry for %s", ESP32_IP)
            _reset_transport_cache()
        _active_transport = "wifi"


def refresh_device_capabilities(force=False):
    """Discover optional firmware features without making protocol v2 mandatory."""
    global _device_capabilities, _device_artwork_id, _capabilities_checked_at
    now = time.monotonic()
    if not force and now - _capabilities_checked_at < 60:
        return _device_capabilities
    _capabilities_checked_at = now
    usb = _connect_usb(force=force)
    if usb is not None:
        try:
            status = usb.status()
            _device_capabilities = set(status.get("capabilities") or [])
            _device_artwork_id = status.get("cached_artwork_id") or None
            return _device_capabilities
        except Exception as exc:
            _select_wifi_after_usb_failure(exc)
            if CONNECTION_MODE == "usb_only":
                return _device_capabilities
    if requests is None:
        return _device_capabilities
    try:
        response = session.get(f"http://{ESP32_IP}/status", timeout=TELEMETRY_TIMEOUT)
        response.raise_for_status()
        status = response.json()
        _device_capabilities = set(status.get("capabilities") or [])
        _device_artwork_id = status.get("cached_artwork_id") or None
    except Exception as exc:
        logger.debug("Capability discovery unavailable: %s", exc)
    return _device_capabilities


def push_display_config(force=False):
    """Push explicit PC display choices once per configuration revision."""
    global _display_config_hash
    if "display_config" not in refresh_device_capabilities(force=force):
        return False
    payload = {"version": TELEMETRY_VERSION, **_display_settings}
    encoded = json.dumps(payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
    digest = hashlib.sha256(encoded).hexdigest()
    if not force and digest == _display_config_hash:
        return True
    if _active_transport == "usb" and _serial_transport is not None:
        try:
            _serial_transport.send_display_config(payload)
            _display_config_hash = digest
            return True
        except Exception as exc:
            _select_wifi_after_usb_failure(exc)
            if CONNECTION_MODE == "usb_only":
                return False
    headers = {"Content-Type": "application/json"}
    if TELEMETRY_TOKEN:
        headers["Authorization"] = "Bearer " + TELEMETRY_TOKEN
    try:
        response = session.put(
            f"http://{ESP32_IP}/api/v2/display/config",
            data=encoded,
            headers=headers,
            timeout=TELEMETRY_TIMEOUT,
        )
        response.raise_for_status()
        _display_config_hash = digest
        return True
    except Exception as exc:
        logger.debug("Display configuration push failed: %s", exc)
        return False


def send_artwork(media):
    """Send changed artwork separately from the JSON telemetry envelope."""
    global _last_artwork_id, _device_artwork_id
    artwork_id = media.get("artwork_id")
    artwork = media.get("_artwork_bytes")
    if not artwork_id or not artwork:
        return False
    if "media_artwork" not in refresh_device_capabilities():
        return False
    if artwork_id == _last_artwork_id and artwork_id == _device_artwork_id:
        return True
    if _active_transport == "usb" and _serial_transport is not None:
        try:
            _serial_transport.send_artwork(artwork_id, artwork)
            _last_artwork_id = artwork_id
            _device_artwork_id = artwork_id
            logger.info("Artwork cached over USB: %s (%d bytes)", artwork_id[:8], len(artwork))
            return True
        except Exception as exc:
            _select_wifi_after_usb_failure(exc)
            if CONNECTION_MODE == "usb_only":
                return False
    headers = {"Content-Type": "image/jpeg", "X-Artwork-ID": artwork_id}
    if TELEMETRY_TOKEN:
        headers["Authorization"] = "Bearer " + TELEMETRY_TOKEN
    try:
        response = session.post(
            f"http://{ESP32_IP}/api/v2/media/artwork",
            data=artwork,
            headers=headers,
            timeout=(1.5, 6.0),
        )
        response.raise_for_status()
        _last_artwork_id = artwork_id
        _device_artwork_id = artwork_id
        logger.info("Artwork cached by device: %s (%d bytes)", artwork_id[:8], len(artwork))
        return True
    except Exception as exc:
        logger.debug("Artwork send failed: %s", exc)
        return False


def build_telemetry(system, gpu, media, weather=None):
    """Build the v2 wire object; optional values remain JSON null."""
    http_commands = COMMAND_TOKEN and _active_transport != "usb"
    sender = {"hostname": os.environ.get("COMPUTERNAME") or os.environ.get("HOSTNAME") or "Windows PC",
              "uptime_s": round(time.monotonic() - _started_at, 1), "media_command_port": COMMAND_PORT if http_commands else None,
              "media_command_host": _local_sender_address() if http_commands else None,
              "media_command_path": "/media/command" if http_commands else None}
    if sender["media_command_host"] and sender["media_command_port"]:
        sender["media_command_url"] = "http://{}:{}/media/command".format(
            sender["media_command_host"], sender["media_command_port"])
    else:
        sender["media_command_url"] = None
    cpu = system.get("cpu", {})
    memory = system.get("memory", {})
    network = system.get("network", {})
    disk = system.get("disk", {})
    system_wire = {
        "cpu_percent": cpu.get("usage_percent"),
        "cpu_temperature_c": cpu.get("temperature_c"),
        "memory_percent": memory.get("usage_percent"),
        "memory_used_bytes": memory.get("used_bytes"),
        "memory_total_bytes": memory.get("total_bytes"),
        "network_rx_bytes_per_sec": network.get("receive_bytes_per_sec"),
        "network_tx_bytes_per_sec": network.get("send_bytes_per_sec"),
        "disk_read_bytes_per_sec": disk.get("read_bytes_per_sec"),
        "disk_write_bytes_per_sec": disk.get("write_bytes_per_sec"),
        "top_processes": system.get("top_processes", []),
    }
    gpu_wire = {
        "utilization_percent": gpu.get("usage_percent"),
        "temperature_c": gpu.get("temperature_c"),
        "memory_used_bytes": gpu.get("vram_used_bytes"),
        "memory_total_bytes": gpu.get("vram_total_bytes"),
        "fan_percent": gpu.get("fan_percent"),
        "power_watts": gpu.get("power_watts"),
    }
    media_wire = {
        "title": media.get("title", ""), "artist": media.get("artist", ""),
        "album": media.get("album", ""), "source": media.get("source", ""),
        "state": media.get("state", "none"),
        "position_s": media.get("position_s"), "duration_s": media.get("duration_s"),
        "artwork_id": media.get("artwork_id"),
    }
    uptime_s = system.get("uptime_s")
    return {
        "version": TELEMETRY_VERSION,
        "sent_at": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "uptime_ms": int(uptime_s * 1000) if uptime_s is not None else None,
        "sender": sender,
        "system": system_wire,
        "gpu": gpu_wire,
        "media": media_wire,
        "weather": weather or {},
    }


def send_telemetry(payload):
    usb = _connect_usb()
    if usb is not None:
        try:
            result = usb.send_telemetry(payload)
            for command in usb.drain_commands():
                if command in {"previous", "play-pause", "next"}:
                    threading.Thread(target=_media_command, args=(command,), daemon=True).start()
            return result
        except Exception as exc:
            _select_wifi_after_usb_failure(exc)
    if CONNECTION_MODE == "usb_only":
        return False
    headers = {"Content-Type": "application/json"}
    if TELEMETRY_TOKEN:
        headers["Authorization"] = "Bearer " + TELEMETRY_TOKEN
    try:
        response = session.post(f"http://{ESP32_IP}/api/v2/telemetry", json=payload, headers=headers, timeout=TELEMETRY_TIMEOUT)
        response.raise_for_status()
        return True
    except Exception as exc:
        logger.warning("Telemetry send failed: %s", exc)
        return False


def main():
    logger.info("CYD v%d telemetry sender started (%s, IP %s, port %s)", TELEMETRY_VERSION, CONNECTION_MODE, ESP32_IP, SERIAL_PORT)
    if _weather_settings.get("enabled", False):
        logger.info("Weather enabled for %s", _weather_settings.get("location", ""))
    if _optional_import("psutil") is None:
        logger.warning("psutil is unavailable; system metrics will be null")
    if CONNECTION_MODE != "usb_only":
        start_command_listener()
    if CONNECTION_MODE == "wifi_only":
        _enable_wifi_over_attached_usb()
    else:
        _connect_usb(force=True)
    refresh_device_capabilities(force=True)
    push_display_config(force=True)
    global _last_media_check, _last_media_data, _last_weather_check, _last_weather_data
    try:
        while True:
            system = get_system_stats()
            gpu = get_gpu_stats()
            now = time.monotonic()
            if now - _last_media_check >= MUSIC_UPDATE_INTERVAL:
                _last_media_check = now
                media = get_media_info()
                if media is not None:
                    _last_media_data = media
                    send_artwork(_last_media_data)
            weather_interval = max(300, int(_weather_settings.get("refresh_minutes", DEFAULT_WEATHER_REFRESH_MINUTES)) * 60)
            if now - _last_weather_check >= weather_interval:
                _last_weather_check = now
                result = get_weather()
                if result:
                    _last_weather_data = result
            payload = build_telemetry(system, gpu, _last_media_data or {
                "title": "", "artist": "", "album": "", "source": "", "state": "stopped",
                "position_s": None, "duration_s": None,
            }, _last_weather_data)
            send_telemetry(payload)
            push_display_config()
            time.sleep(UPDATE_INTERVAL)
    except KeyboardInterrupt:
        logger.info("Sender stopped")
    finally:
        _close_serial()
        if _command_server is not None:
            _command_server.shutdown()
        try:
            _media_executor.shutdown(wait=False, cancel_futures=True)
        except TypeError:  # Python 3.8 compatibility
            _media_executor.shutdown(wait=False)


def self_test():
    """Exercise imports that must survive PyInstaller lazy-loading."""
    import psutil  # noqa: F401
    import GPUtil  # noqa: F401
    import pynvml  # noqa: F401
    from PIL import Image  # noqa: F401
    from winrt.windows.media.control import GlobalSystemMediaTransportControlsSessionManager  # noqa: F401
    from winrt.windows.storage.streams import DataReader  # noqa: F401
    logger.info("Packaged dependency self-test passed")
    return 0


if __name__ == "__main__":
    if "--self-test" in sys.argv:
        raise SystemExit(self_test())
    main()
