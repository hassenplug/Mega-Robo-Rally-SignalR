# Mega Robo Rally — Project Status & Operations Handbook

**Last updated:** 2026-11-30 (hardware references only: Pi 4 + phones; §5.2 2026-10-07; other sections last reviewed 2026-10-01)
**Target host:** `mrobopi` — **Raspberry Pi 4** with a Hosyond 5" 800×480 DSI touch screen (installed 2026-10-16; §1.2 and §1.9), Debian 13 (trixie), aarch64. **Players use phones** (no ESP32 stations). The earlier GeeekPi 3.5" screen build is §1.8. The project began on a Raspberry Pi 5 (kernel 6.18.34); that build is no longer the target, and figures in this document that were measured on it are marked as such.

This is the practical document: how to rebuild the machine, how to run the parts, how to
run a game, what is broken, and what is left. For *why* the code is shaped the way it is,
see [API_DECOMPOSITION_DESIGN.md](documents/API_DECOMPOSITION_DESIGN.md); for supervision detail see
[install/PROCESS_MANAGER.md](install/PROCESS_MANAGER.md); for the game network (router
setup, robot/Pi IP stability) see [install/NETWORK_SETUP.md](install/NETWORK_SETUP.md).

> **Read this first.** The architecture was substantially rebuilt on 2026-08-22 — four
> projects, two processes, and changes to the turn planner, card handling and robot
> dispatch. Turns have since been played against it and several movement/direction bugs
> were found and fixed (see §4.1) — but Spam resolution specifically has not been confirmed
> exercised, so watch it closely on the next played turn. See §4 for what's still open.

---

## 1. Building a new copy (SD card from scratch)

### 1.1 Base OS

Raspberry Pi OS (Debian 13 trixie), 64-bit, on a Pi 4. Set the hostname to `mrobopi` — the
default connection string and the docs assume it. Create the user `mrr`.

1. Write the image to the SD card (Raspberry Pi Imager). In its settings, set the hostname
   `mrobopi`, the user `mrr` and its password, **enable SSH**, and configure the network
   (Wi-Fi name/password, or plug in Ethernet).
2. Boot the Pi and `ssh mrr@mrobopi`.
3. Update the OS and get the code:

```bash
sudo apt-get update -y && sudo apt-get upgrade -y
sudo apt install -y git
cd ~ && git clone https://github.com/hassenplug/Mega-Robo-Rally-SignalR.git
```

Optional: `sudo raspi-config` → System Options → Boot / Auto Login → *Console Autologin*,
if the Pi should come up logged in at the command line.

> **Shortcut:** `install/git.sh` now does §1.1 (from `apt` onward) through §1.6 for you — packages, .NET 9, MariaDB user and schema, and the services. Run it as `mrr` (not with sudo) from the clone: `./install/git.sh`. Other options: `--remote-db`, `--reset-db` (wipes the database), `--no-start`; see `--help`. It sets up the GM kiosk screen for the Pi 4 + Hosyond 5" build by default (`--dsi-screen`, §1.9); add `--no-screen` for a Pi with no screen, or `--tft-screen` for the old GeeekPi 3.5" build (§1.8). It is safe to re-run. It has **not** been run on a blank Pi yet, so watch its first run. The manual sections below remain the reference for what it does.

### 1.2 Hardware interfaces

The game host needs no special Pi hardware interface: no SPI, no Sense HAT. (Sense HAT support
was dropped 2026-10-07 and its SPI setup, `mrr-spi.service` and the `MRR_REQUIRE_SPI` start
gate were removed from the install scripts.)

The current build is a **Pi 4 + Hosyond 5" screen** (800×480
MIPI DSI, ribbon to the DISPLAY port — installed 2026-10-16, see §1.9). (The project started on a
Pi 5, which is no longer used.) Before the Hosyond screen the Pi 4 used
a GeeekPi 3.5" 480×320 SPI TFT on the GPIO header (§1.8, `./install/git.sh --tft-screen`). The Pi screen is the GM's status screen (`gmindex.html`).

The `mrr` user needs these groups:

```bash
sudo usermod -aG gpio,i2c,dialout,sudo,adm mrr
```

### 1.3 .NET

.NET SDK 9 at `/home/mrr/.dotnet` (currently 9.0.317). It is a user-local install, so
system services must use the absolute path `/home/mrr/.dotnet/dotnet` — a systemd unit
does not read `.bashrc`.

To install it (the project targets `net9.0`, so ask for channel 9.0 explicitly — the old `git.sh`
used `--channel STS`, which moves on to whatever is newest):

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh | bash /dev/stdin --channel 9.0
echo 'export DOTNET_ROOT=$HOME/.dotnet' >> ~/.bashrc
echo 'export PATH=$PATH:$HOME/.dotnet' >> ~/.bashrc
source ~/.bashrc

