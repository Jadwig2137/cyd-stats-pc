#!/usr/bin/env python3
"""Send versioned Windows telemetry and media state to the CYD display.

Optional Windows/NVML/media dependencies are deliberately imported lazily so
the sender remains importable and syntax-valid on machines without them.
"""

import gc
from datetime import datetime, timezone
import hashlib
import io
import json
import logging
from logging.handlers import RotatingFileHandler
import os
import queue
import re
import socket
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
TEMPERATURE_UPDATE_INTERVAL = 10.0
SENDER_ADDRESS_REFRESH_INTERVAL = 60.0
TELEMETRY_VERSION = 2
TELEMETRY_TIMEOUT = (1.0, 2.5)
DEFAULT_COMMAND_PORT = 8765
DEFAULT_WEATHER_REFRESH_MINUTES = 10
WEATHER_RETRY_BACKOFF_S = 60.0
WINRT_OP_TIMEOUT_S = 2.0
MEDIA_COMMAND_DEBOUNCE_S = 0.15
LHM_CACHE_TTL_S = 1.0
LHM_FAILURE_BACKOFF_S = 15.0
GPUTIL_COOLDOWN_S = 30.0
MDNS_HOST = "cyd-pc-stats.local"
HTTP_FALLBACK_FAILURES = 3
PRIMARY_HOST_RECHECK_S = 60.0

RUNTIME_DIR = os.path.dirname(os.path.abspath(sys.executable if getattr(sys, "frozen", False) else __file__))
LOG_FILE = os.path.join(RUNTIME_DIR, "esp32_stats.log")
logger = logging.getLogger(__name__)
if not logger.handlers:
    logger.addHandler(logging.NullHandler())


def configure_logging(console=False):
    root = logging.getLogger()
    if getattr(configure_logging, "_configured", False):
        if console and not any(
            isinstance(h, logging.StreamHandler) and not isinstance(h, logging.FileHandler)
            for h in root.handlers
        ):
            stream_handler = logging.StreamHandler(sys.stdout)
            stream_handler.setFormatter(logging.Formatter("%(asctime)s - %(levelname)s - %(message)s"))
            root.addHandler(stream_handler)
        return
    handlers = []
    try:
        handlers.append(
            RotatingFileHandler(LOG_FILE, maxBytes=2 * 1024 * 1024, backupCount=3, encoding="utf-8")
        )
    except OSError:
        pass
    if console or not handlers:
        handlers.append(logging.StreamHandler(sys.stdout))
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s - %(levelname)s - %(message)s",
        handlers=handlers,
        force=True,
    )
    configure_logging._configured = True


try:
    SETTINGS = config_manager.load_settings()
except Exception as exc:
    logger.warning("Could not load settings: %s", exc)
    SETTINGS = {}

ESP32_IP = (SETTINGS.get("esp32", {}).get("ip") or config_manager.DEFAULT_ESP32_IP)
_security = SETTINGS.get("security", {}) or {}
_media_settings = SETTINGS.get("media", {}) or {}
_weather_settings = SETTINGS.get("weather", {}) or {}
_sensors_settings = SETTINGS.get("sensors", {}) or {}
_display_settings = SETTINGS.get("display", {}) or {}
_connection_settings = SETTINGS.get("connection", {}) or {}
CONNECTION_MODE = str(_connection_settings.get("mode") or "wifi_only")
SERIAL_PORT = str(_connection_settings.get("serial_port") or "auto")
COMMAND_TOKEN = str(_security.get("media_control_token") or "")
TELEMETRY_TOKEN = str(_security.get("telemetry_token") or "")
COMMAND_BIND = str(_media_settings.get("command_bind") or "0.0.0.0")
COMMAND_PORT = int(_media_settings.get("command_port") or DEFAULT_COMMAND_PORT)
LHM_ENABLED = bool(_sensors_settings.get("lhm_enabled", True))
LHM_URL = str(_sensors_settings.get("lhm_url", "http://localhost:8085/data.json") or "").strip()

if requests is not None:
    session = requests.Session()
    session.headers.update({"Connection": "close"})
else:
    class _MissingRequestsSession:
        def get(self, *args, **kwargs):
            raise RuntimeError("requests is required to send telemetry")

        def post(self, *args, **kwargs):
            raise RuntimeError("requests is required to send telemetry")

        def put(self, *args, **kwargs):
            raise RuntimeError("requests is required to send telemetry")

    session = _MissingRequestsSession()
_cache = {}
_media_lock = threading.Lock()
_media_stop_event = threading.Event()
_media_wakeup_event = threading.Event()
_media_thread = None
_media_cmd_queue = queue.Queue()
_media_cmd_last_at = 0.0
_last_media_check = None
_last_media_data = {}
_weather_executor = ThreadPoolExecutor(max_workers=1, thread_name_prefix="weather")
_weather_future = None
_weather_retry_after = 0.0
_command_server = None
_started_at = time.monotonic()
_last_weather_check = None
_last_weather_data = {}
_weather_coordinates = None
_last_temperature_check = None
_cached_temperature = None
_lhm_cache = {"at": None, "retry_after": 0.0, "data": {}}
_gputil_retry_after = 0.0
_transport_lock = threading.RLock()
_serial_transport = None
_active_transport = "wifi" if CONNECTION_MODE == "wifi_only" else None
_usb_retry_after = 0.0
_usb_consecutive_timeouts = 0
USB_TIMEOUT_FALLBACK_THRESHOLD = 3
_usb_probe_executor = ThreadPoolExecutor(max_workers=1, thread_name_prefix="usb-probe")
_usb_probe_future = None
_active_http_host = ESP32_IP
_http_failures = 0
_primary_host_retry_at = 0.0
_sender_address_checked_at = None
_cached_sender_address = None
_device_capabilities = set()
_device_artwork_id = None
_capabilities_checked_at = None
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
    text = str(value).replace("\r", " ").replace("\n", " ").replace("\t", " ").strip()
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
    sensors_fn = getattr(psutil, "sensors_temperatures", None)
    if sensors_fn is None:
        return None
    try:
        for entries in sensors_fn().values():
            for entry in entries:
                label = (entry.label or "").lower()
                if any(word in label for word in ("cpu", "package", "core")):
                    return round(float(entry.current), 1)
    except Exception:
        pass
    return None


