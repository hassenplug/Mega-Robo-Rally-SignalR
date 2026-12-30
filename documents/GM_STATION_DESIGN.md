# GM Station: Waveshare ESP32-S3-Touch-AMOLED-2.06 as a handheld GM interface

**Status (2026-12-10): plan, plus M1 and M2 firmware written** in [`esp32-gm-station/`](../esp32-gm-station/README.md):
Home, Robots, Game and Diagnostics screens, polling `/api/state`, and the GM's actions (Next State,
End Game, Start, robot connect / Sit Out / computer level, confirm player messages). It **compiles**
(arduino-cli, esp32 core 3.3.11, Waveshare's pinned libraries); it has **never run on a board**, and
its JSON parsing and actions have not met a real server (no host C++ compiler was available to test
them). M0's bench checks are listed in that README. Everything after M2 (§11) is not built. Facts about the
board come from Waveshare's published pages (§1) and are marked where they were not stated.
Facts about the GM screen come from reading [gmindex.html](../MRR/wwwroot/gmindex.html),
[js/loadrobots.js](../MRR/wwwroot/js/loadrobots.js) and [Program.cs](../MRR/Program.cs).

**Related:** [ESP32_PLAYER_STATION_DESIGN.md](ESP32_PLAYER_STATION_DESIGN.md) (shelved; this plan reuses its
"poll REST, no SignalR on the device" decision and its seat-less, config-file approach),
[../install/NETWORK_SETUP.md](../install/NETWORK_SETUP.md) (the game router),
[GAME_RESULTS_DESIGN.md](GAME_RESULTS_DESIGN.md), [../MRR.Contracts/AllDataPayload.cs](../MRR.Contracts/AllDataPayload.cs).

## 1. Goal and the board

A small, always-in-hand GM display that joins the game Wi-Fi, polls the same data the GM page uses,
and shows the GM page's **Display** panels as swipeable screens, with only the controls a GM needs
mid-game. It is a new, separate Arduino/C++ project in `esp32-gm-station/` (sibling of
`esp32-player-station/`); nothing in `MRR/` has to change for version 1.

**Assumption to confirm (§9, Q2):** it *complements* the Pi's 800×480 kiosk screen rather than
replacing it. Rare or risky functions stay on the Pi screen (§4, "Dropped").

### Board facts (Waveshare docs, read 2026-12-10)

Sources: [docs.waveshare.com/ESP32-S3-Touch-AMOLED-2.06](https://docs.waveshare.com/ESP32-S3-Touch-AMOLED-2.06),
its [Arduino](https://docs.waveshare.com/ESP32-S3-Touch-AMOLED-2.06/Arduino) page and
[product page](https://www.waveshare.com/product/esp32-related/displays/amoled/esp32-s3-touch-amoled-2.06.htm).

| Item | Value |
|---|---|
| MCU / memory | ESP32-S3R8, 8 MB PSRAM, 32 MB flash |
| Display | 2.06" AMOLED, **410 × 502 (portrait)**, CO5300 driver on QSPI (GPIO 4/5/6/7, SCL 11, CS 12, RST 8, TE 13) |
| Touch | FT3168 capacitive, I2C (SCL 14, SDA 15, INT 38, RST 9) |
| Power | Type-C (power, charging, native USB on GPIO 19/20); 3.7 V MX1.25 battery connector; charges while off. Charge current and battery size: not stated |
| Buttons | BOOT (GPIO 0; hold at power-on = download mode) and PWR (readable on GPIO 10; ~6 s hold powers off) |
| Also on board | QMI8658C IMU, PCF85063 RTC, ES8311 codec + NS4150B amplifier + dual-mic chain, TF card slot |
| Arduino support | esp32 core **3.3.11**, Arduino_GFX **1.6.0**, **LVGL 9.3.0**, SensorLib 0.3.1, XPowersLib 0.2.6; board "ESP32S3 Dev Module", USB CDC On Boot = Enabled; examples in `waveshareteam/ESP32-S3-Touch-AMOLED-2.06` (`examples/arduino`) |

**Not stated by the pages, so check on the bench (M0):** physical size in mm (the "Dimensional
Drawing" zip on the Resources page wasn't opened), whether the speaker is fitted or only
headered, and the Wi-Fi bands (the ESP32-S3 silicon is 2.4 GHz only, so the game SSID must
broadcast 2.4 GHz; check the UTR).

**Toolchain consequence:** Waveshare pins **LVGL 9.3.0** and says LVGL 8.4.0 (the Freenove
player-station version) must not be used. The two projects need different library sets, so
keep a separate Arduino libraries setup per project or use PlatformIO. Do not try to share the
player station's pinned zips.

## 2. How the GM screen works today (what we are reproducing)

One page, [gmindex.html](../MRR/wwwroot/gmindex.html), fed by the SignalR `AllDataUpdate` push
(the server also re-broadcasts roughly every 100 ms while a command waits for input). Left: a
robot table, one row per robot: connect toggle, robot button, column 1, column 2. Right: a panel.
The top bar has the game message (`titlemsg`; tapping it opens Turn History), the two column
headings, a **Robots** menu and a **Display** menu. The Display menu picks what the two columns
and the right panel show:

| Display item | Columns | Right panel | Shown when |
|---|---|---|---|
| Off | F/E/C, status | every robot's player messages + direction buttons (only shown here, 2026-12-30) | always |
| Show My Deck | F/E/C, status | selected robot's message / direction buttons, then its deck, discard, last hand (card images; no program cards) | game running |
| Shut Down | **Sit Out** toggle, status | Shut Down panel + Computer Player level | game running |
| Robots | location (R/C + arrow), battery % | tap a robot to swap its AIM base | always |
| Game Control | seat-facing arrow, **Align** | start-game picker / Next State / End Game / Shut Down Pi | always |
| Flag Positions | F/E/C, status | board name + flag list + **Randomize** | **no game running** |
| Results | (robot list hidden) | ranking + per-robot stats | no game running; opens itself when a game stops |
| Robot Selection | F/E/C, status | who is picking, robot bodies, **Fill with Computers** | game state 1; opens itself |

Other controls outside that menu: ☰ menu (Board, QR Codes, Timing, Align on/off, Program Screen
enable/disable, Reload Page), Robots menu (Align, Connect all, Disconnect all).

## 3. Data: what the device pulls

Everything below already exists. **No server change is required for v1.**

| Need | Endpoint | When |
|---|---|---|
| Robots, state, message, setup info | `GET /api/state` (same JSON as `/api/alldata` but **no SignalR broadcast**, added for the ESP32 player station) | every ~1 s, always |
| Location, facing, battery | `GET /api/robot/info` | every 2 s, only while the Robots screen is showing (as the GM page does) |
| Results | `GET /api/results` | once when the game stops, again on entering the screen |
| Flags | `GET /api/board/current` | when the Board screen opens |
| Robot-message timing | `GET /api/timing`, `POST /api/timing/reset` | every 2 s, only while Diagnostics detail is showing |
| Game list (to start one) | `GET /api/gamedata` | when the Game screen opens with no game running. Reply is `{games:[…], current:<GameDataID>}`; `current` (added 2026-12-11, the one server change for the GM station) is the game the server has loaded, and both this picker and the GM page's start with it selected. A device/page talking to an older server simply keeps the first entry |
| Seat facing | `GET /api/seatorientation` | not used (dropped, §4) |

**Why poll, not SignalR:** the same reason as the player station. The SignalR wire protocol has no
mature Arduino client, the game is turn-based, and 1 s is fast enough. `/api/state` is the
read-only twin built for exactly this.

### 3a. Option: subscribe to the push instead of polling

The "no Arduino SignalR client" reason above is weaker than it reads: there is no mature SignalR
*library*, but the hub is stock `AddSignalR()` / `MapHub<DataHub>("/datahub")` with the default JSON
protocol and WebSockets enabled ([Program.cs](../MRR/Program.cs) lines 35 and 77; no MessagePack,
no custom timeouts), and the wire protocol is small enough to speak over a plain WebSocket library
(for example `arduinoWebSockets` or ESP-IDF's `esp_websocket_client`). The phones already connect
exactly that way ([datahub-connection.js](../MRR/wwwroot/js/datahub-connection.js)). Protocol as I
know it from the SignalR spec, **not yet tried against this server (verify in M0):**

1. `POST /datahub/negotiate?negotiateVersion=1` returns a `connectionToken`. (Skipping this step and
   connecting straight to `ws://<server>:5000/datahub` is allowed for WebSocket-only clients.)
2. Open `ws://<server>:5000/datahub?id=<connectionToken>`.
3. Send the handshake `{"protocol":"json","version":1}` followed by the byte `0x1E`; the server
   answers `{}` + `0x1E`.
4. Every message after that is JSON ended by `0x1E`. The push arrives as
   `{"type":1,"target":"AllDataUpdate","arguments":["<json text>"]}`. **The argument is a string
   holding JSON**, so it is parsed twice, which is why `datahub-connection.js` checks
   `typeof data === 'string'`.
5. Keep-alive: the server sends `{"type":6}` pings about every 15 s and drops a client it hasn't
   heard from for 30 s (SignalR defaults). The device must send its own `{"type":6}` at least every
   15 s and treat a missing server ping as a dead link.

What push changes for this design:

- **Gains:** a change shows up in about the time the server takes to send it, and idle time costs
  one tiny ping instead of a request per second. Nothing hits the database on the device's behalf:
  `/api/state` runs `GetAllDataJson()` (a fresh database read) on every poll, while a push reuses a
  broadcast the server was making anyway.
- **Costs:** the server rebroadcasts roughly every 100 ms while a command waits for input, so the
  device would receive and have to discard-or-parse about 10 payloads a second at those times. Keep
  only the newest frame and parse at most once or twice a second. More code to write and debug than a
  `GET` loop, and WebSocket plus reconnect handling on the device.
- **Still needed with push:** the initial state. Don't copy the phones, which call `/api/alldata` on
  connect: that broadcasts to every client. Use `GET /api/state` once after connecting. Keep a slow
  fallback poll (say every 5 s) while the socket is down, and treat "no frame and no ping for 30 s" as
  link lost for the stale-data display (§7).
- **Does not change:** the per-screen extras (`/api/robot/info`, results, board, timing) are not part
  of the broadcast, so they stay as fetches. Actions stay plain `GET`s.

**Decided 2026-12-10: polling first.** v1 polls `/api/state` (M0–M2), since it is the smaller risk and
the endpoint already exists. Put it behind a small "state source" interface in `net.cpp` so a push
source can be added later (M4 or after) if the Pi 4 timing in M0 shows polling load, or if the 1 s
lag is noticeable. Swapping it in then touches only the network task.

**Cost to check, not yet measured:** `GetAllDataJson()` reads the `Robots` table fresh on every
call (the in-memory mirror was removed, ALLPLAYERS_REMOVAL_DESIGN.md), and the Pi 4 is about 11–12× slower than the
dev machine (COMPUTER_PLAYER_DESIGN.md, M0). One extra poll per second is probably
small next to the ~10 Hz re-broadcasts, but M0 must time `/api/state` on the Pi while a game runs.

**Payload fields used** ([AllDataPayload.cs](../MRR.Contracts/AllDataPayload.cs)): `titlemsg`,
`gamestate` (25 = no game running), `totalflags`, `GameConfig` (only in state 1), and per robot
`RobotID`, `RobotName`, `RobotColor`/`RobotColorFG` (6-digit hex, no `#`), `CurrentFlag`,
`FlagEnergyCards`, `StatusToShow`/`StatusColor`, `StatusID`, `ConnectStatusID`/`ConnectStatusColor`/
`ConnectStatusDesc`, `PlayerMsg` (ignore the literal string `"undefined"`, as the GM page does),
`PositionValid`, `Dir`, `ShutDown`, `Computer`, `CardCount`, `PlayerSeat`, `OperatorName`, `Hostname`,
`Priority`. `Password` is not sent by the server and the device never needs it.

**Parsing:** ArduinoJson 7 with a deserialization filter (keep only the fields above), buffer in
PSRAM. Names are assumed ASCII (the GM page is served as ISO-8859-1).

## 4. Review: what each GM-screen item becomes

Legend: **Keep** = same content, **Change** = reshaped for a 410×502 screen, **Add** = new,
**Drop** = stays on the Pi screen/phones, **Later** = wanted, not in v1.

| GM-screen item | Decision | Why |
|---|---|---|
| Robot table, Off view (connect dot, robot chip, F/E/C with flag-progress shading, status) | **Keep** → Home | The core glance. Six 56-px rows fit |
| Game message `titlemsg` | **Keep** → Home, big | Tells the GM what the game is waiting for |
| Tap message → Turn History | **Drop** | Dense table; stays on the Pi screen |
| Player messages | **Change** → badge in the header (any screen) that opens a messages panel (M2; Home has no room for a strip) | They block the game until confirmed, so they must be visible from any screen |
| Direction buttons (arrow, Set/Clear Direction) | **Drop** | Decided 2026-12-10: the GM does this once per game, after the game has begun, from the Pi screen |
| Display > Robots (R/C, arrow, battery) | **Keep** → Robots screen | Same `/api/robot/info` call; add colour thresholds (≥50 % green, ≥20 % yellow, else red, as today) |
| Robots menu: Connect all / Disconnect all | **Keep** → Robots screen | Hold-to-confirm for Disconnect |
| Per-robot connect toggle | **Keep** → robot sheet (and the dot on Home shows state) | |
| Swap a robot's AIM base | **Drop** | Rare setup task, needs the base list; Pi screen |
| Robots > Align / per-robot Align (robot moves) | **Later** → robot sheet, hold-to-confirm | Moves a physical robot; deserves a deliberate gesture |
| Display > Shut Down: Sit Out toggle | **Keep** → robot sheet | Command 7 |
| Shut Down: Computer Player level | **Keep** → robot sheet | `/api/robot/computer/{id}/{level}` |
| Display > Show My Deck (deck, discard, last hand images) | **Drop** | Needs a card-art conversion and six calls to `/api/cards/{id}`; low value mid-game. Possible later as a Spam-count column (§8) |
| Display > Game Control: Start (game picker), Next State, End Game | **Keep** → Game screen | |
| Game Control: seat-facing arrows | **Drop** | Table-setup task done once, rotates a seat; Pi screen |
| ☰ Shut Down Pi | **Drop** | The server already refuses it from any non-local address |
| Display > Flag Positions (name + flag list) | **Change**: show **always, read-only** | Today it is hidden while a game runs only because Randomize is on the same panel. Without Randomize, the list is harmless and useful in play |
| Flag Positions: Randomize (writes the saved board via the Config host :5001) | **Drop** | Permanent change to saved data; Pi screen |
| Display > Results (ranking, flags, deaths, spam, hits, push/ed, behind, last, finishes) | **Keep** → Results screen, summary + detail | Ranking on the summary; the rest below the fold |
| Display > Robot Selection: who is picking, bodies | **Keep as view** → Setup screen | |
| Robot Selection: Fill with Computers (count + level) | **Keep** → Setup screen | The one Setup action a GM needs at the table |
| Robot Selection: GM picks a body and start on a player's behalf | **Later** | Two-step pick, players do it on phones |
| ☰ Timing (ack / poll / move averages, server gap, Reset) | **Change** → Diagnostics detail | |
| ☰ Align on/off (phase correction), Program Screen enable/disable | **Keep** → Diagnostics toggles | `/api/settings/phase-correction`, `/api/settings/robot-screen` |
| ☰ Board (opens board-viewer), Reload Page | **Drop** | Browser-only |
| ☰ QR Codes (Wi-Fi + player page) | **Later** | LVGL can draw QR codes; needs the Wi-Fi password on screen, see §10 |
| **Add:** who the game is waiting on | **Add** → Game detail | e.g. "waiting on: Zip, Bob" from `StatusID` |
| **Add:** link health (server reachable, data age) | **Add** → header + Diagnostics | A GM must know when the numbers are stale |
| **Add:** low-battery / disconnected robot alerts | **Add** → header badge | Same data, no extra calls |
| **Add:** device battery and charging | **Add** → Diagnostics | AXP2101 |

## 5. Navigation

Portrait 410×502, black background (AMOLED: saves power, and the only way to limit burn-in from a static header).

```
┌──────────────────────────────┐
│ Robots · S4 Program   ● ! 2  │  ← header, ~36 px: screen name · game state · link dot · attention badge
├──────────────────────────────┤
│                              │
│   summary (level 0)          │  ← fits on one screen, no scrolling
│                              │
│                              │
└──────────────────────────────┘
```

Gestures, described by **finger movement** because "scroll" is ambiguous. **The axes were swapped
2026-12-11** (the first version had screens on left/right and detail on up/down): screens are now
rows of the tileview, so they change with up/down drags, and the detail is the column beside the
summary.

| Finger | Does |
|---|---|
| Drag **up** | Next screen. No wrap-around: on the last screen it does nothing (a wrap gesture was tried 2026-12-11 and removed because it did not move smoothly) |
| Drag **down** | Previous screen. On the first screen (Standings) it does nothing |
| Swipe **left** | From the summary, open that screen's **detail** (level 1). Standings and Board have none |
| Swipe **right** | From the detail, back to the summary. On a summary it does nothing |
| Drag up / down inside a detail | Scrolls the detail text (a detail tile only allows going back, so it never changes screen) |
| Tap the header | Go to **Home**. This is the only way Home is reached by touch (decided 2026-12-10) |

**Tile layout (restructured 2026-12-11, supersedes the page list below where they differ).** Rows
(drag up/down): **Standings · Home · [Messages] · Game · Board · Diagnostics**. **Messages** (added
2026-12-11, replaces the old Player messages panel) is between Home and Game and exists only while a
player message waits: one button per message ("Name: text"), tap to confirm; the header badge (`!n`)
leads to it; when the last one is confirmed the device returns to Home. The rows after it move up when
it is absent (`layoutRows()`), so it is not in the swipe order then. Columns (swipe left/right), every
row's main tile being column 1:
- **Home** row: Connections (swipe right from Home: connection light, CPU box, name on the right; tap
  a row for the robot sheet) · **Home** · Robots (name, location, battery; no light) · Robot details
  (seat, priority, energy, cards, operator, message, connection, host name; one block per robot).
- **Game** row: **Game** (text only: state and description, turn/phase, "n of m ready" and who is
  waited on) · Game controls (Seat picking button / Next State / End Game, or the game picker and
  Start) · Connect (Connect all, Disconnect all) · Seat picking (only offered in state 1).
- **Diagnostics** row: Diagnostics · Timing. Standings and Board have nothing to their right.
- The robot name is the same 170 x 68, 28 pt chip on Home, Connections, Robots and Standings; "CPU" is
  never part of it. A blue "CPU" box (grey and empty for humans) sits before the name on Connections
  and Standings. During state 1 Standings is not offered. Header names follow the tile (`tileName()`).

Carousel order (earlier wording): **Standings · Home · Robots · Game · Board · Diagnostics** (changed 2026-12-11;
**Board** is a permanent page, one level: board name and a "Flag N, Row r Col c" line per flag, from
`GET /api/board/current` once each time the page opens (no refresh while it stays open; retried every
3 s only if that fetch fails), read-only, no Randomize). The board starts on **Home** (the second page) and a header tap returns to it; there is
no wrap-around from the last page to the first. The header shows only the page name and the
turn/phase (`Turn 9 Phase 3`, cut from `titlemsg`; blank when no game runs); the game state
("State 8: Run") and its description sit on the Game page above Next State, and the server's title
note ("- waiting for computer players") is added under the description. Pages carry no heading of
their own. **Standings** (added 2026-12-10): place, robot and flags touched, one level, no
detail. It polls `GET /api/results` every 3 s while shown and uses the server's own ordering (most
flags, then who touched their last flag first, then seat), so it matches the GM Results view. Content stays at least 28 px in from the sides and bottom because the glass has large
rounded corners (text near a corner was clipped on the first run). Contextual screens appear
only when they apply, so the carousel never has more than six:

- state 1 → **Setup** (and the carousel jumps to it once on entry, as the GM page does),
- no game running → **Results** (jumps once when a game stops; only if one was played) and **Board**.
  *(Built 2026-12-11: when a running game stops, the device scrolls to **Standings**, wakes the screen
  and fetches the final ranking. It does not jump on the first data after boot.)*

Implementation fit: LVGL 9 `lv_tileview` gives the horizontal carousel with a scrollable column
per screen. Vertical scrolling is the tileview's own; the header tap is a plain click handler that
sets the active tile to Home. No custom gesture handler is needed.

## 6. Screens

### Home
- **Summary (changed 2026-12-11):** no heading line (turn/phase is in the header) and no connection
  light (that stays on Robots). Up to six robot rows that **share the screen height equally** (LVGL flex
  grow; fewer robots means taller rows). Each row: robot chip (`RobotColor`/`RobotColorFG`, "(CPU)"
  when `Computer > 0`) taking all the width the other two leave, then "F: N" (the F of F/E/C, i.e.
  `CurrentFlag`) over a progress bar (`CurrentFlag / totalflags`), then the status chip
  (`StatusToShow` on `StatusColor`). Text is **28 pt for all three** (the largest that fits: two
  wrapped lines of 28 pt fill the 68 px chips, 30 pt would overflow). The list runs nearly edge to
  edge on this page only (6 px margins; the glass may clip the corners of the first and last rows,
  which was accepted 2026-12-11). Widths: name chip 170 px, flag column 68 px, status chip 148 px (the
  widest single status word, "Respawn", is 132 px at 28 pt). The name ("Spinbot (CPU)") and the status ("Locked In", "Shut Down") wrap to two
  lines rather than being cut with "...".
- **Messages:** changed in M2: six robot rows fill the screen, so there is no room for a strip. A red
  `!n` badge in the header (any screen) opens a **Player messages** panel with one button per pending
  `PlayerMsg`: tap → confirm (`/api/player/3/{id}/0/0`). The panel closes itself when none are left. No
  direction rows: setting directions stays on the Pi screen (§4).
- **Detail:** per robot, seat/operator, priority, energy, card count, board position, hostname.
- **Rebuild only on change:** the GM page only rebuilds message buttons when the set of messages
  changes, because replacing a button between press and release loses the tap. Do the same on the device (diff before invalidating a row).

### Game
- **Summary:** state name (table of 0–16 and 25 from CLAUDE.md, kept in firmware), **Next State**
  (arm, then tap again within 2 s), **End Game** (press and hold ~1 s). With no game running: game
  picker (`/api/gamedata`) and **Start** (hold).
- **Detail:** "waiting on:" list. Ready count and names derived from `StatusID` (4 = ReadyToRun, per
  `tPlayerStatus`); verify in M2 how computers and shut-down robots (status 9) should count.
- Hidden on this screen (as on the GM page): Next State during state 1.

### Robots
- **Summary:** per robot: connect dot, chip, `R# C#` + facing arrow (`Direction1.png` rotated by
  `DIRECTION_DEGREES` today; draw a plain arrow), battery %. Header buttons **Connect all** / **Disconnect all** (hold).
- **Tap a row → robot sheet:** Connect/Disconnect, **Sit Out** (game running only), **Computer Player**
  None→Expert, later **Align** (hold). Close with the Close button.
- **Detail:** `ConnectStatusDesc`, hostname per robot.

### Setup (state 1 only)
- **Built 2026-12-11 first as a panel, changed the same day to the Game screen's detail tile**
  ("Seat picking", swipe left from Game). In state 1 that tile shows the setup content instead of the
  state's description; in other states it shows the description / who is being waited on. The device
  scrolls to it by itself on entering state 1, and the Game page's **Setup** button (shown in place of
  Next State during state 1) opens it too. **Standings is not offered during state 1**: Home stops
  letting you swipe up to it (the tile's direction flags are changed through LVGL's private tile struct,
  `lv_tileview_private.h`, only when the state flips). It shows "Seat N is picking", the unpicked count, the free bodies as
  chips, a Computers stepper (0 to the open positions, default all), a Level stepper (Beginner to
  Expert, default Normal) and **Fill and start (hold)**. Refuses when every robot is picked or nobody
  would be playing, as the GM page does. Not yet tried against a game in state 1.
- **Planned summary:** "Seat N is picking", number of open start positions, available bodies as coloured
  chips (view only), **Fill with Computers**: count stepper (0 to open positions), level stepper
  (Beginner–Expert, default Normal), **Start** (hold). Same call as the GM page
  (`/api/state/fillcomputers/{level}?count=N`); no-one-playing check as in `fillComputers()`.

### Results (no game running, a game was played)
- **Summary:** the one-line summary (turns · average turn · time range), then rank rows: place,
  chip, flags. **Detail:** deaths, spam, hits, pushes given/received, average time behind, last-to-submit,
  and the "Finished:" line. Computers show "–" for the two timing columns, as today.

### Board (no game running or running, read-only)
- Board name and the flag table (flag, row, col; 0-based as on Turn History). **No Randomize.**

### Diagnostics
- **Summary:** Wi-Fi SSID and RSSI, server reachable, last `/api/state` age and round-trip ms, firmware
  version, device battery and charging; toggles for **Align** and **Program Screen**.
- **Detail:** robot-message timing table (Ack, Poll, Move, avg/max; slow averages red as today), server
  gap, **Reset** (hold), screen dim timeout, **Restart device**. *(Table and server gap built
  2026-12-11: `GET /api/timing` every 5 s while this detail is open; Ack and Poll averages over 100 ms
  are red. Not built: Reset, since `/api/timing/reset` is a POST and the device only sends GETs; dim
  timeout; Restart device.)*

## 7. Firmware architecture

- **Stack:** Arduino core (esp32 3.3.x as Waveshare's examples), Arduino_GFX, **LVGL 9.3.0**,
  ArduinoJson 7, `HTTPClient`. Take the display/touch/PMIC bring-up straight from Waveshare's example for
  this board; do not hand-write the QSPI driver.
- **Two tasks.** A network task (core 0) polls and runs queued actions; the UI task (core 1) runs
  LVGL. They share a parsed-state snapshot behind a mutex. This avoids the player station's known problem,
  where a blocked HTTP poll (~2.5 s when the server is down) stopped touch reading.
- **Actions** go through a queue to the network task. All are plain `GET`s on the existing endpoints. After a tap, update the screen
  optimistically and reconcile on the next poll (as the GM page does for Sit Out and direction taps).
- **Link lost:** after N failed polls, grey the data, show the age ("stale 12 s"), disable every
  action, and keep retrying with backoff. Recovery needs no reboot.
- **Power:** *(dimming built 2026-12-11: brightness 160 to 25 after 60 s without a touch, back on a
  touch, a new player message or state 1 starting; it never turns the screen off. Low battery: built
  2026-12-11 as a 6 s toast (with a screen wake) once at 20 % and once at 10 %, not charging; re-armed
  by charging or recovering above 25 %; the percentage is on Diagnostics, not in the header, which
  has no room. Not built: PWR-button wake.)* The unit is used in its watch case with its battery (decided
  2026-12-10), so battery life matters: dim after ~60 s without touch (never fully off during a running game); wake on touch, PWR
  press, or a new attention item. USB-C charges it (the board charges through the AXP2101; charge
  current and battery size are not stated by Waveshare, so measure runtime in M4). Show battery % in the
  header when it is low.
- **Config:** `config.h` (git-ignored) with SSID, password, server **IP** and port, as the player station does:
  `.local` names usually don't resolve on the ESP32 and the network plan is still open
  (NETWORK_SETUP.md), so the address will change with the router. No hostname is hardcoded in anything checked in.
- **Layout of the new directory:**
  ```
  esp32-gm-station/
    esp32-gm-station.ino      setup/loop, task start
    config.example.h          copied to config.h (git-ignored)
    net.cpp/.h                poll task, action queue, ArduinoJson filter
    model.h                   parsed snapshot structs
    ui_*.cpp                  one file per screen + header + gestures
    README.md                 libraries, versions, flashing, first run
  ```

## 8. Possible additive server changes (none needed for v1)

- ~~`turn` in the payload~~ is not needed: `titlemsg` already reads "Turn N Phase P" plus any note
  (`DataService.GetAllDataFromPlayers`), and Home shows it.
- A `/api/cards/summary` (cards and Spam per robot in one call), if Show My Deck is wanted as a
  column instead of six calls.
- A `rev` counter or ETag on `/api/state` so the device skips parsing an unchanged payload.

## 9. Open questions

Settled 2026-12-10: (1) gesture reading in §5 is right (drag up = detail, drag down = scroll back),
and Home is reached only by tapping the header;
(2) the device complements the Pi screen; (3) directions stay on the Pi screen, since the GM sets
them once per game after it has begun; (4) the unit uses its watch case and battery, so no case is designed here;
(5) poll first, push later if needed (§3a).

Nothing else is open. Questions will come from M0 (the measurements in §10).

## 10. Risks

- **Unmeasured:** `/api/state` cost on the Pi 4 under play, LVGL 9 frame rate on this QSPI panel,
  and the physical size and touch-target comfort at 2.06".
- **No authentication.** Every action is an unauthenticated `GET`, as for the phones. The GM code is
  client-side only, so the device needs none, but anyone on the game LAN can drive the same endpoints.
  Keep the game LAN private.
- **Accidental touches** on a handheld: hence arm-then-tap for Next State and hold for anything
  destructive or that moves a robot.
- **AMOLED burn-in** from a static header: dim, black background, small static elements.
- **Credential hygiene.** The game Wi-Fi password is already in plain text in a comment in
  [gmindex.html](../MRR/wwwroot/gmindex.html) (the QR-code block). It is a closed game LAN, but if this
  repo is ever shared, move it out. The new `config.h` stays git-ignored; do not commit it.
- **Library drift.** Waveshare pins specific library versions and warns against others; pin them
  and record them in the README.

## 11. Milestones

| # | Goal | Verified by |
|---|---|---|
| M0 | *(firmware for it exists, bench run pending)* Bench bring-up: build Waveshare's example, display and touch work, joins the game Wi-Fi; fetch and parse `/api/state` into PSRAM | Serial log of a real payload; time `/api/state` on the Pi during a game; confirm 2.4 GHz SSID; measure the board |
| M1 | *(written and compiled 2026-12-10, not run)* Read-only: header, tileview carousel, Home, Robots, Diagnostics, link-lost handling | Side-by-side with the GM page through a simulated game (Use Robots off); pull Wi-Fi and see it recover |
| M2 | *(written 2026-12-10, not run)* Actions: player-message panel, Next State, End Game, Start, robot sheet (connect, Sit Out, Computer level) | Each action produces the same state change as the GM page; no double-fire on a double tap |
| M3 | Contextual screens: Setup (with Fill with Computers), Results, Board; auto-jump on state change | Run a full game start to finish and End Game |
| M4 | Dim/wake, alerts, device battery, Diagnostics toggles and timing table | A long session; check dimming and wake on an attention item |
| M5 | Later list: QR join screen, Align in the robot sheet, GM-picks-on-behalf; case/stand | |

**Done when:** one GM can run a whole game (start, programming, run, End Game, results) from the
device alone, with the Pi screen used only for the "Drop" items in §4.