~/.dotnet/dotnet --version      # expect 9.0.x
```

### 1.4 Database

MariaDB 11.8 (`mariadb.service`), running locally on the Pi.

> **The database is local.** Older notes say `server=mrobopi3`; that machine is gone.
> `appsettings.json` (both hosts) uses `server=127.0.0.1`. Do not switch it back to `mrobopi`:
> Debian's `/etc/hosts` maps the Pi's own hostname to `127.0.1.1`, which MariaDB's default
> `bind-address = 127.0.0.1` does not listen on, so the game cannot reach its database
> (found on the Pi 4 build 2026-10-01).

```bash
sudo apt-get install -y mariadb-server
sudo systemctl enable --now mariadb

# user + schema
sudo mysql < install/userMRR.sql          # creates mrr@localhost, grants on rally.*
mysql -u mrr -p rally < install/MRRDatabase.sql   # 37 tables + seed data
mysql -u mrr -p rally < install/rallyBoards.sql   # the board library (89 playable boards) - NOT done by git.sh; run it yourself if you want the library
```

`userMRR.sql` sets the `mrr` password to the one in `MRR/appsettings.json`
(`ConnectionStrings:Rally`). If you change one, change the other. `MRRDatabase.sql` creates
the `rally` database itself (`git.sh` loads it with `sudo mysql <` as root).

**Remote database access (optional).** To connect to the Pi's database from another machine
(Workbench, or a game host running elsewhere), MariaDB must stop listening only on loopback
(`git.sh --remote-db` does this). The game on the Pi itself does not need it:

```bash
sudo nano /etc/mysql/mariadb.conf.d/50-server.cnf
#   comment out:  bind-address = 127.0.0.1
sudo systemctl restart mariadb
```

This exposes the database to the whole network and the password is a known default, so only
do it on the isolated game LAN (see [install/NETWORK_SETUP.md](install/NETWORK_SETUP.md)). A
game host on another machine also needs its own `appsettings.json` pointed at the Pi.

**Do not run `install/gameconfig.sql` on a fresh install.** It is not a provisioning
script — it starts a specific test game and will overwrite `CurrentGameData`.

The schema is **tables only**: no stored procedures, functions, triggers or views. All that
logic lives in C#. Do not add database-side logic.

### 1.5 Build

```bash
cd ~/Mega-Robo-Rally-SignalR
~/.dotnet/dotnet build Mega-Robo-Rally-SignalR.sln
```

Expect **0 errors, 0 warnings**. A build takes roughly 40s–2min on the Pi.

### 1.6 Install as services (optional but recommended)

```bash
cd install/service
sudo ./install.sh          # units, scripts, /etc/default/mrr, sudoers, deploy, enable
```

Installs `mrr-server.service` (game, :5000), `mrr-config.service` (authoring, :5001), and the
health/recover watchdog timers. See §2.2.

### 1.7 Lines from the old `install/git.sh` that were dropped

| `git.sh` line | Status |
|---|---|
| `dotnet add package MySqlConnector / System.Device.Gpio / Iot.Device.Bindings / Microsoft.AspNetCore.SignalR` | Not needed. Packages are declared in the `.csproj` files and restored by `dotnet build`. Running `dotnet add package` in the wrong folder edits the wrong project. The `MySqlConnector` line pins 2.2.7; the project uses 2.4.0. |
| `cp … startup.sh` / `update-rc.d` (commented out) | Replaced by the systemd units in §1.6. |
| "Enable remote commands (reboot) ?? not working" | Unresolved in the original notes; not covered here. |
| `git clone …/VEX-Robotics/AIM_Websocket_Library.git` ("move this line into the sh file") | Optional reference only. I found no code in this repo that depends on a local copy; robot commands go through `AIMRobot` over WebSocket. The library is the source of truth for the wire format. |

### 1.8 Pi 4 with the GeeekPi 3.5" touch screen (earlier build, replaced by §1.9)

Hardware: Raspberry Pi 4 Model B, GeeekPi 3.5" 480×320 TFT touch screen with case, fan and
heatsinks. The panel plugs onto the 40-pin GPIO header and is driven over **SPI0**, not HDMI.
No GeeekPi driver script is needed: the kernel's own `piscreen` overlay (ILI9486 display +
ADS7846/XPT2046-compatible touch) drives it on Debian 13 (trixie).

**Shortcut:** `./install/git.sh --tft-screen` does steps 2–4 below. Install from the Raspberry
Pi OS **desktop** image (not Lite) — the kiosk needs Chromium and a desktop session.

1. Assemble the case, fan and heatsinks; seat the screen on the GPIO header with the Pi
   powered off.
2. Do §1.1 as normal. If the screen stays blank, `ssh` in —
   the game does not need the screen to run.
3. Add the display overlay to the end of `/boot/firmware/config.txt` (keep a backup):

```bash
sudo cp /boot/firmware/config.txt /boot/firmware/config.txt.bak
echo 'dtoverlay=piscreen,drm,speed=16000000,rotate=0' | sudo tee -a /boot/firmware/config.txt
```

   `rotate=0` is landscape on this panel (`rotate=90` came out portrait). If the screen stays
   white or blank, remove the line, reboot, and check the panel's controller chip.
4. Set the screen to open the GM status page at boot. Copy the kiosk files from the repo and
   turn on desktop auto-login:

```bash
install -D -m 0755 install/kiosk/mrr-kiosk.sh      ~/.local/bin/mrr-kiosk.sh
install -D -m 0644 install/kiosk/mrr-kiosk.desktop ~/.config/autostart/mrr-kiosk.desktop
sudo raspi-config nonint do_boot_behaviour B4      # desktop, logged in as mrr
```

   `mrr-kiosk.sh` waits up to 4 minutes for the game host, then runs Chromium in kiosk mode on
   `http://127.0.0.1:5000/gmindex.html`. To leave kiosk mode: Alt+F4 on a keyboard, or
   `pkill chromium` over `ssh`.
