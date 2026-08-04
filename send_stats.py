#!/usr/bin/env python3
"""Send versioned Windows telemetry and media state to the CYD display.

Optional Windows/NVML/media dependencies are deliberately imported lazily so
the sender remains importable and syntax-valid on machines without them.
"""

import asyncio
from datetime import datetime, timezone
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


UPDATE_INTERVAL = 1.0
MUSIC_UPDATE_INTERVAL = 2.0
PROCESS_STATS_INTERVAL = 5.0
TEMPERATURE_UPDATE_INTERVAL = 10.0
SENDER_ADDRESS_REFRESH_INTERVAL = 60.0
TELEMETRY_VERSION = 2
TELEMETRY_TIMEOUT = (0.35, 1.2)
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
_last_process_stats_check = 0.0
_cached_process_stats = []
_last_temperature_check = 0.0
_cached_temperature = None
_sender_address_checked_at = 0.0
_cached_sender_address = None

JAPANESE_TEXT_RE = re.compile(r"[\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff]+")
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
    """Return a conservative ASCII representation for the TFT font."""
    if not value:
        return ""
    text = str(value).strip()
    for old, new in ASCII_REPLACEMENTS.items():
        text = text.replace(old, new)
    for old, new in _MOJIBAKE_JP.items():
        text = text.replace(old, new)
    text = text.replace("\u2013", "-").replace("\u2014", "-")
    text = romanize_japanese_text(text)
    text = unicodedata.normalize("NFKD", text)
    result = []
    for char in text:
        if unicodedata.combining(char):
            continue
        result.append(char if 32 <= ord(char) <= 126 else "?")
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


def get_system_stats():
    global _last_process_stats_check, _cached_process_stats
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
    if now - _last_process_stats_check >= PROCESS_STATS_INTERVAL:
        _last_process_stats_check = now
        try:
            candidates = []
            for process in psutil.process_iter(["name", "cpu_percent", "memory_info"]):
                info = process.info
                candidates.append({"name": info.get("name") or "?", "cpu_percent": round(float(info.get("cpu_percent") or 0), 1),
                                   "memory_bytes": int(getattr(info.get("memory_info"), "rss", 0) or 0)})
            _cached_process_stats = sorted(candidates, key=lambda item: item["cpu_percent"], reverse=True)[:5]
        except Exception as exc:
            logger.debug("Top processes unavailable: %s", exc)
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
        return {"title": normalize_display_text(info.title), "artist": normalize_display_text(info.artist),
                "album": normalize_display_text(info.album_title), "source": normalize_display_text(source), "state": state,
                "position_s": round(position_s, 1) if position_s is not None else None,
                "duration_s": round(duration_s, 1) if duration_s is not None and duration_s > 0 else None}
    except Exception as exc:
        logger.debug("Media info unavailable: %s", exc)
        return {"title": "", "artist": "", "album": "", "source": "", "state": "stopped", "position_s": None, "duration_s": None}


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


def build_telemetry(system, gpu, media, weather=None):
    """Build the v2 wire object; optional values remain JSON null."""
    sender = {"hostname": os.environ.get("COMPUTERNAME") or os.environ.get("HOSTNAME") or "Windows PC",
              "uptime_s": round(time.monotonic() - _started_at, 1), "media_command_port": COMMAND_PORT if COMMAND_TOKEN else None,
              "media_command_host": _local_sender_address() if COMMAND_TOKEN else None,
              "media_command_path": "/media/command" if COMMAND_TOKEN else None}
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
    logger.info("CYD v%d telemetry sender started for %s", TELEMETRY_VERSION, ESP32_IP)
    if _weather_settings.get("enabled", False):
        logger.info("Weather enabled for %s", _weather_settings.get("location", ""))
    if _optional_import("psutil") is None:
        logger.warning("psutil is unavailable; system metrics will be null")
    start_command_listener()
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
            time.sleep(UPDATE_INTERVAL)
    except KeyboardInterrupt:
        logger.info("Sender stopped")
    finally:
        if _command_server is not None:
            _command_server.shutdown()
        try:
            _media_executor.shutdown(wait=False, cancel_futures=True)
        except TypeError:  # Python 3.8 compatibility
            _media_executor.shutdown(wait=False)


if __name__ == "__main__":
    main()
