import queue
import subprocess
import sys
import threading
import os
import json
import urllib.request
from pathlib import Path

import customtkinter as ctk

import config_manager
import device_transport


CLIENT_ROOT = Path(__file__).resolve().parent
PROJECT_ROOT = config_manager.PROJECT_ROOT
PLATFORMIO_ENV = "cyd-2432s028"
PLATFORMIO_OTA_ENV = "cyd-2432s028-ota"
PYTHON_EXECUTABLE = sys.executable
WARSAW_OFFSETS = (3600, 0)
WARSAW_TIMEZONE = config_manager.WARSAW_TIMEZONE


def _safe_int(value, default):
    if isinstance(value, bool):
        return default
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


def firmware_build_command():
    return ["platformio", "run", "-e", PLATFORMIO_ENV]


def firmware_usb_upload_command(port="auto"):
    command = ["platformio", "run", "-e", PLATFORMIO_ENV, "-t", "upload"]
    if port and port.lower() != "auto":
        command.extend(["--upload-port", port])
    return command


def firmware_ota_upload_command(ip_address, auth_token=""):
    return [
        "platformio",
        "run",
        "-e",
        PLATFORMIO_OTA_ENV,
        "-t",
        "upload",
        "--upload-port",
        ip_address,
    ]


def firmware_ota_upload_env(auth_token=""):
    if not auth_token:
        return None
    env = os.environ.copy()
    existing = env.get("PLATFORMIO_UPLOAD_FLAGS", "").strip()
    auth_flag = f"--auth={auth_token}"
    env["PLATFORMIO_UPLOAD_FLAGS"] = f"{existing} {auth_flag}".strip() if existing else auth_flag
    return env


def sender_run_command():
    return [PYTHON_EXECUTABLE, "send_stats.py"]


def sender_exe_build_command():
    return [
        PYTHON_EXECUTABLE,
        "-m",
        "PyInstaller",
        "--clean",
        str(CLIENT_ROOT / "send_stats.spec"),
    ]


def sender_exe_output_dir():
    return PROJECT_ROOT / "dist"