def shutdown_nvml(pynvml=None):
    if not _cache.get("nvml_initialized"):
        return
    if pynvml is None:
        pynvml = _optional_import("pynvml")
    if pynvml is not None:
        try:
            pynvml.nvmlShutdown()
        except Exception:
            pass
    _cache["nvml_initialized"] = False
    _cache.pop("nvml_handle", None)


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
        shutdown_nvml(pynvml)
        return {}


_LHM_VALUE_RE = re.compile(r"^\s*([-+]?\d+(?:[.,]\d+)?)\s*(.*)$")


def _parse_lhm_number(text):
    if text is None:
        return None
    if isinstance(text, (int, float)) and not isinstance(text, bool):
        return float(text)
    match = _LHM_VALUE_RE.match(str(text))
    if not match:
        return None
    try:
        return float(match.group(1).replace(",", "."))
    except ValueError:
        return None


def _parse_lhm_bytes(text):
    if text is None:
        return None
    if isinstance(text, (int, float)) and not isinstance(text, bool):
        return int(text)
    match = _LHM_VALUE_RE.match(str(text))
    if not match:
        return None
    try:
        value = float(match.group(1).replace(",", "."))
    except ValueError:
        return None
    unit = match.group(2).strip().lower()
    if unit.startswith(("gib", "gb")):
        return int(value * 1024 * 1024 * 1024)
    if unit.startswith(("mib", "mb")):
        return int(value * 1024 * 1024)
    if unit.startswith(("kib", "kb")):
        return int(value * 1024)
    if unit.startswith("b"):
        return int(value)
    return int(value * 1024 * 1024)


def _classify_lhm_hardware(text="", image_url="", sensor_id="", hw_type=""):
    combined = f"{text} {image_url} {sensor_id} {hw_type}".lower()
    if any(token in combined for token in ("gpu", "nvidia", "geforce", "rtx", "gtx", "radeon", "ati.png", "amd.png")):
        if "cpu" not in combined and "ryzen" not in combined and "core i" not in combined:
            return "gpu"
    if any(token in combined for token in ("/gpu", "gpuamd", "gpunvidia", "gpuintel", "nvidia", "geforce", "rtx", "gtx", "radeon")):
        return "gpu"
    if any(token in combined for token in ("/cpu", "cpu.png", "ryzen", "intel core", "xeon", "epyc", "threadripper", "processor")):
        return "cpu"
    if "cpu" in hw_type.lower():
        return "cpu"
    return None


def _pick_cpu_temp(sensors):
    preferred = []
    fallback = []
    for name, value in sensors:
        if value is None or value <= -40 or value >= 150:
            continue
        low = name.lower()
        if "distance" in low or "tjmax" in low:
            continue
        if any(key in low for key in ("package", "tctl", "tdie", "core max")):
            preferred.append(value)
        elif any(key in low for key in ("core", "ccd", "cpu")):
            fallback.append(value)
    if preferred:
        return round(max(preferred), 1)
    if fallback:
        return round(max(fallback), 1)
    return None


def _collect_lhm_gpu_metrics(gpu_sensors):
    usage = None
    temp_core = None
    temp_alt = None
    vram_used = None
    vram_total = None
    fan_percent = None
    power_watts = None
    for category, name, value_str, num_val, byte_val in gpu_sensors:
        cat = category.lower()
        low = name.lower()
        val_low = str(value_str or "").lower()
        if ("control" in cat or "fan" in cat or "fan" in low) and num_val is not None:
            if "gpu fan" in low or "fan" in low:
                if "%" in val_low or "control" in cat:
                    fan_percent = round(num_val, 1)
        elif "load" in cat and num_val is not None:
            if "gpu core" in low or low == "core":
                usage = round(num_val, 1)
            elif usage is None and ("d3d 3d" in low or "gpu" in low):
                usage = round(num_val, 1)
        elif ("temperature" in cat or "°c" in val_low or val_low.endswith(" c")) and num_val is not None:
            if "gpu core" in low or low in {"core", "gpu", "gpu temperature"}:
                temp_core = round(num_val, 1)
            elif temp_alt is None and ("hot spot" in low or "edge" in low or "gpu" in low):
                temp_alt = round(num_val, 1)
        elif ("data" in cat or "mb" in val_low or "gb" in val_low or "mib" in val_low or "gib" in val_low) and byte_val is not None:
            if "gpu memory used" in low or "dedicated memory used" in low or "vram used" in low:
                vram_used = byte_val
            elif "gpu memory total" in low or "vram total" in low:
                vram_total = byte_val
        elif ("power" in cat or val_low.endswith(" w")) and num_val is not None:
            if any(key in low for key in ("gpu package", "gpu power", "gpu total", "gpu chip", "gpu board", "gpu")):
                if power_watts is None or "package" in low or "total" in low:
                    power_watts = round(num_val, 1)
    gpu_temp = temp_core if temp_core is not None else temp_alt
    data = {
        "usage_percent": usage,
        "temperature_c": gpu_temp,
        "vram_used_bytes": vram_used,
        "vram_total_bytes": vram_total,
        "fan_percent": fan_percent,
        "power_watts": power_watts,
    }
    return data if any(v is not None for v in data.values()) else {}