5. Reboot, then check:

```bash
ls /sys/class/drm/                                 # the panel shows up as an extra DRM card
dmesg | grep -i -E "ili9|ads7846|spi"
mrrctl status
```

**What the screen shows: `gmindex.html`**, the GM status page (the old link-list GM page was
renamed `gmbuttons.html`). It uses the same `js/loadrobots.js` as `index.html`, but:

- It always logs in as GM (sets the `mrr_seat` cookie to the GM code) and starts in GM view.
  Anything else opened in the Pi's own browser is therefore logged in as GM too.
- Each robot row is: a narrow, text-free **connect button** colored with
  the robot's `ConnectStatusColor` (tap to connect/disconnect), the robot name in its colors,
  F/E/C, and the robot's status (`StatusToShow` / `StatusColor`).
- The **☰ header above the connect buttons** opens the GM menu (Next State, End Game, Clear
  Cookies, Program Screen, All Connections > Connect / Disconnect). Five taps within 10 seconds still opens `logout.html`.
- The pane to the right of the table is picked by the **Display** menu (table in
  [GM_STATION_DESIGN.md §2](documents/GM_STATION_DESIGN.md)). In **Off** it shows a button for
  **every robot with a pending `PlayerMsg`** (tapping one confirms it for that robot,
  `/api/player/3/{RobotID}`) and a direction row per robot whose direction isn't locked; since
  2026-12-30 those show only there, and **Show My Deck** shows the picked robot's own message and
  direction buttons above its deck. While no game is running (gamestate 25) Game Control shows
  the start-game picker.
- **Layout (2026-10-16):** built around the 800×480 DSI screen (§1.9) as one fixed page with no
  page scroll: a top bar (☰ menu, game message, F/E/C ↔ Battery toggle), the robot table on the
  left (490 px, 66 px rows), and the buttons on the right. The right pane holds the PlayerMsg
  buttons, the start-game picker and a direction row for each robot whose direction isn't locked
  yet. Buttons are sized for finger taps. Not yet viewed on the real screen.

Players still use `http://mrobopi:5000/` on their phones; the GM can open `gmindex.html` from
any browser too.

**Differences from the original Pi 5 build:** the Pi 4 is slower (expect `dotnet build` to take
longer than the 40 s–2 min quoted in §1.5, which came from the Pi 5), and it is a different board,
so its kernel and `/boot/firmware/config.txt` contents differ from the Pi 5's (kernel 6.18.34).

### 1.9 Pi 4 with a Hosyond 5" DSI touch screen (current; installed 2026-10-16)

