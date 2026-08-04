# Verification snapshot

Verified on 2026-08-04 with Python 3.12.13, PlatformIO Core 6.1.19, Espressif32 7.0.1, Arduino-ESP32 2.0.17, and TFT_eSPI 2.5.43.

## Host

- `scripts/verify.ps1`: 23 tests passed, including byte-for-byte regeneration of every committed font array and guards for late Wi-Fi HTTP startup, transparent smooth-font rendering, immediate page changes, clearing dynamic text regions, binary-safe artwork streaming, and artwork resend after cache loss.
- Python compilation passed for the configuration manager, control panel, sender, and font generator.
- The real CustomTkinter control panel remained alive through GUI initialization and was then closed by the smoke test.
- The packaged sender dependency self-test exited with code 0 after importing psutil, GPUtil, NVML, Pillow, Windows SMTC, and Windows storage streams.
- `dist/send_stats.exe`: 19,030,224 bytes; SHA-256 `8675ABE559DE9160FED85351459C0D33E86479A66A837F4C19F16C55E9CBE871`.

## Firmware

- Environment: `cyd-2432s028`.
- RAM: 66,016 / 327,680 bytes (20.1%).
- Application flash: 1,359,633 / 1,966,080 bytes (69.2%).
- `.pio/build/cyd-2432s028/firmware.bin`: 1,366,208 bytes; SHA-256 `DB8898D88D4CE305272FED0227A3F4BBDD6C02B389E8FCA83019E5AE57E470D1`.

## Physical CYD

- Flashed firmware 2.4.0 over CH340 `COM7`; esptool verified the SHA digest of every written region and hard-reset the ESP32.
- Boot diagnostics confirmed Wi-Fi at `192.168.1.22` and successful HTTP-server startup.
- Live `/status` reported firmware 2.4.0, fresh telemetry, approximately 201 KB free heap, and all four optional capabilities.
- Authenticated endpoint acceptance passed for authorization, malformed telemetry, invalid display settings, oversized/wrong-type artwork, valid 112x112 JPEG caching, valid display persistence, and Polish UTF-8 telemetry with a matching artwork ID.
- After photo-based hardware feedback, the display was reflashed with local-surface smooth-font antialiasing and synchronous page changes. Page-slide animation was removed by user preference, telemetry interpolation can no longer cancel a destination redraw, and Performance/Media dynamic text regions are cleared before transparent text is repainted.
- Live artwork diagnostics proved the complete current-track path: sender uploaded a 2,667-byte JPEG, firmware retained all 2,667 bytes through the raw binary endpoint, decoded it as 112x112 with `JDR_OK`, and rendered 49 blocks. The sender now compares its artwork hash with the device cache and resends after a firmware reboot.

These checks prove the host code, packaged dependency set, flashed firmware, network reachability, and live API behavior. Human visual inspection of every theme/layout, touch calibration, live Windows media artwork, backlight response, sleep/wake, animation quality, and OTA remains in the physical checklist in the README.