def _parse_lhm_http_tree(tree):
    if not isinstance(tree, dict):
        return {}
    cpu_temps = []
    gpu_sensors = []

    def walk(node, hw_kind=None, category=""):
        if not isinstance(node, dict):
            return
        text = str(node.get("Text") or "")
        image_url = str(node.get("ImageURL") or "")
        sensor_id = str(node.get("SensorId") or "")
        node_type = str(node.get("Type") or "")
        value = node.get("Value")
        children = node.get("Children") or []

        detected_hw = _classify_lhm_hardware(text=text, image_url=image_url, sensor_id=sensor_id)
        next_hw = detected_hw or hw_kind

        next_cat = category
        text_low = text.lower()
        if node_type:
            next_cat = node_type
        elif children and text_low in {"temperatures", "load", "power", "fans", "controls", "data", "smalldata"}:
            next_cat = text

        if not children and value is not None:
            num_val = _parse_lhm_number(value)
            if next_hw == "cpu":
                val_low = str(value).lower()
                if "temperature" in next_cat.lower() or "/temperature/" in sensor_id.lower() or "°c" in val_low:
                    cpu_temps.append((text, num_val))
            elif next_hw == "gpu":
                gpu_sensors.append((next_cat, text, value, num_val, _parse_lhm_bytes(value)))

        for child in children:
            walk(child, next_hw, next_cat)

    walk(tree)
    result = {}
    cpu_temp = _pick_cpu_temp(cpu_temps)
    if cpu_temp is not None:
        result["cpu"] = {"temperature_c": cpu_temp}
    gpu_data = _collect_lhm_gpu_metrics(gpu_sensors)
    if gpu_data:
        result["gpu"] = gpu_data
    return result


def _read_lhm_http():
    if requests is None or not LHM_URL:
        return None
    try:
        response = session.get(LHM_URL, timeout=(0.4, 0.8))
        response.raise_for_status()
        return _parse_lhm_http_tree(response.json())
    except Exception as exc:
        logger.debug("LHM HTTP unavailable: %s", exc)
        return None


def _read_lhm_wmi():
    if sys.platform != "win32":
        return None
    try:
        import pythoncom
        import win32com.client
    except Exception:
        return None
    initialized = False
    try:
        pythoncom.CoInitialize()
        initialized = True
        locator = win32com.client.Dispatch("WbemScripting.SWbemLocator")
        services = None
        for namespace in (r"root\LibreHardwareMonitor", r"root\OpenHardwareMonitor"):
            try:
                services = locator.ConnectServer(".", namespace)
                break
            except Exception:
                continue
        if services is None:
            return None
        hw_kinds = {}
        for hw in services.ExecQuery("SELECT Identifier, Name, HardwareType FROM Hardware"):
            ident = str(getattr(hw, "Identifier", "") or "")
            name = str(getattr(hw, "Name", "") or "")
            hw_type = str(getattr(hw, "HardwareType", "") or "")
            kind = _classify_lhm_hardware(text=name, sensor_id=ident, hw_type=hw_type)
            if ident and kind:
                hw_kinds[ident] = kind
        cpu_temps = []
        gpu_sensors = []
        for sensor in services.ExecQuery("SELECT Name, Parent, SensorType, Value FROM Sensor"):
            parent = str(getattr(sensor, "Parent", "") or "")
            kind = hw_kinds.get(parent) or _classify_lhm_hardware(sensor_id=parent)
            if not kind:
                continue
            name = str(getattr(sensor, "Name", "") or "")
            sensor_type = str(getattr(sensor, "SensorType", "") or "")
            raw_val = getattr(sensor, "Value", None)
            num_val = _parse_lhm_number(raw_val)
            if num_val is None:
                continue
            if kind == "cpu" and sensor_type.lower() == "temperature":
                cpu_temps.append((name, num_val))
            elif kind == "gpu":
                st_low = sensor_type.lower()
                byte_val = int(num_val * 1024 * 1024) if st_low == "smalldata" else (
                    int(num_val * 1024 * 1024 * 1024) if st_low == "data" else None
                )
                unit_hint = "%" if st_low in {"load", "control"} else (
                    "°C" if st_low == "temperature" else ("W" if st_low == "power" else "")
                )
                gpu_sensors.append((sensor_type, name, f"{num_val} {unit_hint}".strip(), num_val, byte_val))
        result = {}
        cpu_temp = _pick_cpu_temp(cpu_temps)
        if cpu_temp is not None:
            result["cpu"] = {"temperature_c": cpu_temp}
        gpu_data = _collect_lhm_gpu_metrics(gpu_sensors)
        if gpu_data:
            result["gpu"] = gpu_data
        return result
    except Exception as exc:
        logger.debug("LHM WMI unavailable: %s", exc)
        return None
    finally:
        services = None
        locator = None
        if initialized:
            try:
                pythoncom.CoUninitialize()
            except Exception:
                pass


def get_lhm_stats(force=False):
    """Fetch CPU/GPU sensors from LibreHardwareMonitor HTTP or WMI with backoff."""
    if not LHM_ENABLED:
        return {}
    now = time.monotonic()
    cached_at = _lhm_cache.get("at")
    if not force:
        if cached_at is not None and now - cached_at < LHM_CACHE_TTL_S:
            return _lhm_cache.get("data") or {}
        if now < _lhm_cache.get("retry_after", 0.0):
            return {}
    data = _read_lhm_http()
    if not data:
        data = _read_lhm_wmi()
    if data:
        _lhm_cache["at"] = now
        _lhm_cache["retry_after"] = 0.0
        _lhm_cache["data"] = data
        return data
    _lhm_cache["at"] = None
    _lhm_cache["retry_after"] = now + LHM_FAILURE_BACKOFF_S
    _lhm_cache["data"] = {}
    return {}


