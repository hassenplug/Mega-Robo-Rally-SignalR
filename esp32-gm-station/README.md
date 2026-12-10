# ESP32 GM Station (Waveshare ESP32-S3-Touch-AMOLED-2.06)

A handheld GM display: joins the game WiFi, polls the game server, and shows the GM page's
information as swipeable screens. Design and decisions: [../documents/GM_STATION_DESIGN.md](../documents/GM_STATION_DESIGN.md).

**Status (2026-12-10): version M1, read-only. It compiles; it has never run on a board.**
Screens built: Home, Robots, Diagnostics. Not built yet: Game (Next State / End Game / Start),
the robot sheet (connect, Sit Out, computer level), Setup, Results, Board, dimming, alerts
(design doc §11, M2 onward). It has no way to change anything on the server yet.

## What it does

- Polls `GET /api/state` about every second (read-only, no SignalR broadcast) from a network task
  on core 0; LVGL runs on core 1, so a dead server never freezes touch.
- Fetches `GET /api/robot/info` (location, facing, battery) every 2 s **only while the Robots
  screen is showing**.
- **Header** (40 px): screen name, game state (`S4 Program`), a red `!n` badge when robots have a
  pending player message, and a link dot (green = fresh data, red = stale). **Tap the header to go Home.**
- **Swipe left/right** for the next/previous screen. **Drag up** for the detail of a screen, **drag
  down** to scroll back. When the server cannot be reached the data is dimmed with a reason on top
  ("Wi-Fi...", "Server...", "No data for 12 s").

## Libraries and versions

Waveshare's examples pin their own libraries, and they differ from the Freenove player station's
(that one uses LVGL 8.4; this board needs **LVGL 9.3.0**). Use Waveshare's copies:

| Part | Version | Where |
|---|---|---|
| esp32 core (Espressif) | **3.3.11** | Boards Manager / `arduino-cli core install esp32:esp32@3.3.11` |
| LVGL, GFX Library for Arduino, Arduino_DriveBus, XPowersLib, SensorLib, `board_config` | as shipped (LVGL 9.3.0, GFX 1.6.0, XPowersLib 0.3.0) | `examples/arduino/libraries/` in [waveshareteam/ESP32-S3-Touch-AMOLED-2.06](https://github.com/waveshareteam/ESP32-S3-Touch-AMOLED-2.06) |
| ArduinoJson | 7.4.2 | Library Manager |

1. Copy everything in that repo's `examples/arduino/libraries/` (including `lv_conf.h`, which sits
   beside the `lvgl` folder) into your Arduino `libraries` folder.
2. **Edit `lv_conf.h`:** change `#define LV_USE_STDLIB_MALLOC    LV_STDLIB_BUILTIN` to
   `LV_STDLIB_CLIB`. The default 64 KB LVGL heap is too small for these screens; this uses the
   normal heap, which spills into the 8 MB of PSRAM. (Done in the build below; not yet tried on a board.)
3. Copy `config.example.h` to `config.h` and fill in the WiFi name and password and the server IP
   (`config.h` is git-ignored; do not commit it).

## Build

Arduino IDE: board **ESP32S3 Dev Module**, USB CDC On Boot **Enabled**, PSRAM **OPI PSRAM**,
Flash Size **32MB**, Partition Scheme **32M Flash (4.8MB APP/22MB LittleFS)**.

Or with `arduino-cli`:

```
arduino-cli compile --fqbn esp32:esp32:esp32s3:CDCOnBoot=cdc,FlashSize=32M,PSRAM=opi,PartitionScheme=app5M_little24M_32MB esp32-gm-station
```

Last build (2026-12-10, arduino-cli 1.6.0): 1,481,047 bytes, 31 % of the 4.7 MB app partition; 59 KB
(18 %) static RAM. Warnings only inside the vendor libraries. If you use arduino-cli from Git Bash on
Windows, put Windows-style paths (`C:/...`) in its YAML config: the Windows executable reads
`/c/...` as `C:\c\...`.

Upload over USB-C. To enter download mode: hold BOOT while powering on (or while plugging in).

## First run on the board (design doc M0): check these in order

1. Serial monitor at 115200: "GM station starting", then "Setup done". Anything else is a bring-up
   problem (look for `gfx->begin() failed`, `FT3168 init failed`, `AXP2101 init failed`).
2. **Screen and touch.** Do taps land where you touch (no swapped or flipped axes)? The touch
   coordinates are passed to LVGL unchanged; if x/y are swapped or mirrored, change `touchReadCb()` in
   the `.ino`. Does a swipe move between screens smoothly, and does the header tap go Home?
3. **WiFi.** Joins the game SSID? The ESP32-S3 is 2.4 GHz only: check the router's game network
   offers 2.4 GHz. Diagnostics shows SSID, IP and signal.
4. **Server.** Diagnostics should show `OK` and a round-trip time. Time `/api/state` while a game is
   running on the Pi 4 (the design doc's open measurement).
5. **Parsing against the real payload.** Home should show the same robots, colours, F/E/C and
   statuses as the GM page. The parser has been compiled, not run; it has not seen a real
   `/api/state` response.
6. **Power chip.** Diagnostics "Device" shows battery % and charging. Waveshare's example never
   calls `power.begin()`; this firmware does (standard XPowersLib). If it reads "no battery" with a
   battery plugged in, that is the first thing to check.
7. Measure: board size in mm, whether the speaker is fitted, battery runtime.

## Known gaps in this version

- No actions at all (read-only), no dimming/sleep, no alerts beyond the badge.
- Screens that appear only in some game states (Setup, Results, Board) are not built.
- Up to six robots are shown; extra robots in the payload are ignored.
- Robot names are assumed ASCII.
- The screen never turns off; AMOLED burn-in mitigation (dimming) is planned for M4.