Replaces §1.8. Hardware: Raspberry Pi 4 + Hosyond 5" IPS capacitive touch screen
(800×480, MIPI DSI, listed as "driver-free", compatible with Pi 3/4/5;
[Amazon B0CXTFN8K9](https://www.amazon.com/dp/B0CXTFN8K9)). A 7" version of the same panel
exists ([B0D3QB7X4Z](https://www.amazon.com/dp/B0D3QB7X4Z)). **Working: confirmed 2026-10-21 that the kiosk opens `gmindex.html` on this screen** (kiosk
files installed by hand with the step 4 commands; no `piscreen` overlay in `config.txt`). The
listing's spec section was still not read — power draw, included cables and any `config.txt`
line the seller requires are unconfirmed, so check the seller's page or manual on a new build.

The screen plugs into the Pi 4's **DISPLAY** (DSI) port by ribbon cable, not the GPIO header, so
there is no SPI overlay and the kiosk files from §1.8 are used unchanged.

1. Do §1.1 as normal, on the Raspberry Pi OS **desktop** image (not Lite).
2. Power off, connect the ribbon to the DISPLAY port (not CAMERA), and connect the panel's
   power as its manual says (often a jumper to the Pi's 5 V/GND pins or a USB lead).
3. Boot. The panel should come up with no config. If it stays blank, check the seller's docs
   for a `dtoverlay` line. If the picture is rotated, fix it in Screen Configuration.
4. **Do not add `dtoverlay=piscreen,...` and do not run `git.sh --tft-screen`** — that flag
   adds the §1.8 SPI overlay, which is for a different panel and may conflict with DSI.
   Install only the kiosk files and auto-login:

```bash
install -D -m 0755 install/kiosk/mrr-kiosk.sh      ~/.local/bin/mrr-kiosk.sh
install -D -m 0644 install/kiosk/mrr-kiosk.desktop ~/.config/autostart/mrr-kiosk.desktop
sudo raspi-config nonint do_boot_behaviour B4      # desktop, logged in as mrr
```

5. Reboot. Chromium opens `gmindex.html` full-screen once the game server answers (see §1.8
   for what the page shows and how to leave kiosk mode).
6. Check touch targets: the same 800×480 pixels on a 5" panel are physically small. If the
   connect buttons or GM menu are hard to hit, the page needs a larger layout in `wwwroot/`.

**Shortcut:** `./install/git.sh` (`--dsi-screen` is its default) does step 4 (kiosk files + desktop auto-login) and warns if an old `piscreen` overlay is still in `config.txt`. It has not been run on this Pi.

---

## 2. Running each part

Four projects, two processes:

| Project | What it is | Runs as |
|---|---|---|
| `MRR.Contracts` | Models and DTOs. No dependencies at all. | library |
| `MRR.Rules` | The turn planner. References Contracts *only* — it cannot reach a database, enforced by the build. | library |
| `MRR` | Game host — state machine, executor, robot sockets, SignalR, GM panel, admin. | `mrr-server.service` **:5000** |
| `MRR.Config` | Board and GameData authoring. | `mrr-config.service` **:5001** |

### 2.1 Development (by hand)

```bash
# game host
~/.dotnet/dotnet run --project MRR/MRR.csproj

# authoring host (independent; safe to run or not run)
~/.dotnet/dotnet run --project MRR.Config/MRR.Config.csproj
```

Stop the services first — both want the same ports. To stop a hand-started host safely:

```bash
kill $(ss -ltnp | grep ':5000' | sed -E 's/.*pid=([0-9]+).*/\1/')
```

> Do **not** use `pkill -f MRR...` — the pattern matches the shell running it and kills your
> own session. That happened during development and corrupted the git object database.

### 2.2 Production (`mrrctl`)

```bash
mrrctl status              # state, freezer, pid, memory, live health probe
mrrctl start | stop | restart      # the GAME host by default
mrrctl restart config      # just the board editor
mrrctl restart all         # both
mrrctl logs -f             # journal for all mrr-* units
mrrctl deploy [game|config|all]    # publish Release, keep previous, restart
mrrctl rollback [game|config]
```

A bare verb means the **game host**, not both — restarting the editor because you restarted
the game is harmless; the reverse loses a turn.

**`mrrctl pause` freezes the process. Do not use it mid-turn** — already-sent robot commands
keep running while the dispatch loop is suspended, so the board drifts out of step with
what the process resumes believing. Use `POST /api/execution/abort` instead (§3.4).

### 2.3 URLs

| Address | What |
|---|---|
| `http://mrobopi:5000/` | Player programming UI (phones) |
| `http://mrobopi:5000/gmindex.html` | GM status page (also the Pi screen's kiosk page, §1.8) |
| `http://mrobopi:5000/gmbuttons.html` | Old GM link list (direct `/api/state/…` links, editors) |
| `http://mrobopi:5000/api/health` | Game host liveness |
| `http://mrobopi:5001/` | Board editor |
| `http://mrobopi:5001/api/health` | Authoring host liveness |
| `http://127.0.0.1:5000/api/admin/…` | Admin — loopback always; remote needs a key, see §6.3 |

### 2.4 Exact commands

> **As of 2026-08-22 the services are NOT installed on `mrobopi`** — `mrrctl` is not on
> PATH and no `mrr-*` units exist. Use **Mode A**. Mode B works only after
> `sudo install/service/install.sh` has been run (§1.6).

Everything below assumes:

```bash
cd ~/Mega-Robo-Rally-SignalR
```

#### Mode A — by hand (works today)

**0. Check the database is up.** Nothing else will work without it.

```bash
systemctl is-active mariadb                       # expect: active
mysql -h localhost -u mrr -prallypass rally -e "SELECT COUNT(*) FROM Boards;"
```

**1. Build.** Expect `0 Error(s)`, `0 Warning(s)`.

```bash
~/.dotnet/dotnet build Mega-Robo-Rally-SignalR.sln
```

**2. Start the game host** (phones, GM panel, robots, SignalR) — port 5000:

```bash
~/.dotnet/dotnet run --project MRR/MRR.csproj
```

Leave that terminal open. To run it in the background instead:

```bash
nohup ~/.dotnet/dotnet run --project MRR/MRR.csproj > /tmp/mrr-game.log 2>&1 &
```

**3. Start the board editor** (optional, independent) — port 5001, second terminal:

```bash
~/.dotnet/dotnet run --project MRR.Config/MRR.Config.csproj
```

```bash
nohup ~/.dotnet/dotnet run --project MRR.Config/MRR.Config.csproj > /tmp/mrr-config.log 2>&1 &
```

**4. Confirm both are answering.**

```bash
curl -s http://127.0.0.1:5000/api/health     # {"status":"ok","state":4}
curl -s http://127.0.0.1:5001/api/health     # {"status":"ok","role":"config"}
```

`state` is the current game state (§3.2). If a host does not answer within ~30s, read its
log: `tail -40 /tmp/mrr-game.log`.

**5. Stop them.** By listening port — never by name, see the warning below.

```bash
kill $(ss -ltnp | grep ':5000' | sed -E 's/.*pid=([0-9]+).*/\1/')   # game host
kill $(ss -ltnp | grep ':5001' | sed -E 's/.*pid=([0-9]+).*/\1/')   # board editor
```

> **Never `pkill -f MRR` or `pkill -f dotnet`.** The pattern matches the shell you type it
> in, so it kills your own session. During development that happened mid-`git commit` and
> corrupted the git object database. Always kill by port, as above.

#### Mode B — as services (after install.sh)

```bash
mrrctl status                 # game host: state, pid, memory, live health probe
mrrctl status config          # board editor

mrrctl start                  # start the GAME host
mrrctl start all              # start both hosts
mrrctl restart                # restart the GAME host only
mrrctl restart config         # restart the board editor only
mrrctl stop all               # stop both; they stay down until started

mrrctl logs -f                # follow the journal for all mrr-* units
mrrctl logs 200               # last 200 lines

mrrctl deploy all             # publish Release for both, restart if running
mrrctl rollback game          # revert the game host to its previous build
```

A bare verb means the **game host**, not both.

> **Do not `mrrctl pause` during a turn.** It freezes the process while already-sent robot
> commands keep running, so the board ends up out of step with what the process believes.
> Use the abort endpoint (§3.4) instead.

#### Everyday one-liners

```bash
# what is the game doing right now?
curl -s http://127.0.0.1:5000/api/health

# in-memory state vs the database (loopback only)
curl -s http://127.0.0.1:5000/api/admin/diagnostics

# stop a turn that is going wrong
curl -s -X POST http://127.0.0.1:5000/api/execution/abort

# check a board before using it
curl -s http://127.0.0.1:5001/api/boardeditor/7/validate

# turn the robot touchscreens on / off
curl -s "http://127.0.0.1:5000/api/settings/robot-screen?enabled=true"

# back up the database
mysqldump -u mrr -prallypass rally > ~/rally-$(date +%F).sql

# back up the code (the SD card is a single point of failure)
git bundle create ~/mrr-$(date +%F).bundle --all && git fsck --full
```

#### From another machine

Replace `127.0.0.1` with `mrobopi`. Two exceptions:

- **Admin routes are loopback-only** and will return 403. Tunnel instead:
  ```bash
  ssh -L 5000:127.0.0.1:5000 mrr@mrobopi
  ```
- Phones just open `http://mrobopi:5000/` in a browser; nothing to install.

---

---

## 3. Game setup and execution

### 3.1 Before a game

1. **Robots on and on the network.** Check `RobotBases.Hostname` matches reality and that
   each name resolves from the Pi; the robots are recorded in [install/notes.txt](install/notes.txt).
2. **Pick a board.** Validate it first — 12 of the 89 playable boards fail (§4.2):
   ```
   curl http://mrobopi:5001/api/boardeditor/{boardId}/validate
   ```
3. **Assign the board to a GameData row** in the board editor.
4. **Activate the game** from the GM panel's game selection. This is the *only* supported
   way — the editor no longer activates a game as a side effect of saving.
5. **Start the game** (GM panel), which populates `Robots` from `OperatorData` and places
   robots on their start squares.

### 3.2 The turn cycle

The GM panel drives a state machine. States that matter:

| State | Meaning |
|---|---|
| 0 | Start game / init |
| 2 | Reset, shuffle, deal cards |
| 3 | Verify robot positions |
| 4 | **Wait for players to program** |
| 5 | Lock programs |
| 6 | Plan the turn (build the command list) |
| 7 | Run phase — waiting |
| 8 | Run phase — in progress |
| 9–11 | Run-phase sub-states |
| 12 | Next turn → back to 2 |
| 13–14 | Exit / reset → 0 |
| 15 | Recreate program → back to 4 |
| 16 | Reload positions → back to 3 |

A turn is: deal (2) → verify (3) → program (4) → lock (5) → **plan (6)** → **execute (7/8)**
→ next turn (12).

At state 6 the planner produces the whole turn's commands, they are written to
`CommandList`, and only then does the state advance to 7. That ordering is deliberate: the
stored command list is what lets a turn resume after a restart.

### 3.3 Players

Phones open `http://mrobopi:5000/` and see their hand and five registers. The ☰ menu picks
what the right-hand panel shows: **Program Cards** (registers + dealt hand, the default),
**Shut Down** or **Show My Deck** (card/Spam count, deck, discard pile and last hand, without
the program cards). Tapping a robot's status flips to Shut Down and back; tapping the title
(top right) flips between Program Cards and Show My Deck (2026-12-30; for the GM it toggles
the GM view instead). The panel never scrolls on its own: the player phones run the page in a
kiosk app whose pull-to-refresh reloads the page when its document is at the top, even if an
inner box is scrolled, so the deck simply lengthens the page. If robot
touchscreens are enabled (`GET /api/settings/robot-screen?enabled=true`) players can also
program from the robot's own LCD.

### 3.4 When a turn goes wrong

```bash
curl -X POST http://mrobopi:5000/api/execution/abort
```

Stops dispatch. Commands already sent cannot be recalled — the robot is physically moving.
Then choose recovery from the GM panel: **Reload Position (state 16)** to put robots back
where the turn started, or **Create Program (state 15)** to reprogram.

---

## 4. Known issues

Problems with the Pi itself (for example git errors after a power loss) are covered in
[TROUBLESHOOTING.md](TROUBLESHOOTING.md).

### 4.1 Exercised since the rework, bugs found and fixed

The planner (`MRR.Rules`), the pre-drawn Spam deck, the debounced SignalR publishing and the
robot dispatch changes were new as of 2026-08-22. Since then a game has been run through at
least 5 turns (`HistoryRobots`, GameID 1), surfacing and fixing several movement/direction
bugs (commits "Fixing movement errors", "Trying to fix the robot direction", "Fix Move
Command to move the correct direction", 2026-09-07/08). The riskiest area is still Spam
resolution: replacement cards are now drawn up front by Master rather than pulled from the
database mid-simulation, and that path has not been confirmed exercised. Watch it closely on
the next turn where someone plays a Spam card.

### 4.2 At least twelve boards are unplayable

- **6 boards have gaps in flag numbering** (board 3 is `1,4`; board 42 is `1,2,4`). A robot
  only advances when it reaches `LastFlag + 1`, so nothing bridges a gap and the board
  cannot be won. Boards: **3, 21, 42, 50, 70, 82**.
- **6 boards have duplicate player start positions** (two robots assigned the same square).
  Boards: **20, 40, 41, 59, 67, 71**.

> `SELECT COUNT(*) FROM Boards` returns **91** as of 2026-09-09 (was 90 as of 2026-08-22 —
> one board has been added since). `BoardID 0` is the editor's square-type palette template,
> not a playable board — it is what the palette reads, and it is seeded by `POST
> /api/boardeditor/template/seed`. Counts of playable boards should use `WHERE BoardID > 0`.
> The newly added board has not been checked against the two failure modes above — validate
> it (§3.1 step 2) before assuming it's clean.

All 6 gap boards are `GameType 1` (KingOfTheHill), where the numbering may be deliberate —
worth checking before "fixing" them. Validate any board before using it.

### 4.3 Every phone can see every player's hand

`index.html` pulls in `loadrobots.js`, which renders all robots and can display any
player's dealt cards. Passwords are no longer broadcast (fixed), but hands still are.
Fixing it needs per-seat SignalR groups plus phone-UI changes.

### 4.4 Winning does not end the game

`CreateCommands.AddFlag` correctly detects a win, but only posts a `"Game Winner:"`
message — `SquareAction.GameWinner` is commented out, so play continues.

### 4.5 Robot 6 has no address

`RobotBases` row 6 is a placeholder (`192.168.1.` / `AIM-??`). Harmless — the connect
attempt fails and is logged — but that seat cannot use a physical robot.

### 4.6 The database password is in a tracked file

`MRR/appsettings.json` and `MRR.Config/appsettings.json` contain `pwd=rallypass` and are
committed. Consider moving to `appsettings.Production.json` outside the repo before making
the repository public.

### 4.7 Test coverage is thin

`MRR.Tests` now exists (added 2026-09-04) with a handful of unit tests (e.g.
`CommandItemPositionTests.cs`, `RobotLocationTests.cs`) covering movement/position logic.
Most of the app is still verified by building and, ultimately, by playing — see §4.1.

---

## 5. Remaining steps

### 5.1 Architecture (see API_DECOMPOSITION_DESIGN.md §9)

| Step | Status |
|---|---|
| 0. Contracts project | **Done** |
| 1. Split `Player` into `PlayerState` + transport | **Done** |
| 2. Config host out | **Done** |
| 3. Purify Rules (`TurnRequest` → `TurnPlan`) | **Done** |
| 4. Split `DataService` | **Partial** — `SqlGateway` and `GameStateStore` extracted, concerns separated into partials. `RuleEffects` and the repositories remain |
| 5. Admin API | **Done** |
| 6. Device Gateway | **Partial** — dispatch bugs fixed; `IRobotTransport` remains |
| 7. Presentation | **Partial** — password leak, broadcast storm and `/` 404 fixed; per-seat groups remain |

The largest remaining piece is **`RuleEffects`**: `ProcessDbCommand` is ~25 cases each doing
"mutate in-memory state, then mirror to SQL", and the design wants it shared so the planner
and executor cannot disagree about rules. It sits on the executor's hot path, so it wants
tests or a very careful pass.

### 5.2 Game mechanics

`install/todo.md` is the authoritative list (the old "39 unstarted, 5 partial" count is gone —
it was never re-derived, and the file has since changed). The notable open items are pushers,
merge conveyors, Haywire cards, option cards, and ending the game on a win (§4.4). Working and
confirmed on the table: shutdown and Spam damage (2026-10-07), reboot/respawn (2026-09-23).
Trojan Horse is not part of this rules version. This is a larger body of work than what is
left of the architecture.

### 5.3 Housekeeping

- `pre-decomposition-cleanup` is now pushed and up to date with `origin` — the name stopped
  being accurate long ago; consider renaming it.
- Re-run `install/service/install.sh` on any machine that has the old layout: deploy
  directories moved from `/srv/mrr/app` to `/srv/mrr/game` and `/srv/mrr/config`.
- Decide about the invalid boards (§4.2) — now possibly 13 pending validation of the newly
  added board.

---

## 6. Things worth keeping track of

### 6.1 Where the rules for the code live

`CLAUDE.md` is loaded automatically by Claude Code and carries the standing constraints:
Renegade rules only, no database-side logic, one game-wide `TotalFlags`, never hardcode the
hostname. Keep it accurate — it is the first thing any assistant reads.

### 6.2 Key invariants that are easy to break

- **`RobotConnections` is the only place a robot socket lives.** `Player` never opens a
  `ClientWebSocket` itself — it forwards to whichever `RobotConnection` is attached to it.
  Turn planning (`MRR.Rules`) works from a connection-free `PlayerState` snapshot instead
  (`GetPlayerStatesFromDB()`); it cannot reach a socket even by accident, since the project
  has no reference that could provide one. See
  [documents/Archive/RobotConnections.md](documents/Archive/RobotConnections.md) for how programming,
  simulation, and processing mode each use the right list.
- **`TotalFlags` is per game, not per player.** It lives in `CurrentGameData` iKey 7, taken
  from the board at game start. A `Player.TotalFlags` hardcoded to 5 caused every non-5-flag
  board to score wrong.
- **The `iKey` numbers in `CurrentGameData` are schema.** `GameStateStore` switches on them.
  Do not renumber.
- **`Direction` and `SquareAction` values are persisted.** Do not renumber those either.
- **`MRR.Rules` must never gain a `PackageReference`.** Its inability to reach a database is
  the guarantee the whole four-project split exists to provide.

### 6.3 Admin API

Loopback is always allowed with no key — that is the operator at the Pi.

**Remote access is possible but off by default**, because the game host binds
`0.0.0.0:5000` so phones can reach it, which means anything allowed here is allowed from
the game WiFi — and these routes run arbitrary SQL.

To enable it, set both of these in `MRR/appsettings.json` and restart:

```json
"Admin": {
  "AllowRemote": true,
  "ApiKey": "a-long-random-string",
  "AllowedNetworks": [ "192.168.1.0/24" ]
}
```

- **`AllowRemote` alone does nothing.** Without an `ApiKey` remote access stays closed and
  the host says so loudly at startup, rather than quietly opening arbitrary SQL to the LAN.
- **`AllowedNetworks`** is optional. Empty means any address, provided the key is right.
  Listing your LAN narrows it further; CIDR, IPv4 or IPv6.

Generate a key with `openssl rand -base64 32`.

Callers send it as a header, or as a query parameter for a browser:

```bash
curl -H "X-MRR-Admin-Key: a-long-random-string" http://mrobopi:5000/api/admin/tables
curl "http://mrobopi:5000/api/admin/tables?adminKey=a-long-random-string"
```

Remote callers are tagged `(remote)` in the audit log, so "who changed this" distinguishes
the operator at the Pi from someone across the network.

> The key travels in plaintext — there is no TLS on :5000. That is acceptable on a private
> game LAN and not acceptable on an untrusted network. If you need it over something you do
> not control, leave `AllowRemote` off and tunnel instead:
>
> ```bash
> ssh -L 5000:127.0.0.1:5000 mrr@mrobopi
> ```

Every statement is audited to `admin-audit.log` beside the deployed binary, with caller,
turn, phase and rows affected. Every write reloads game state and republishes to the phones
— that is what makes hand-editing safe mid-game.

```
GET  /api/admin/tables               GET  /api/admin/sql/history
GET  /api/admin/tables/{name}?filter= GET  /api/admin/diagnostics
POST /api/admin/tables/{name}        POST /api/admin/sql
```

`/api/admin/diagnostics` reports drift between in-memory state and the database — the first
thing to check if the game behaves as though it has stale data.

### 6.4 Backups

- **Database:** `mysqldump -u mrr -p rally > rally-$(date +%F).sql`. Nothing automated.
- **Code:** the git repo corrupted once during development (a `git commit` killed
  mid-write). A verified bundle is at `~/mrr-recovery-backup/`. Recreate with:
  ```bash
  git bundle create ~/mrr-backup-$(date +%F).bundle --all
  git fsck --full        # check integrity
  ```
- **Pushing to GitHub is the real backup.** The Pi's SD card is a single point of failure.

### 6.5 Robot inventory

`RobotBases` maps `RobotBaseID` → robot. Numbering lines up end to end:
`RobotID N` → `RobotBaseID N` → `AIM-0N`. Addresses are in
[install/notes.txt](install/notes.txt); `Hostname` is the hardware identifier (and the name the
server dials), `AIMName` the label on the robot.

### 6.6 Diagnosing a bad start

| Symptom | Look at |
|---|---|
| Host will not start | `mrrctl logs \| tail -50` — the preflight line names the blocker |
| Robots do not connect | `RobotBases.Hostname` (does the name resolve from the Pi?), robots powered and on the right network |
| Odd startup crash / NRE | Check the database connection first. `SqlGateway` swallows database errors and returns empty results, so a bad connection string surfaces later as a null reference somewhere unrelated |
| Game acts on stale data | `GET /api/admin/diagnostics` for memory-vs-database drift |
| A turn hangs | A robot stopped responding; commands now time out after 10s (`CommandProcess.CommandDeadline`) and are logged. `POST /api/execution/abort` to stop the turn |

### 6.7 Running on battery (plan, not yet tried)

For the Pi 4 build with either screen (§1.8 GeeekPi 3.5" or §1.9 Hosyond 5" DSI) plus the game
router. Player phones run on their own batteries and are not counted (the ESP32 station
row below is only for the shelved ESP32 alternative). **The figures are typical-value
estimates, not measurements** — put a USB inline power meter on the real setup before buying.
The Hosyond figures are guesses from panel size; the listing's power spec was not read.

| Load | Typical | Plan for |
|---|---|---|
| Pi 4 (.NET server, MySQL, Chromium kiosk) | 5–7 W | 8 W |
| GeeekPi 3.5" screen (§1.8, replaced) | 0.5–1.5 W | 2 W |
| Hosyond 5" DSI screen (§1.9, **current**), backlight on | 1–2.5 W | 3 W |
| Hosyond 7" DSI screen (not planned), backlight on | 2–3.5 W | 4 W |
| Case fan (§1.8 case only) | ~0.5 W | 1 W |
| UTR router (replaced TL-WR802N 2026-10-25; USB-C 5 V / 2 A input, ~5 W max per retailer listings) | 1.5–3 W (estimate) | 5 W |
| Pi 4 + 3.5" screen + fan + router (old build) | **~8–11 W** | **~14 W** |
| **Pi 4 + 5" DSI screen + router (current)** | **~8–12 W** | **~14 W** |
| 6 ESP32 stations (shelved; not in use) | +6–9 W | +12 W |
| **Everything incl. the shelved ESP32 stations (either screen)** | **~14–21 W** | **~26 W** |

The six AIM robots run on their own batteries and are not counted. Lowering the 5" screen's
backlight (if the panel allows it) is the cheapest saving; the Pi itself is most of the load.

- **Pi 4 + router:** a 20,000 mAh (about 74 Wh) USB-C PD bank, about 6 h at ~10 W.
- **With ESP32 stations (shelved; not the current setup):** ~19 W for a 4 h game needs ~90 Wh, so a 26,800 mAh (99 Wh) bank, or a
  second bank for the stations (multi-port, via a powered USB hub). Banks advertise mAh at
  3.7 V; usable Wh is about 85% of mAh × 3.7 ÷ 1000. 100 Wh is the air-travel limit.
- **Pi input:** plain 5 V / 3 A on USB-C. If a C-to-C cable will not power it, use USB-A to C
  (early Pi 4 e-marker bug). A 2 A bank will brown out.
- **Router:** its own port on the bank (USB-C, 5 V / 2 A per retailer listings; the old TL-WR802N used micro-USB). Some banks switch off below ~100 mA, which
  matters only if the router is on a bank by itself.
- **No UPS HAT:** the §1.8 screen occupies the 40-pin header. Power only through USB-C, never
  the GPIO 5 V pins. The §1.9 DSI screen leaves the header free, but its own power lead may use
  the 5 V pins — that draws from the Pi's supply, so size the bank for the totals above.
- **Database safety:** MySQL can corrupt if the bank dies mid-game, and nothing warns the Pi.
  Shut down by hand first: `ssh` in and run `sudo shutdown -h now`.
- **Pass-through:** if charging while playing, use a bank that explicitly supports it; many cut
  output when the charger is plugged in, which reboots the Pi.
