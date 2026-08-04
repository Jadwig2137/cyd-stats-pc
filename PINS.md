# ESP32-2432S028 pin reference

This project targets the common ESP32-2432S028 Cheap Yellow Display in landscape orientation.

| Function | GPIO |
| --- | ---: |
| TFT MISO | 12 |
| TFT MOSI | 13 |
| TFT clock | 14 |
| TFT chip select | 15 |
| TFT data/command | 2 |
| TFT backlight | 21 |
| Touch clock | 25 |
| Touch MOSI | 32 |
| Touch chip select | 33 |
| Touch IRQ | 36 |
| Touch MISO | 39 |
| LDR | 34 |
| IR transmitter | 27 |

The XPT2046 touch controller uses its own SPI wiring. Do not replace these pins with the TFT or SD-card SPI defaults without validating the exact CYD board revision.