class PcControlPanel(ctk.CTk):
    def __init__(self):
        super().__init__()
        self.title("CYD PC Stats Control Panel")
        self.geometry("1080x780")
        self.minsize(760, 580)
        self.resizable(True, True)
        self.command_queue = queue.Queue()
        self.sender_process = None
        self.command_process = None
        self.running_command = False
        self.command_success_callback = None
        self.restart_sender_after_command = False
        self._suppress_sender_restart = False
        self._closing = False
        self._layout_columns = None

        self.settings = config_manager.load_settings()
        self._build_ui()
        self._load_fields()
        if hasattr(self, "bind"):
            self.bind("<Configure>", self._on_window_configure)
        if hasattr(self, "protocol"):
            self.protocol("WM_DELETE_WINDOW", self._on_close)
        self.after(100, self._poll_command_queue)

    def _on_window_configure(self, event=None):
        if event is not None and event.widget is not self:
            return
        width = getattr(event, "width", None) or self.winfo_width()
        if width > 1:
            self._apply_responsive_layout(width)

    def _apply_responsive_layout(self, width):
        cols = 2 if width >= 860 else 1
        if cols == getattr(self, "_layout_columns", None):
            return
        self._layout_columns = cols
        if cols == 2:
            self.scroll_frame.grid_columnconfigure(0, weight=1, uniform="cols")
            self.scroll_frame.grid_columnconfigure(1, weight=1, uniform="cols")
            self.left_column.grid(row=0, column=0, padx=(0, 6), pady=0, sticky="new")
            self.right_column.grid(row=0, column=1, padx=(6, 0), pady=0, sticky="new")
        else:
            self.scroll_frame.grid_columnconfigure(0, weight=1, uniform="")
            self.scroll_frame.grid_columnconfigure(1, weight=0, uniform="")
            self.left_column.grid(row=0, column=0, padx=0, pady=(0, 8), sticky="new")
            self.right_column.grid(row=1, column=0, padx=0, pady=0, sticky="new")

    def _build_ui(self):
        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=5)
        self.grid_rowconfigure(1, weight=0)
        self.grid_rowconfigure(2, weight=0)
        self.grid_rowconfigure(3, weight=1)

        self.scroll_frame = ctk.CTkScrollableFrame(self, fg_color="transparent")
        self.scroll_frame.grid(row=0, column=0, padx=12, pady=(8, 4), sticky="nsew")
        self.left_column = ctk.CTkFrame(self.scroll_frame, fg_color="transparent")
        self.right_column = ctk.CTkFrame(self.scroll_frame, fg_color="transparent")
        self.left_column.grid_columnconfigure(0, weight=1)
        self.right_column.grid_columnconfigure(0, weight=1)

        config_frame = ctk.CTkFrame(self.left_column)
        config_frame.grid(row=0, column=0, sticky="new")
        config_frame.grid_columnconfigure(1, weight=1)

        self.ssid_var = ctk.StringVar()
        self.password_var = ctk.StringVar()
        self.ntp_var = ctk.StringVar()
        self.timezone_var = ctk.StringVar(value="Manual")
        self.gmt_offset_var = ctk.StringVar()
        self.daylight_offset_var = ctk.StringVar()
        self.ip_var = ctk.StringVar()
        self.telemetry_token_var = ctk.StringVar()
        self.media_token_var = ctk.StringVar()
        self.connection_mode_var = ctk.StringVar(value="Wi-Fi only")
        self.serial_port_var = ctk.StringVar(value="auto")
        self.weather_enabled_var = ctk.BooleanVar(value=False)
        self.weather_location_var = ctk.StringVar()
        self.weather_units_var = ctk.StringVar(value="celsius")
        self.weather_refresh_var = ctk.StringVar()
        self.lhm_enabled_var = ctk.BooleanVar(value=True)
        self.lhm_url_var = ctk.StringVar(value="http://localhost:8085/data.json")
        self.theme_var = ctk.StringVar(value="cyberpunk")
        self.layout_var = ctk.StringVar(value="balanced")
        self.animations_var = ctk.BooleanVar(value=True)
        self.reduced_motion_var = ctk.BooleanVar(value=False)
        self.brightness_mode_var = ctk.StringVar(value="auto")
        self.manual_brightness_var = ctk.StringVar(value="70")
        self.cpu_alert_var = ctk.StringVar(value="90")
        self.gpu_alert_var = ctk.StringVar(value="90")
        self.temp_alert_var = ctk.StringVar(value="75")
        self.memory_alert_var = ctk.StringVar(value="90")
        self.sleep_enabled_var = ctk.BooleanVar(value=False)
        self.sleep_start_var = ctk.StringVar(value="23:00")
        self.sleep_end_var = ctk.StringVar(value="07:00")

        ctk.CTkLabel(config_frame, text="Connection").grid(row=0, column=0, padx=8, pady=3, sticky="w")
        self.connection_menu = ctk.CTkOptionMenu(
            config_frame,
            variable=self.connection_mode_var,
            values=["Wi-Fi only", "USB only", "USB preferred, Wi-Fi backup"],
            command=self._connection_changed,
        )
        self.connection_menu.grid(row=0, column=1, padx=8, pady=3, sticky="ew")
        ctk.CTkLabel(config_frame, text="CYD USB port").grid(row=1, column=0, padx=8, pady=3, sticky="w")
        port_frame = ctk.CTkFrame(config_frame, fg_color="transparent")
        port_frame.grid(row=1, column=1, padx=8, pady=3, sticky="ew")
        port_frame.grid_columnconfigure(0, weight=1)
        self.serial_port_menu = ctk.CTkOptionMenu(port_frame, variable=self.serial_port_var, values=["auto"])
        self.serial_port_menu.grid(row=0, column=0, sticky="ew")
        ctk.CTkButton(port_frame, text="Refresh", width=72, command=self._refresh_serial_ports).grid(row=0, column=1, padx=(6, 0))

        fields = [
            ("Wi-Fi SSID", self.ssid_var, False),
            ("Wi-Fi password", self.password_var, True),
            ("NTP server", self.ntp_var, False),
            ("CYD IP", self.ip_var, False),
        ]
        self.wifi_widgets = []
        for row, (label, variable, hidden) in enumerate(fields, start=2):
            ctk.CTkLabel(config_frame, text=label).grid(
                row=row, column=0, padx=8, pady=3, sticky="w"
            )
            entry = ctk.CTkEntry(
                config_frame,
                textvariable=variable,
                show="*" if hidden else "",
            )
            entry.grid(row=row, column=1, padx=8, pady=3, sticky="ew")
            if label in {"Wi-Fi SSID", "Wi-Fi password", "NTP server", "CYD IP"}:
                self.wifi_widgets.extend((entry,))

        ctk.CTkLabel(config_frame, text="Timezone").grid(
            row=6, column=0, padx=8, pady=3, sticky="w"
        )
        timezone_menu = ctk.CTkOptionMenu(
            config_frame,
            variable=self.timezone_var,
            values=["Warsaw", "Manual"],
            command=self._timezone_changed,
        )
        timezone_menu.grid(row=6, column=1, padx=8, pady=3, sticky="w")

        ctk.CTkLabel(config_frame, text="GMT offset seconds").grid(
            row=7, column=0, padx=8, pady=3, sticky="w"
        )
        gmt_entry = ctk.CTkEntry(config_frame, textvariable=self.gmt_offset_var)
        gmt_entry.grid(row=7, column=1, padx=8, pady=3, sticky="ew")
        ctk.CTkLabel(config_frame, text="Daylight offset seconds").grid(
            row=8, column=0, padx=8, pady=3, sticky="w"
        )
        daylight_entry = ctk.CTkEntry(config_frame, textvariable=self.daylight_offset_var)
        daylight_entry.grid(row=8, column=1, padx=8, pady=3, sticky="ew")
        ctk.CTkLabel(config_frame, text="Telemetry token").grid(
            row=9, column=0, padx=8, pady=3, sticky="w"
        )
        ctk.CTkEntry(
            config_frame,
            textvariable=self.telemetry_token_var,
            placeholder_text="Telemetry token",
            show="*",
        ).grid(row=9, column=1, padx=8, pady=3, sticky="ew")
        ctk.CTkLabel(config_frame, text="Media control token").grid(
            row=10, column=0, padx=8, pady=(3, 6), sticky="w"
        )
        media_token_frame = ctk.CTkFrame(config_frame, fg_color="transparent")
        media_token_frame.grid(row=10, column=1, padx=8, pady=(3, 6), sticky="ew")
        media_token_frame.grid_columnconfigure(0, weight=1)
        ctk.CTkEntry(
            media_token_frame,
            textvariable=self.media_token_var,
            placeholder_text="Media control token",
            show="*",
        ).grid(row=0, column=0, padx=(0, 6), sticky="ew")
        ctk.CTkButton(
            media_token_frame, text="Generate tokens", width=120, command=self._generate_tokens
        ).grid(row=0, column=1)

        display_frame = ctk.CTkFrame(self.right_column)
        display_frame.grid(row=0, column=0, pady=(0, 6), sticky="ew")
        display_frame.grid_columnconfigure(1, weight=1)
        display_frame.grid_columnconfigure(3, weight=1)
        ctk.CTkLabel(display_frame, text="Theme").grid(row=0, column=0, padx=(8, 4), pady=4, sticky="w")
        ctk.CTkOptionMenu(display_frame, variable=self.theme_var, values=sorted(config_manager.THEMES)).grid(row=0, column=1, padx=(4, 8), pady=4, sticky="ew")
        ctk.CTkLabel(display_frame, text="Home layout").grid(row=0, column=2, padx=(8, 4), pady=4, sticky="w")
        ctk.CTkOptionMenu(display_frame, variable=self.layout_var, values=sorted(config_manager.LAYOUTS)).grid(row=0, column=3, padx=(4, 8), pady=4, sticky="ew")
        ctk.CTkLabel(display_frame, text="Brightness").grid(row=1, column=0, padx=(8, 4), pady=4, sticky="w")
        ctk.CTkOptionMenu(display_frame, variable=self.brightness_mode_var, values=sorted(config_manager.BRIGHTNESS_MODES)).grid(row=1, column=1, padx=(4, 8), pady=4, sticky="ew")
        ctk.CTkLabel(display_frame, text="Manual brightness %").grid(row=1, column=2, padx=(8, 4), pady=4, sticky="w")
        ctk.CTkEntry(display_frame, textvariable=self.manual_brightness_var, width=70).grid(row=1, column=3, padx=(4, 8), pady=4, sticky="ew")

        toggles_frame = ctk.CTkFrame(display_frame, fg_color="transparent")
        toggles_frame.grid(row=2, column=0, columnspan=4, padx=8, pady=4, sticky="ew")
        ctk.CTkCheckBox(toggles_frame, text="Animations", variable=self.animations_var).pack(side="left", padx=(0, 8))
        ctk.CTkCheckBox(toggles_frame, text="Reduced motion", variable=self.reduced_motion_var).pack(side="left", padx=(0, 8))
        ctk.CTkCheckBox(toggles_frame, text="Scheduled sleep", variable=self.sleep_enabled_var).pack(side="left", padx=(0, 6))
        ctk.CTkEntry(toggles_frame, textvariable=self.sleep_start_var, width=52).pack(side="left")
        ctk.CTkLabel(toggles_frame, text="to").pack(side="left", padx=4)
        ctk.CTkEntry(toggles_frame, textvariable=self.sleep_end_var, width=52).pack(side="left")

        alerts_frame = ctk.CTkFrame(display_frame, fg_color="transparent")
        alerts_frame.grid(row=3, column=0, columnspan=4, padx=4, pady=(2, 6), sticky="ew")
        for column in range(4):
            alerts_frame.grid_columnconfigure(column, weight=1, uniform="alerts")
        alert_fields = [
            ("CPU alert %", self.cpu_alert_var), ("GPU alert %", self.gpu_alert_var),
            ("GPU temp C", self.temp_alert_var), ("Memory alert %", self.memory_alert_var),
        ]
        for column, (label, variable) in enumerate(alert_fields):
            ctk.CTkLabel(alerts_frame, text=label).grid(row=0, column=column, padx=4, pady=(2, 0), sticky="w")
            ctk.CTkEntry(alerts_frame, textvariable=variable, width=70).grid(row=1, column=column, padx=4, pady=(0, 2), sticky="ew")

        weather_frame = ctk.CTkFrame(self.right_column)
        weather_frame.grid(row=1, column=0, pady=(0, 6), sticky="ew")
        weather_frame.grid_columnconfigure(1, weight=1)
        ctk.CTkCheckBox(weather_frame, text="Enable weather (Open-Meteo)", variable=self.weather_enabled_var).grid(
            row=0, column=0, columnspan=2, padx=8, pady=(6, 3), sticky="w"
        )
        weather_fields = [
            ("Weather city or postal code", self.weather_location_var),
            ("Refresh minutes", self.weather_refresh_var),
        ]
        for row, (label, variable) in enumerate(weather_fields, start=1):
            ctk.CTkLabel(weather_frame, text=label).grid(row=row, column=0, padx=8, pady=3, sticky="w")
            ctk.CTkEntry(weather_frame, textvariable=variable).grid(row=row, column=1, padx=8, pady=3, sticky="ew")
        ctk.CTkLabel(weather_frame, text="Temperature units").grid(row=3, column=0, padx=8, pady=(3, 6), sticky="w")
        ctk.CTkOptionMenu(weather_frame, variable=self.weather_units_var, values=["celsius", "fahrenheit"]).grid(
            row=3, column=1, padx=8, pady=(3, 6), sticky="w"
        )

        sensors_frame = ctk.CTkFrame(self.right_column)
        sensors_frame.grid(row=2, column=0, sticky="ew")
        sensors_frame.grid_columnconfigure(2, weight=1)
        ctk.CTkCheckBox(sensors_frame, text="Enable LHM", variable=self.lhm_enabled_var).grid(
            row=0, column=0, padx=8, pady=6, sticky="w"
        )
        ctk.CTkLabel(sensors_frame, text="LHM URL").grid(row=0, column=1, padx=(8, 4), pady=6, sticky="w")
        ctk.CTkEntry(sensors_frame, textvariable=self.lhm_url_var).grid(
            row=0, column=2, padx=8, pady=6, sticky="ew"
        )

        self._apply_responsive_layout(1080)

        self.button_frame = ctk.CTkFrame(self)
        self.button_frame.grid(row=1, column=0, padx=12, pady=(2, 4), sticky="ew")
        for column in range(5):
            self.button_frame.grid_columnconfigure(column, weight=1)

        self.command_buttons = []
        buttons = [
            ("Save config", self.save_config),
            ("Build firmware", self.build_firmware),
            ("Upload USB", self.upload_usb),
            ("Upload OTA", self.upload_ota),
            ("Run sender", self.run_sender),
            ("Stop sender", self.stop_sender),
            ("Build sender EXE", self.build_sender_exe),
            ("Check device", self.check_device),
            ("Sync from CYD", self.sync_from_cyd),
        ]
        for index, (label, command) in enumerate(buttons):
            button = ctk.CTkButton(self.button_frame, text=label, command=command)
            button.grid(
                row=index // 5,
                column=index % 5,
                padx=5,
                pady=4,
                sticky="ew",
            )
            if label != "Stop sender":
                self.command_buttons.append(button)

        self.status_var = ctk.StringVar(value="Ready")
        self.status_label = ctk.CTkLabel(self, textvariable=self.status_var, anchor="w")
        self.status_label.grid(row=2, column=0, padx=12, pady=(0, 2), sticky="ew")

        self.output_box = ctk.CTkTextbox(self, height=155, wrap="word")
        self.output_box.grid(row=3, column=0, padx=12, pady=(0, 8), sticky="nsew")

    def _load_fields(self):
        wifi = self.settings.get("wifi", {})
        time_settings = self.settings.get("time", {})
        esp32 = self.settings.get("esp32", {})
        security = self.settings.get("security", {}) or {}
        weather = self.settings.get("weather", {})
        sensors = self.settings.get("sensors", {}) or {}
        connection = self.settings.get("connection", {})
        labels = {
            "wifi_only": "Wi-Fi only",
            "usb_only": "USB only",
            "usb_preferred": "USB preferred, Wi-Fi backup",
        }
        self.connection_mode_var.set(labels.get(connection.get("mode"), "Wi-Fi only"))
        self.serial_port_var.set(connection.get("serial_port") or "auto")
        self._refresh_serial_ports()
        self.ssid_var.set(wifi.get("ssid", ""))
        self.password_var.set(wifi.get("password", ""))
        self.ntp_var.set(time_settings.get("ntp_server", "pool.ntp.org"))
        gmt_offset = _safe_int(time_settings.get("gmt_offset_sec", 3600), 3600)
        daylight_offset = _safe_int(time_settings.get("daylight_offset_sec", 0), 0)
        self.gmt_offset_var.set(str(gmt_offset))
        self.daylight_offset_var.set(str(daylight_offset))
        self.ip_var.set(esp32.get("ip", config_manager.DEFAULT_ESP32_IP))
        self.telemetry_token_var.set(security.get("telemetry_token", ""))
        self.media_token_var.set(security.get("media_control_token", ""))
        self.weather_enabled_var.set(bool(weather.get("enabled", False)))
        self.weather_location_var.set(str(weather.get("location", "Warsaw, Poland")))
        self.weather_units_var.set(weather.get("units", "celsius"))
        self.weather_refresh_var.set(str(weather.get("refresh_minutes", 10)))
        if hasattr(self, "lhm_enabled_var"):
            self.lhm_enabled_var.set(bool(sensors.get("lhm_enabled", True)))
        if hasattr(self, "lhm_url_var"):
            self.lhm_url_var.set(str(sensors.get("lhm_url", "http://localhost:8085/data.json")))
        self._load_display_fields()
        if time_settings.get("timezone") == WARSAW_TIMEZONE or (gmt_offset, daylight_offset) == WARSAW_OFFSETS:
            self.timezone_var.set("Warsaw")
        else:
            self.timezone_var.set("Manual")
        self._connection_changed(self.connection_mode_var.get())

    def _load_display_fields(self):
        display = self.settings.get("display", {})
        self.theme_var.set(display.get("theme", "cyberpunk"))
        self.layout_var.set(display.get("layout", "balanced"))
        self.animations_var.set(bool(display.get("animations", True)))
        self.reduced_motion_var.set(bool(display.get("reduced_motion", False)))
        self.brightness_mode_var.set(display.get("brightness_mode", "auto"))
        if hasattr(self, "manual_brightness_var"):
            self.manual_brightness_var.set(str(_safe_int(display.get("manual_brightness", 70), 70)))
        alerts = display.get("alert_thresholds", {})
        self.cpu_alert_var.set(str(alerts.get("cpu_percent", 90)))
        self.gpu_alert_var.set(str(alerts.get("gpu_percent", 90)))
        self.temp_alert_var.set(str(alerts.get("gpu_temperature_c", 75)))
        self.memory_alert_var.set(str(alerts.get("memory_percent", 90)))
        sleep = display.get("sleep", {})
        self.sleep_enabled_var.set(bool(sleep.get("enabled", False)))
        self.sleep_start_var.set(str(sleep.get("start", "23:00")))
        self.sleep_end_var.set(str(sleep.get("end", "07:00")))

    def _generate_tokens(self):
        telemetry = config_manager._new_token()
        media = config_manager._new_token()
        while media == telemetry:
            media = config_manager._new_token()
        self.telemetry_token_var.set(telemetry)
        self.media_token_var.set(media)
        self.status_var.set("Generated new security tokens")

    def _refresh_serial_ports(self):
        selected = self.serial_port_var.get() or "auto"
        values = ["auto", *device_transport.serial_ports()]
        if selected not in values:
            values.append(selected)
        self.serial_port_menu.configure(values=values)
        self.serial_port_var.set(selected)

    def _connection_changed(self, value):
        usb_enabled = value != "Wi-Fi only"
        self.serial_port_menu.configure(state="normal" if usb_enabled else "disabled")
        wifi_enabled = value != "USB only"
        for widget in self.wifi_widgets:
            widget.configure(state="normal" if wifi_enabled else "disabled")

    def _timezone_changed(self, value):
        if value == "Warsaw":
            self.gmt_offset_var.set(str(WARSAW_OFFSETS[0]))
            self.daylight_offset_var.set(str(WARSAW_OFFSETS[1]))

    def _connection_from_fields(self):
        modes = {
            "Wi-Fi only": "wifi_only",
            "USB only": "usb_only",
            "USB preferred, Wi-Fi backup": "usb_preferred",
        }
        return {
            "mode": modes[self.connection_mode_var.get()],
            "serial_port": self.serial_port_var.get() or "auto",
        }

    def _settings_from_fields(self):
        settings = dict(self.settings)
        settings["wifi"] = {
            "ssid": self.ssid_var.get().strip(),
            "password": self.password_var.get(),
        }
        settings["time"] = {
            "ntp_server": self.ntp_var.get().strip() or "pool.ntp.org",
            "timezone": WARSAW_TIMEZONE if self.timezone_var.get() == "Warsaw" else "",
            "gmt_offset_sec": int(self.gmt_offset_var.get().strip()),
            "daylight_offset_sec": int(self.daylight_offset_var.get().strip()),
        }
        settings["esp32"] = {
            "ip": self.ip_var.get().strip() or config_manager.DEFAULT_ESP32_IP,
        }
        settings["connection"] = self._connection_from_fields()
        settings["weather"] = {
            "enabled": bool(self.weather_enabled_var.get()),
            "location": self.weather_location_var.get().strip(),
            "units": self.weather_units_var.get(),
            "refresh_minutes": int(self.weather_refresh_var.get().strip()),
        }
        previous_sensors = (self.settings.get("sensors", {}) or {})
        settings["sensors"] = {
            "lhm_enabled": bool(self.lhm_enabled_var.get()) if hasattr(self, "lhm_enabled_var") else bool(previous_sensors.get("lhm_enabled", True)),
            "lhm_url": self.lhm_url_var.get().strip() if hasattr(self, "lhm_url_var") else str(previous_sensors.get("lhm_url", "http://localhost:8085/data.json")),
        }
        previous_display = (self.settings.get("display", {}) or {})
        manual_brightness = (
            int(self.manual_brightness_var.get().strip())
            if hasattr(self, "manual_brightness_var")
            else _safe_int(previous_display.get("manual_brightness", 70), 70)
        )
        display_payload = {
            "theme": self.theme_var.get(),
            "layout": self.layout_var.get(),
            "animations": bool(self.animations_var.get()),
            "reduced_motion": bool(self.reduced_motion_var.get()),
            "brightness_mode": self.brightness_mode_var.get(),
            "manual_brightness": manual_brightness,
            "alert_thresholds": {
                "cpu_percent": int(self.cpu_alert_var.get()),
                "gpu_percent": int(self.gpu_alert_var.get()),
                "gpu_temperature_c": int(self.temp_alert_var.get()),
                "memory_percent": int(self.memory_alert_var.get()),
            },
            "sleep": {
                "enabled": bool(self.sleep_enabled_var.get()),
                "start": self.sleep_start_var.get().strip(),
                "end": self.sleep_end_var.get().strip(),
            },
        }
        if "trend_seconds" in previous_display:
            display_payload["trend_seconds"] = previous_display["trend_seconds"]
        settings["display"] = display_payload
        telemetry_token = self.telemetry_token_var.get().strip()
        media_token = self.media_token_var.get().strip()
        if not telemetry_token:
            telemetry_token = config_manager._new_token()
            self.telemetry_token_var.set(telemetry_token)
        if not media_token:
            media_token = config_manager._new_token()
            while media_token == telemetry_token:
                media_token = config_manager._new_token()
            self.media_token_var.set(media_token)
        settings["security"] = {
            "telemetry_token": telemetry_token,
            "media_control_token": media_token,
        }
        return settings

    def save_config(self):
        try:
            candidate = self._settings_from_fields()
            config_manager.save_settings(candidate)
            self.settings = candidate
            self._append_output("Saved config/settings.json and src/config.local.h")
            self.status_var.set("Config saved")
            sender = getattr(self, "sender_process", None)
            if sender and sender.poll() is None and not getattr(self, "_suppress_sender_restart", False):
                self.stop_sender()
                self.run_sender()
            return True
        except (ValueError, TypeError, OSError) as error:
            self.status_var.set("Configuration is invalid")
            self._append_output(f"Config error: {error}")
            return False

    def build_firmware(self):
        self._run_command(firmware_build_command(), "Building firmware")

    def upload_usb(self):
        if not self.save_config():
            return
        self.restart_sender_after_command = bool(self.sender_process and self.sender_process.poll() is None)
        if self.restart_sender_after_command:
            self.stop_sender()
        self._run_command(
            firmware_usb_upload_command(self.serial_port_var.get()),
            "Uploading firmware over USB",
            save_config=False,
        )

    def _restart_sender_if_needed(self):
        if self.restart_sender_after_command:
            self.restart_sender_after_command = False
            self.run_sender()

    def upload_ota(self):
        if self.running_command:
            self.status_var.set("A command is already running")
            return
        if not self.save_config():
            return
        ip = ((self.settings.get("esp32", {}) or {}).get("ip") or "").strip() or config_manager.DEFAULT_ESP32_IP
        auth_token = ((self.settings.get("security", {}) or {}).get("telemetry_token") or "")
        self._run_command(
            firmware_ota_upload_command(ip),
            "Uploading firmware over OTA",
            save_config=False,
            env=firmware_ota_upload_env(auth_token),
        )

    def run_sender(self):
        self._suppress_sender_restart = True
        try:
            if not self.save_config():
                return
        finally:
            self._suppress_sender_restart = False
        self._start_saved_sender()

    def _start_saved_sender(self):
        sender = getattr(self, "sender_process", None)
        if sender and sender.poll() is None:
            self.status_var.set("Sender is already running")
            return
        self.sender_process = subprocess.Popen(
            sender_run_command(),
            cwd=CLIENT_ROOT,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        self.status_var.set("Sender running")
        self._append_output("Started send_stats.py")

    def stop_sender(self):
        sender = getattr(self, "sender_process", None)
        if not sender or sender.poll() is not None:
            self.sender_process = None
            self.status_var.set("Sender is not running")
            return
        try:
            sender.terminate()
            try:
                sender.wait(timeout=3)
            except subprocess.TimeoutExpired:
                sender.kill()
                sender.wait(timeout=2)
        finally:
            if sender.stdout:
                try:
                    sender.stdout.close()
                except Exception:
                    pass
            self.sender_process = None
        self.status_var.set("Sender stopped")
        self._append_output("Stopped send_stats.py")

    def _on_close(self):
        self._closing = True
        sender = getattr(self, "sender_process", None)
        if sender and sender.poll() is None:
            self.stop_sender()
        cmd = getattr(self, "command_process", None)
        if cmd and cmd.poll() is None:
            try:
                cmd.terminate()
                cmd.wait(timeout=2)
            except Exception:
                try:
                    cmd.kill()
                except Exception:
                    pass
        self.destroy()

    def build_sender_exe(self):
        self._run_command(
            sender_exe_build_command(),
            "Building sender EXE",
            on_success=self.open_sender_exe_folder,
        )

    def open_sender_exe_folder(self):
        output_dir = sender_exe_output_dir()
        output_dir.mkdir(exist_ok=True)
        os.startfile(output_dir)
        self._append_output(f"Opened {output_dir}")

    def _fetch_device_status(self, mode, token, serial_port, ip_address):
        if mode != "wifi_only":
            usb = None
            try:
                usb = device_transport.SerialTransport(token, serial_port).connect()
                usb.configure(mode)
                payload = usb.status()
                payload["active_transport"] = "usb"
                return payload
            except Exception as exc:
                if mode == "usb_only":
                    raise
                self.command_queue.put(("output", f"USB unavailable, checking Wi-Fi: {exc}"))
            finally:
                if usb is not None:
                    usb.close()
        addresses = [ip_address, "cyd-pc-stats.local"]
        payload = None
        last_error = None
        for address in dict.fromkeys(value for value in addresses if value):
            try:
                with urllib.request.urlopen(f"http://{address}/status", timeout=3) as response:
                    payload = json.loads(response.read().decode("utf-8"))
                if address != ip_address and payload.get("ip"):
                    self.command_queue.put(("output", f"Discovered device at {payload['ip']}"))
                break
            except Exception as exc:
                last_error = exc
        if payload is None:
            raise last_error or RuntimeError("device not found")
        return payload

    def check_device(self):
        if self.running_command:
            self.status_var.set("A command is already running")
            return
        if not self.save_config():
            return
        self.running_command = True
        self._set_command_buttons("disabled")
        self.status_var.set("Checking device")
        connection = self.settings.get("connection", {}) or {}
        security = self.settings.get("security", {}) or {}
        esp32 = self.settings.get("esp32", {}) or {}
        mode = connection.get("mode", "wifi_only")
        token = security.get("telemetry_token", "")
        serial_port = connection.get("serial_port", "auto")
        ip_address = (esp32.get("ip") or "").strip() or config_manager.DEFAULT_ESP32_IP
        threading.Thread(
            target=self._diagnostics_worker,
            args=(mode, token, serial_port, ip_address),
            daemon=True,
        ).start()

    def _diagnostics_worker(self, mode, token, serial_port, ip_address):
        try:
            payload = self._fetch_device_status(mode, token, serial_port, ip_address)
            self.command_queue.put(("output", json.dumps(payload, indent=2)))
            self.command_queue.put(("done", 0))
        except Exception as exc:
            self.command_queue.put(("error", f"Device check failed: {exc}"))

    def sync_from_cyd(self):
        if self.running_command:
            self.status_var.set("A command is already running")
            return
        self.running_command = True
        self._set_command_buttons("disabled")
        self.status_var.set("Syncing display config from CYD")
        connection = self._connection_from_fields()
        token = self.telemetry_token_var.get().strip()
        ip_address = self.ip_var.get().strip() or config_manager.DEFAULT_ESP32_IP
        threading.Thread(
            target=self._sync_from_cyd_worker,
            args=(connection["mode"], token, connection["serial_port"], ip_address),
            daemon=True,
        ).start()

    def _sync_from_cyd_worker(self, mode, token, serial_port, ip_address):
        try:
            payload = self._fetch_device_status(mode, token, serial_port, ip_address)
            device_display = payload.get("display")
            if not isinstance(device_display, dict):
                raise RuntimeError("device /status does not include display settings")
            self.command_queue.put(("sync_display", device_display))
        except Exception as exc:
            self.command_queue.put(("error", f"Sync from CYD failed: {exc}"))

    def _apply_synced_display(self, device_display):
        merged = dict(self.settings)
        current_display = dict((merged.get("display") or {}))
        for key in (
            "theme",
            "layout",
            "animations",
            "reduced_motion",
            "brightness_mode",
            "manual_brightness",
            "trend_seconds",
            "alert_thresholds",
            "sleep",
        ):
            if key in device_display:
                current_display[key] = device_display[key]
        merged["display"] = current_display
        config_manager.save_settings(merged)
        self.settings = merged
        self._load_display_fields()
        if not config_manager.save_display_sync(config_manager.display_config_digest(current_display)):
            raise OSError("Display settings saved, but could not write .display_sync.json")
        self._append_output("Synced display settings from CYD to config/settings.json")
        sender = getattr(self, "sender_process", None)
        if sender and sender.poll() is None:
            self.stop_sender()
            self._start_saved_sender()

    def _run_command(self, command, status, on_success=None, save_config=True, env=None):
        if self.running_command:
            self.status_var.set("A command is already running")
            return
        if save_config and not self.save_config():
            return
        self.running_command = True
        self.command_success_callback = on_success
        self._set_command_buttons("disabled")
        self.status_var.set(status)
        self._append_output(f"> {' '.join(command)}")
        thread = threading.Thread(
            target=self._command_worker,
            args=(command, env),
            daemon=True,
        )
        thread.start()

    def _command_worker(self, command, env=None):
        process = None
        try:
            process = subprocess.Popen(
                command,
                cwd=PROJECT_ROOT,
                env=env,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                text=True,
            )
            self.command_process = process
            for line in process.stdout or []:
                self.command_queue.put(("output", line.rstrip()))
            return_code = process.wait()
            self.command_queue.put(("done", return_code))
        except Exception as exc:
            self.command_queue.put(("error", str(exc)))
        finally:
            self.command_process = None
            if process is not None and process.stdout is not None:
                try:
                    process.stdout.close()
                except Exception:
                    pass

    def _poll_command_queue(self):
        try:
            while True:
                message_type, payload = self.command_queue.get_nowait()
                if message_type == "output":
                    self._append_output(payload)
                elif message_type == "sync_display":
                    try:
                        self._apply_synced_display(payload)
                    except (ValueError, TypeError, OSError) as exc:
                        self.command_queue.put(("error", f"Sync apply error: {exc}"))
                    else:
                        self.command_queue.put(("done", 0))
                elif message_type == "done":
                    self.running_command = False
                    self._set_command_buttons("normal")
                    self.status_var.set(f"Command finished with exit code {payload}")
                    if payload == 0 and self.command_success_callback:
                        self.command_success_callback()
                    self.command_success_callback = None
                    if self.restart_sender_after_command:
                        self._restart_sender_if_needed()
                elif message_type == "error":
                    self.running_command = False
                    self._set_command_buttons("normal")
                    self.command_success_callback = None
                    self.status_var.set("Command failed")
                    self._append_output(payload)
                    if self.restart_sender_after_command:
                        self._restart_sender_if_needed()
        except queue.Empty:
            pass
        self.after(100, self._poll_command_queue)

    def _append_output(self, text):
        self.output_box.insert("end", f"{text}\n")
        self.output_box.see("end")

    def _set_command_buttons(self, state):
        for button in self.command_buttons:
            button.configure(state=state)


def main():
    ctk.set_appearance_mode("system")
    app = PcControlPanel()
    app.mainloop()


if __name__ == "__main__":
    main()
