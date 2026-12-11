# ESP32 GM Station (Waveshare ESP32-S3-Touch-AMOLED-2.06)

A handheld GM display: joins the game WiFi, polls the game server, and shows the GM page's
information as swipeable screens. Design and decisions: [../documents/GM_STATION_DESIGN.md](../documents/GM_STATION_DESIGN.md).

**Status (2026-12-11): M2 plus the Setup panel (part of M3). It compiles and runs on the board (the
pages show live data); its actions, and Setup, have not been tried against a real server yet.** Screens (drag up/down, no wrap-around; it starts on Home): Standings (ranking by flags, from
`/api/results`), Home, Messages (only while a player message waits; the header badge leads to it), Game, Board (flag positions, from `/api/board/current`), Diagnostics. Swipe
left/right for more tiles: Home has Connections to its right-swipe side and Robots, Robot details
to the left-swipe side; Game has Game controls, Connect (all robots), and Seat picking (state 1 only:
seat claiming and Fill with Computers; Standings is not offered then); Diagnostics has Timing. Also the
Player messages panel and the robot sheet. Not built yet: a detailed Results page (Standings covers
the ranking), robot alerts, Diagnostics settings (the robot message timing table is built: swipe left
on Diagnostics) (design doc §11, rest of M3
and M4). Dimming is built: the screen dims to 25 after 60 s without a touch and wakes on a touch, a
new player message, or state 1 starting. When a game ends the device scrolls to Standings by itself. A low device battery shows a toast at 20 % and 10 % (not
charging).

## What it does (actions, M2)

Every action is a plain GET on the game server, the same call the GM page makes, sent from its own task
so a slow one (connecting a robot) never stalls the data. The result shows as a toast ("Next State:
done" / "failed"). While the data is stale (link dot red), actions are refused with "No connection".

| Where | Control | How | Server call |
|---|---|---|---|
| Game | **Next State** | tap, then tap again within 2.5 s (hidden in state 1) | `/api/state/nextstate` |
| Game | **End Game** | hold 0.8 s | `/api/state/endgame` |
| Game (no game running) | game list + **Start** | pick, then hold 0.8 s | `/api/state/startgame/{id}`; list from `/api/gamedata`; the picker starts on the server's current game (`current` field, needs the server redeployed; until then it shows the first game), unless you pick another |
| Robots | **Connect all** / **Disconnect all** | tap / hold | `/api/robot/connect/all`, `/disconnect/all` |
| Robots, tap a robot | **Connect / Disconnect** | tap | `/api/robot/connect/{id}`, `/disconnect/{id}` |
| robot sheet | **Sit Out** (game running only) | tap | `/api/player/7/{id}/0/0` |
| robot sheet | **Computer player** None to Expert | tap a level | `/api/robot/computer/{id}/{level}` |
| header badge `!n` | **Player messages**, tap one to confirm | tap | `/api/player/3/{id}/0/0` |

A short tap on a hold button only shows "Hold to confirm". Home and the Game screen's "waiting on"
list (state 4 only) are read-only.

## What it shows

- Polls `GET /api/state` about every second (read-only, no SignalR broadcast) from a network task
  on core 0; LVGL runs on core 1, so a dead server never freezes touch.
- Fetches `GET /api/robot/info` (location, facing, battery) every 2 s **only while the Robots
  screen is showing**.
- **Header** (40 px): screen name, turn/phase (`Turn 9 Phase 3`), a red `!n` badge when robots have a
  pending player message, and a link dot (green = fresh data, red = stale). **Tap the header to go Home.**
- **Drag up/down** for the next/previous screen (no wrap-around; the header tap goes Home).
  **Swipe left** for the detail of a screen, **swipe right** to go back. When the server cannot be reached the data is dimmed with a reason on top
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

Last build (2026-12-10, arduino-cli 1.6.0, version M2): 1,574,187 bytes, 33 % of the 4.7 MB app
partition; 61 KB (18 %) static RAM. Warnings only inside the vendor libraries. If you use arduino-cli from Git Bash on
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
8. **Actions, one at a time, against a simulated game (Use Robots off), comparing with the GM page:**
   - Next State: one tap only arms it (yellow); the second tap advances; no double-fire.
   - End Game and Start: a tap shows "Hold to confirm"; a 0.8 s hold acts. Does the long press still
     fire when the finger moves slightly? Does a swipe that starts on the button cancel it?
   - The game list fills the dropdown (it is requested when the app starts, when the Game screen is
     opened with no game running, and when a game stops). Is the open list readable?
   - Robot sheet: Connect/Disconnect (the button follows the robot's state), Sit Out (state 4+ only;
     shows the tapped value for 3 s), each computer level (highlighted when set).
   - Player messages: the `!n` badge appears when a robot has a message; confirming clears it;
     the panel closes itself when none are left.
   - Unplug the Pi or WiFi: the dim "No data" overlay appears, a tap on any action says "No connection".
9. Things the plan flagged to verify: how computers and shut-down robots count in the "n of m ready"
   figure (state 4, from `StatusID`).

## Known gaps in this version

- No dimming/sleep and no alerts beyond the badge.
- Setup (state 1, Fill with Computers), Results and Board are not built.
- Up to six robots are shown; extra robots in the payload are ignored.
- Robot names are assumed ASCII.
- The screen never turns off; AMOLED burn-in mitigation (dimming) is planned for M4.
