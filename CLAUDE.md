# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview
A real-time PC hardware monitoring system for the ESP32-2432S028 (Cheap Yellow Display). It collects CPU, GPU, and memory stats, along with currently playing media from Windows, and displays them on a TFT screen.

## Architecture
- **PC Side (Python)**: `send_stats.py` collects system and media information using `psutil`, `GPUtil`, `pynvml`, and `winsdk`. It sends data to the ESP32 via HTTP GET requests.
- **ESP32 Side (Arduino/C++)**: `src/main.ino` implements a web server that receives stats and media updates, displaying them using the `TFT_eSPI` library.

## Common Commands

### PC Side (Windows)
- **Install Dependencies**: `pip install -r requirements.txt`
- **Run Stats Sender**: `python send_stats.py`
- **Build Executable**: `pyinstaller --onefile --noconsole --noupx --clean send_stats.py`

### ESP32 Side (PlatformIO)
- **Upload Firmware**: `platformio run -e cyd-2432s028 -t upload`

## Key Configuration
- **WiFi & Timezone**: Configured in `src/main.ino` (`ssid`, `password`, `gmtOffset_sec`).
- **ESP32 IP Address**: Configured in `send_stats.py` (`ESP32_IP`).
- **Display Colors**: Customization available in `src/main.ino` via `accentColor` variables.