def get_gpu_stats():
    global _gputil_retry_after
    nvml = _nvml_stats()
    if nvml:
        if any(nvml.get(key) is None for key in ("fan_percent", "power_watts", "vram_used_bytes", "vram_total_bytes")):
            lhm_gpu = get_lhm_stats().get("gpu") or {}
            for key, value in lhm_gpu.items():
                if nvml.get(key) is None and value is not None:
                    nvml[key] = value
        return nvml
    lhm_gpu = get_lhm_stats().get("gpu") or {}
    if lhm_gpu:
        return {
            "usage_percent": lhm_gpu.get("usage_percent"),
            "temperature_c": lhm_gpu.get("temperature_c"),
            "vram_used_bytes": lhm_gpu.get("vram_used_bytes"),
            "vram_total_bytes": lhm_gpu.get("vram_total_bytes"),
            "fan_percent": lhm_gpu.get("fan_percent"),
            "power_watts": lhm_gpu.get("power_watts"),
        }
    now = time.monotonic()
    if now >= _gputil_retry_after:
        gputil = _optional_import("GPUtil")
        if gputil is not None:
            try:
                gpus = gputil.getGPUs()
                if gpus:
                    gpu = gpus[0]
                    return {"usage_percent": round(float(gpu.load) * 100, 1), "temperature_c": float(gpu.temperature),
                            "vram_used_bytes": None, "vram_total_bytes": None, "fan_percent": None, "power_watts": None}
            except Exception as exc:
                logger.debug("GPUtil unavailable: %s", exc)
        _gputil_retry_after = now + GPUTIL_COOLDOWN_S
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
    global _last_temperature_check, _cached_temperature
    psutil = _optional_import("psutil")
    if psutil is None:
        lhm_cpu_temp = (get_lhm_stats().get("cpu") or {}).get("temperature_c")
        return {"cpu": {"usage_percent": None, "temperature_c": lhm_cpu_temp}, "memory": {}, "network": {},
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
    lhm_cpu_temp = (get_lhm_stats().get("cpu") or {}).get("temperature_c")
    if lhm_cpu_temp is not None:
        _cached_temperature = lhm_cpu_temp
        _last_temperature_check = now
    elif _last_temperature_check is None or now - _last_temperature_check >= TEMPERATURE_UPDATE_INTERVAL:
        _last_temperature_check = now
        _cached_temperature = _temperature_from_psutil(psutil)
    try:
        uptime = max(0.0, time.time() - psutil.boot_time())
    except Exception:
        uptime = None
    return {"cpu": {"usage_percent": get_cpu_usage(), "temperature_c": _cached_temperature},
            "memory": memory_data, "network": network, "disk": disk_data, "uptime_s": round(uptime, 1) if uptime is not None else None,
            "top_processes": []}


def _empty_media_info():
    return {
        "title": "",
        "artist": "",
        "album": "",
        "source": "",
        "state": "stopped",
        "position_s": None,
        "duration_s": None,
    }


def _map_playback_status(status):
    return {
        0: "none",
        1: "stopped",
        2: "stopped",
        3: "stopped",
        4: "playing",
        5: "paused",
    }.get(int(status), "unknown")


def _sanitize_media_timeline(position_s, duration_s):
    clean_duration = None
    if duration_s is not None and 0 < duration_s <= 604800:
        clean_duration = round(float(duration_s), 1)
    clean_position = None
    if position_s is not None and 0 <= position_s <= 604800:
        bounded = min(float(position_s), clean_duration) if clean_duration is not None else float(position_s)
        clean_position = round(bounded, 1)
    return clean_position, clean_duration


def _await_winrt_op(op, async_status_enum, timeout=WINRT_OP_TIMEOUT_S):
    """Wait synchronously with timeout on a WinRT IAsyncOperation without asyncio hang."""
    wait_fn = getattr(op, "wait", None)
    if callable(wait_fn):
        status = wait_fn(timeout)
        if status != async_status_enum.COMPLETED:
            for cleanup in (getattr(op, "cancel", None), getattr(op, "close", None)):
                if callable(cleanup):
                    try:
                        cleanup()
                    except Exception:
                        pass
            raise TimeoutError(f"WinRT async operation timed out (status={status})")
        try:
            return op.get_results()
        finally:
            close_fn = getattr(op, "close", None)
            if callable(close_fn):
                try:
                    close_fn()
                except Exception:
                    pass
    return op.get()


def _read_media_thumbnail_sync(thumbnail, data_reader_cls, async_status_enum):
    """Return a bounded JPEG and stable ID from a Windows SMTC thumbnail."""
    if thumbnail is None:
        return None, None
    stream = None
    try:
        stream = _await_winrt_op(thumbnail.open_read_async(), async_status_enum)
        if stream is None:
            return None, None
        size = int(stream.size)
        if size <= 0 or size > 2 * 1024 * 1024:
            return None, None
        with data_reader_cls(stream) as reader:
            loaded = int(_await_winrt_op(reader.load_async(size), async_status_enum))
            if loaded <= 0:
                return None, None
            data = bytearray(loaded)
            reader.read_bytes(data)
            detach = getattr(reader, "detach_stream", None)
            if callable(detach):
                detach()
        return prepare_artwork(bytes(data))
    except Exception as exc:
        logger.debug("Media artwork unavailable: %s", exc)
        return None, None
    finally:
        if stream is not None:
            try:
                stream.close()
            except Exception:
                pass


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


def _smtc_worker_loop():
    global _last_media_data
    try:
        import winrt.runtime as winrt_rt
        from winrt.windows.foundation import AsyncStatus
        from winrt.windows.media.control import (
            GlobalSystemMediaTransportControlsSessionManager as MediaManager,
        )
        from winrt.windows.storage.streams import DataReader
    except Exception as exc:
        logger.debug("WinRT media APIs unavailable: %s", exc)
        return

    session_dirty = threading.Event()
    props_dirty = threading.Event()
    playback_dirty = threading.Event()

    def _on_manager_change(*_args):
        session_dirty.set()
        _media_wakeup_event.set()

    def _on_props_change(*_args):
        props_dirty.set()
        _media_wakeup_event.set()

    def _on_playback_change(*_args):
        playback_dirty.set()
        _media_wakeup_event.set()

    manager = None
    manager_tokens = []
    current_session = None
    session_tokens = []
    cached_track_key = None
    cached_normalized = None
    cached_artwork = (None, None)

    def _clear_session():
        nonlocal current_session, session_tokens, cached_track_key, cached_normalized, cached_artwork
        if current_session is not None:
            for remove_name, token in session_tokens:
                try:
                    getattr(current_session, remove_name)(token)
                except Exception:
                    pass
        session_tokens = []
        current_session = None
        cached_track_key = None
        cached_normalized = None
        cached_artwork = (None, None)

    def _clear_manager():
        nonlocal manager, manager_tokens
        _clear_session()
        if manager is not None:
            for remove_name, token in manager_tokens:
                try:
                    getattr(manager, remove_name)(token)
                except Exception:
                    pass
        manager_tokens = []
        manager = None

    def _ensure_manager():
        nonlocal manager, manager_tokens
        if manager is not None:
            return manager
        manager = _await_winrt_op(MediaManager.request_async(), AsyncStatus)
        if manager is not None:
            try:
                manager_tokens = [
                    ("remove_current_session_changed", manager.add_current_session_changed(_on_manager_change)),
                    ("remove_sessions_changed", manager.add_sessions_changed(_on_manager_change)),
                ]
            except Exception:
                manager_tokens = []
            session_dirty.set()
        return manager

    def _refresh_session():
        nonlocal current_session, session_tokens
        mgr = _ensure_manager()
        if mgr is None:
            _clear_session()
            return None
        next_session = mgr.get_current_session()
        if next_session is None:
            _clear_session()
            return None
        if current_session is None or getattr(current_session, "source_app_user_model_id", None) != getattr(
            next_session, "source_app_user_model_id", None
        ) or session_dirty.is_set():
            _clear_session()
            current_session = next_session
            try:
                session_tokens = [
                    ("remove_media_properties_changed", current_session.add_media_properties_changed(_on_props_change)),
                    ("remove_playback_info_changed", current_session.add_playback_info_changed(_on_playback_change)),
                    ("remove_timeline_properties_changed", current_session.add_timeline_properties_changed(_on_playback_change)),
                ]
            except Exception:
                session_tokens = []
            props_dirty.set()
            playback_dirty.set()
        session_dirty.clear()
        return current_session

    def _poll_snapshot():
        nonlocal cached_track_key, cached_normalized, cached_artwork
        sess = _refresh_session() if (manager is None or session_dirty.is_set() or current_session is None) else current_session
        if sess is None:
            return _empty_media_info()

        source_id = str(getattr(sess, "source_app_user_model_id", "") or "")
        source_raw = source_id.split("!")[-1].split(".")[-1] if source_id else "Media"

        if props_dirty.is_set() or cached_normalized is None:
            props_dirty.clear()
            info = _await_winrt_op(sess.try_get_media_properties_async(), AsyncStatus)
            if info is not None:
                raw_title = getattr(info, "title", "") or ""
                raw_artist = getattr(info, "artist", "") or ""
                raw_album = getattr(info, "album_title", "") or ""
                track_key = (source_id, raw_title, raw_artist, raw_album)
                if track_key != cached_track_key:
                    cached_track_key = track_key
                    cached_normalized = (
                        normalize_display_text(raw_title),
                        normalize_display_text(raw_artist),
                        normalize_display_text(raw_album),
                        normalize_display_text(source_raw),
                    )
                cached_artwork = _read_media_thumbnail_sync(
                    getattr(info, "thumbnail", None), DataReader, AsyncStatus
                )
            elif cached_normalized is None:
                cached_normalized = ("", "", "", normalize_display_text(source_raw))
                cached_artwork = (None, None)

        playback_dirty.clear()
        playback = sess.get_playback_info()
        status_val = getattr(playback, "playback_status", None) if playback is not None else None
        state = _map_playback_status(status_val) if status_val is not None else "unknown"

        timeline = sess.get_timeline_properties()
        position = getattr(timeline, "position", None) if timeline is not None else None
        duration = getattr(timeline, "end_time", None) if timeline is not None else None
        pos_raw = position.total_seconds() if position is not None else None
        dur_raw = duration.total_seconds() if duration is not None else None
        position_s, duration_s = _sanitize_media_timeline(pos_raw, dur_raw)

        title, artist, album, source = cached_normalized or ("", "", "", normalize_display_text(source_raw))
        artwork_bytes, artwork_id = cached_artwork
        return {
            "title": title,
            "artist": artist,
            "album": album,
            "source": source,
            "state": state,
            "position_s": position_s,
            "duration_s": duration_s,
            "artwork_id": artwork_id,
            "_artwork_bytes": artwork_bytes,
        }

    def _run_command(command):
        sess = _refresh_session() if (manager is None or session_dirty.is_set() or current_session is None) else current_session
        if sess is None:
            return False
        methods = {
            "previous": "try_skip_previous_async",
            "play-pause": "try_toggle_play_pause_async",
            "next": "try_skip_next_async",
        }
        method = getattr(sess, methods[command])
        result = _await_winrt_op(method(), AsyncStatus)
        playback_dirty.set()
        return bool(result) if result is not None else True

    winrt_rt.init_apartment(winrt_rt.ApartmentType.MULTI_THREADED)
    try:
        while not _media_stop_event.is_set():
            while not _media_cmd_queue.empty():
                command, done_event, result_box = _media_cmd_queue.get_nowait()
                try:
                    result_box["ok"] = _run_command(command)
                except Exception as exc:
                    logger.warning("Media command %s failed: %s", command, exc)
                    result_box["ok"] = False
                    _clear_manager()
                finally:
                    done_event.set()

            try:
                snapshot = _poll_snapshot()
                with _media_lock:
                    _last_media_data = snapshot
            except Exception as exc:
                logger.debug("Media info unavailable: %s", exc)
                _clear_manager()
                with _media_lock:
                    _last_media_data = _empty_media_info()

            _media_wakeup_event.wait(timeout=MUSIC_UPDATE_INTERVAL)
            _media_wakeup_event.clear()
    finally:
        while not _media_cmd_queue.empty():
            _, done_event, result_box = _media_cmd_queue.get_nowait()
            result_box["ok"] = False
            done_event.set()
        _clear_manager()
        del manager, current_session, manager_tokens, session_tokens
        gc.collect()
        winrt_rt.uninit_apartment()


def _ensure_media_worker():
    global _media_thread
    with _media_lock:
        if _media_thread is not None and _media_thread.is_alive():
            return
        _media_stop_event.clear()
        _media_wakeup_event.clear()
        _media_thread = threading.Thread(target=_smtc_worker_loop, name="smtc-worker", daemon=True)
        _media_thread.start()


def stop_media_worker():
    global _media_thread
    _media_stop_event.set()
    _media_wakeup_event.set()
    thread = _media_thread
    if thread is not None and thread.is_alive():
        thread.join(timeout=3.0)
    _media_thread = None


def get_media_info():
    _ensure_media_worker()
    _media_wakeup_event.set()
    with _media_lock:
        return dict(_last_media_data) if _last_media_data else None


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
        if not location:
            return {}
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
    global _media_cmd_last_at
    if command not in {"previous", "play-pause", "next"}:
        return False
    now = time.monotonic()
    with _media_lock:
        if now - _media_cmd_last_at < MEDIA_COMMAND_DEBOUNCE_S:
            return True
        _media_cmd_last_at = now
    _ensure_media_worker()
    done_event = threading.Event()
    result_box = {"ok": False}
    _media_cmd_queue.put((command, done_event, result_box))
    _media_wakeup_event.set()
    if not done_event.wait(timeout=WINRT_OP_TIMEOUT_S + 0.5):
        logger.warning("Media command %s timed out", command)
        return False
    return bool(result_box.get("ok"))


class _CommandHTTPServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True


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
        _command_server = _CommandHTTPServer((COMMAND_BIND, COMMAND_PORT), _CommandHandler)
        thread = threading.Thread(target=_command_server.serve_forever, name="media-command", daemon=True)
        thread.start()
        logger.info("Media command listener on %s:%d", COMMAND_BIND, COMMAND_PORT)
        return _command_server
    except Exception as exc:
        _command_server = None
        logger.warning("Could not start media command listener: %s", exc)
        return None


def _current_http_host():
    if _active_http_host != ESP32_IP and time.monotonic() >= _primary_host_retry_at:
        return ESP32_IP
    return _active_http_host


def _record_http_success(host):
    global _active_http_host, _http_failures, _primary_host_retry_at
    if _active_http_host != host:
        logger.info("Using HTTP host %s for CYD", host)
    _active_http_host = host
    _http_failures = 0
    _primary_host_retry_at = 0.0


def _record_http_failure(host):
    global _active_http_host, _http_failures, _primary_host_retry_at
    now = time.monotonic()
    if host == ESP32_IP:
        if ESP32_IP.lower() != MDNS_HOST:
            _http_failures += 1
            if _http_failures >= HTTP_FALLBACK_FAILURES or _active_http_host == MDNS_HOST:
                if _active_http_host != MDNS_HOST:
                    logger.info("Falling back to mDNS host %s after %d HTTP failures", MDNS_HOST, _http_failures)
                _active_http_host = MDNS_HOST
                _primary_host_retry_at = now + PRIMARY_HOST_RECHECK_S
    elif host == MDNS_HOST and _active_http_host == MDNS_HOST:
        _primary_host_retry_at = now + PRIMARY_HOST_RECHECK_S


def _local_sender_address():
    global _sender_address_checked_at, _cached_sender_address
    now = time.monotonic()
    if (
        _sender_address_checked_at is not None
        and now - _sender_address_checked_at < SENDER_ADDRESS_REFRESH_INTERVAL
    ):
        return _cached_sender_address
    _sender_address_checked_at = now
    target_host = _current_http_host()
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
            sock.connect((target_host, 1))
            _cached_sender_address = sock.getsockname()[0]
        return _cached_sender_address
    except Exception:
        _cached_sender_address = None
        return None


def _close_serial():
    global _serial_transport
    with _transport_lock:
        transport = _serial_transport
        _serial_transport = None
    if transport is not None:
        try:
            transport.close()
        except Exception:
            pass


def _should_probe_serial_port():
    if SERIAL_PORT.lower() != "auto":
        return True
    known = getattr(device_transport, "known_serial_ports", None)
    if callable(known):
        return bool(known())
    return True


def _connect_usb_sync(force=False):
    """Synchronously connect/probe USB, with a short retry interval."""
    global _serial_transport, _active_transport, _usb_retry_after
    if CONNECTION_MODE == "wifi_only":
        return None
    with _transport_lock:
        if _serial_transport is not None and _serial_transport.connected:
            return _serial_transport
        now = time.monotonic()
        if not force and now < _usb_retry_after:
            return None
        _usb_retry_after = now + 5.0
    if not force and not _should_probe_serial_port():
        return None
    _close_serial()
    try:
        transport = device_transport.SerialTransport(TELEMETRY_TOKEN, SERIAL_PORT).connect()
        transport.configure(CONNECTION_MODE)
        with _transport_lock:
            _serial_transport = transport
            _usb_consecutive_timeouts = 0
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


def _connect_usb(force=False):
    """Return active USB transport without stalling Wi-Fi fallback in preferred mode."""
    global _usb_probe_future, _usb_retry_after
    if CONNECTION_MODE == "wifi_only":
        return None
    with _transport_lock:
        if _serial_transport is not None and _serial_transport.connected:
            return _serial_transport
    if force or CONNECTION_MODE == "usb_only":
        return _connect_usb_sync(force=force)
    # In usb_preferred fallback, probe USB in the background so Wi-Fi telemetry never stalls.
    if _usb_probe_future is not None:
        if not _usb_probe_future.done():
            return None
        try:
            result = _usb_probe_future.result()
        except Exception:
            result = None
        finally:
            _usb_probe_future = None
        if result is not None:
            return result
    now = time.monotonic()
    if now < _usb_retry_after:
        return None
    if not _should_probe_serial_port():
        _usb_retry_after = now + 5.0
        return None
    _usb_retry_after = now + 5.0
    _usb_probe_future = _usb_probe_executor.submit(_connect_usb_sync, True)
    return None


def _enable_wifi_over_attached_usb():
    """Recover a CYD persisted in USB-only mode before using Wi-Fi."""
    if CONNECTION_MODE != "wifi_only":
        return False
    if SERIAL_PORT.lower() == "auto" and not device_transport.known_serial_ports():
        return False
    transport = None
    try:
        transport = device_transport.SerialTransport(TELEMETRY_TOKEN, SERIAL_PORT, timeout=1.0).connect()
        transport.configure("wifi_only")
        logger.info("Applied Wi-Fi-only mode over attached USB on %s", transport.port)
        return True
    except Exception as exc:
        logger.debug("No attached USB mode-control channel: %s", exc)
        return False
    finally:
        if transport is not None:
            try:
                transport.close()
            except Exception:
                pass


def _reset_transport_cache():
    global _device_capabilities, _device_artwork_id, _capabilities_checked_at
    global _display_config_hash, _last_artwork_id
    _device_capabilities = set()
    _device_artwork_id = None
    _capabilities_checked_at = None
    _display_config_hash = None
    _last_artwork_id = None


def _select_wifi_after_usb_failure(exc):
    global _active_transport, _usb_retry_after, _usb_consecutive_timeouts
    logger.warning("USB transfer failed: %s", exc)
    _close_serial()
    with _transport_lock:
        _usb_consecutive_timeouts = 0
        _usb_retry_after = time.monotonic() + 5.0
        if CONNECTION_MODE == "usb_preferred":
            if _active_transport != "wifi":
                logger.info("Falling back to Wi-Fi telemetry for %s", ESP32_IP)
                _reset_transport_cache()
            _active_transport = "wifi"


def _is_usb_timeout_error(exc):
    return (
        isinstance(exc, device_transport.TransportError)
        and "timed out" in str(exc).lower()
    )


def _handle_usb_transfer_error(exc):
    """Keep USB open across brief serial timeouts; return True when Wi-Fi fallback should run."""
    global _usb_consecutive_timeouts
    if CONNECTION_MODE == "usb_preferred" and _is_usb_timeout_error(exc):
        with _transport_lock:
            _usb_consecutive_timeouts += 1
            count = _usb_consecutive_timeouts
        if count < USB_TIMEOUT_FALLBACK_THRESHOLD:
            logger.warning(
                "USB transfer timed out (%d/%d); keeping USB connection open: %s",
                count,
                USB_TIMEOUT_FALLBACK_THRESHOLD,
                exc,
            )
            return False
    _select_wifi_after_usb_failure(exc)
    return True


def refresh_device_capabilities(force=False):
    """Discover optional firmware features without making protocol v2 mandatory."""
    global _device_capabilities, _device_artwork_id, _capabilities_checked_at
    now = time.monotonic()
    if not force and _capabilities_checked_at is not None and now - _capabilities_checked_at < 60:
        return _device_capabilities
    _capabilities_checked_at = now
    usb = _connect_usb(force=False)
    if usb is not None:
        try:
            status = usb.status()
            with _transport_lock:
                _usb_consecutive_timeouts = 0
            _device_capabilities = set(status.get("capabilities") or [])
            _device_artwork_id = status.get("cached_artwork_id") or None
            return _device_capabilities
        except Exception as exc:
            if not _handle_usb_transfer_error(exc) or CONNECTION_MODE == "usb_only":
                return _device_capabilities
    if CONNECTION_MODE == "usb_only" or requests is None:
        return _device_capabilities
    host = _current_http_host()
    try:
        response = session.get(f"http://{host}/status", timeout=TELEMETRY_TIMEOUT)
        response.raise_for_status()
        status = response.json()
        _device_capabilities = set(status.get("capabilities") or [])
        _device_artwork_id = status.get("cached_artwork_id") or None
        _record_http_success(host)
    except Exception as exc:
        logger.debug("Capability discovery unavailable: %s", exc)
        _record_http_failure(host)
        _capabilities_checked_at = None
    return _device_capabilities


def push_display_config(force=False):
    """Push explicit PC display choices once per configuration revision."""
    global _display_config_hash
    if "display_config" not in refresh_device_capabilities(force=force):
        return False
    payload = {"version": TELEMETRY_VERSION, **_display_settings}
    encoded = json.dumps(payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
    digest = config_manager.display_config_digest(_display_settings)
    if not force and _display_config_hash is None:
        persisted = config_manager.load_display_sync()
        if persisted:
            _display_config_hash = persisted
    if not force and digest == _display_config_hash:
        return True
    if _active_transport == "usb" and _serial_transport is not None and _serial_transport.connected:
        try:
            _serial_transport.send_display_config(payload)
            with _transport_lock:
                _usb_consecutive_timeouts = 0
            _display_config_hash = digest
            config_manager.save_display_sync(digest)
            return True
        except Exception as exc:
            if not _handle_usb_transfer_error(exc) or CONNECTION_MODE == "usb_only":
                return False
    if CONNECTION_MODE == "usb_only" or requests is None:
        return False
    host = _current_http_host()
    headers = {"Content-Type": "application/json"}
    if TELEMETRY_TOKEN:
        headers["Authorization"] = "Bearer " + TELEMETRY_TOKEN
    try:
        response = session.put(
            f"http://{host}/api/v2/display/config",
            data=encoded,
            headers=headers,
            timeout=TELEMETRY_TIMEOUT,
        )
        response.raise_for_status()
        _display_config_hash = digest
        config_manager.save_display_sync(digest)
        _record_http_success(host)
        return True
    except Exception as exc:
        logger.debug("Display configuration push failed: %s", exc)
        _record_http_failure(host)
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
    if _active_transport == "usb" and _serial_transport is not None and _serial_transport.connected:
        try:
            _serial_transport.send_artwork(artwork_id, artwork)
            with _transport_lock:
                _usb_consecutive_timeouts = 0
            _last_artwork_id = artwork_id
            _device_artwork_id = artwork_id
            logger.info("Artwork cached over USB: %s (%d bytes)", artwork_id[:8], len(artwork))
            return True
        except Exception as exc:
            if not _handle_usb_transfer_error(exc) or CONNECTION_MODE == "usb_only":
                return False
    if CONNECTION_MODE == "usb_only" or requests is None:
        return False
    host = _current_http_host()
    headers = {"Content-Type": "image/jpeg", "X-Artwork-ID": artwork_id}
    if TELEMETRY_TOKEN:
        headers["Authorization"] = "Bearer " + TELEMETRY_TOKEN
    try:
        response = session.post(
            f"http://{host}/api/v2/media/artwork",
            data=artwork,
            headers=headers,
            timeout=(1.5, 6.0),
        )
        response.raise_for_status()
        _last_artwork_id = artwork_id
        _device_artwork_id = artwork_id
        _record_http_success(host)
        logger.info("Artwork cached by device: %s (%d bytes)", artwork_id[:8], len(artwork))
        return True
    except Exception as exc:
        logger.debug("Artwork send failed: %s", exc)
        _record_http_failure(host)
        return False


def build_telemetry(system, gpu, media, weather=None):
    """Build the v2 wire object; optional values remain JSON null."""
    http_commands = bool(COMMAND_TOKEN and _command_server is not None and _active_transport != "usb")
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
        "top_processes": [],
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
    global _usb_consecutive_timeouts
    usb = _connect_usb()
    if usb is not None:
        try:
            result = usb.send_telemetry(payload)
            with _transport_lock:
                _usb_consecutive_timeouts = 0
            for command in usb.drain_commands():
                if command in {"previous", "play-pause", "next"}:
                    threading.Thread(target=_media_command, args=(command,), daemon=True).start()
            return result
        except Exception as exc:
            if not _handle_usb_transfer_error(exc):
                return False
    if CONNECTION_MODE == "usb_only":
        return False
    host = _current_http_host()
    headers = {"Content-Type": "application/json"}
    if TELEMETRY_TOKEN:
        headers["Authorization"] = "Bearer " + TELEMETRY_TOKEN
    try:
        response = session.post(f"http://{host}/api/v2/telemetry", json=payload, headers=headers, timeout=TELEMETRY_TIMEOUT)
        response.raise_for_status()
        _record_http_success(host)
        return True
    except Exception as exc:
        logger.warning("Telemetry send failed (%s): %s", host, exc)
        _record_http_failure(host)
        return False


def _poll_weather_async(now):
    global _weather_future, _last_weather_check, _last_weather_data, _weather_retry_after
    if not _weather_settings.get("enabled", False):
        return
    if _weather_future is not None:
        if not _weather_future.done():
            return
        try:
            result = _weather_future.result()
        except Exception:
            result = {}
        finally:
            _weather_future = None
        if result:
            _last_weather_data = result
            _last_weather_check = now
        else:
            _weather_retry_after = now + WEATHER_RETRY_BACKOFF_S
        return
    weather_interval = max(300, int(_weather_settings.get("refresh_minutes", DEFAULT_WEATHER_REFRESH_MINUTES)) * 60)
    if (_last_weather_check is None or now - _last_weather_check >= weather_interval) and now >= _weather_retry_after:
        _weather_future = _weather_executor.submit(get_weather)


def main():
    global _command_server, _last_media_check, _last_media_data
    configure_logging()
    logger.info("CYD v%d telemetry sender started (%s, IP %s, port %s)", TELEMETRY_VERSION, CONNECTION_MODE, ESP32_IP, SERIAL_PORT)
    if _weather_settings.get("enabled", False):
        logger.info("Weather enabled for %s", _weather_settings.get("location", ""))
    if _optional_import("psutil") is None:
        logger.warning("psutil is unavailable; system metrics will be null")
    if CONNECTION_MODE != "usb_only":
        start_command_listener()
    if CONNECTION_MODE == "wifi_only":
        if _enable_wifi_over_attached_usb():
            time.sleep(0.3)
    else:
        _connect_usb(force=True)
    refresh_device_capabilities(force=True)
    push_display_config(force=False)
    try:
        while True:
            system = get_system_stats()
            gpu = get_gpu_stats()
            now = time.monotonic()
            if _last_media_check is None or now - _last_media_check >= MUSIC_UPDATE_INTERVAL:
                _last_media_check = now
                media = get_media_info()
                if media is not None:
                    _last_media_data = media
            _poll_weather_async(now)
            payload = build_telemetry(system, gpu, _last_media_data or _empty_media_info(), _last_weather_data)
            send_telemetry(payload)
            if _last_media_data is not None:
                send_artwork(_last_media_data)
            push_display_config()
            time.sleep(UPDATE_INTERVAL)
    except KeyboardInterrupt:
        logger.info("Sender stopped")
    finally:
        stop_media_worker()
        _close_serial()
        shutdown_nvml()
        if _command_server is not None:
            try:
                _command_server.shutdown()
            finally:
                _command_server.server_close()
            _command_server = None
        for executor in (_weather_executor, _usb_probe_executor):
            try:
                executor.shutdown(wait=False, cancel_futures=True)
            except TypeError:  # Python 3.8 compatibility
                executor.shutdown(wait=False)


def self_test():
    """Exercise imports that must survive PyInstaller lazy-loading."""
    configure_logging(console=True)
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
