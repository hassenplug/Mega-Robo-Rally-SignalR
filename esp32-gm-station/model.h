// What the GM station knows about the game: one parsed copy of GET /api/state (plus the per-robot
// location/battery from GET /api/robot/info). Filled by the network task (net.cpp), read by the UI.
// See documents/GM_STATION_DESIGN.md section 3.
#pragma once

#include <stdint.h>

constexpr int MAX_ROBOTS = 6;   // the game seats six; extra robots in the payload are ignored

// MRR.Contracts tPlayerStatus / the GM page's constants (js/loadrobots.js).
constexpr int CONNECT_STATUS_CONNECTING = 21; // Robots.ConnectStatusID: connecting (the GM page counts it as connected)
constexpr int CONNECT_STATUS_CONNECTED = 22;  // Robots.ConnectStatusID: live socket to the robot
constexpr int SHUT_DOWN_SIT_OUT = 5;          // Robots.ShutDown: set by the GM, shut down every turn until cleared
constexpr int GAMESTATE_NO_GAME = 25;         // AllDataPayload.gamestate: no game running

struct RobotView {
  int      id = 0;
  char     name[24] = {};
  uint32_t color = 0x808080, fg = 0xFFFFFF;       // RobotColor / RobotColorFG as 0xRRGGBB
  int      currentFlag = 0;
  char     fec[16] = {};                          // FlagEnergyCards, e.g. "2/3/5"
  char     status[20] = {};                       // StatusToShow
  uint32_t statusColor = 0xE0E0E0;
  int      statusId = 0;
  int      connectId = 0;
  uint32_t connectColor = 0x808080;
  char     connectDesc[24] = {};
  char     hostname[32] = {};
  char     msg[96] = {};                          // PlayerMsg ("" = none)
  char     operatorName[24] = {};
  int      seat = 0, priority = 0, energy = 0, cards = 0, computer = 0, shutDown = 0;
  int      positionValid = 0;   // facing: 0 = not chosen, 1 = chosen (can still be cleared), 2 = locked
  int      facing = 0;          // the facing itself, 1 up / 2 right / 3 down / 4 left
  // From /api/robot/info; only filled while the Robots screen is showing.
  bool     hasInfo = false;
  int      battery = 0, row = 0, col = 0, dir = 0;  // dir: 1 Up, 2 Right, 3 Down, 4 Left
};

constexpr int MAX_BODIES = 8;   // robot bodies still free to pick during seat claiming

// An unclaimed robot body (GameConfig.AvailableRobots). Only sent while the game is in state 1.
struct BodyView {
  char     name[16] = {};
  uint32_t color = 0x808080, fg = 0xFFFFFF;
};

struct Snapshot {
  bool     valid = false;           // at least one good /api/state
  uint32_t version = 0;             // bumps on every change, so the UI can skip redundant work
  char     title[96] = {};          // titlemsg, e.g. "Turn 12 Phase 3"
  int      gamestate = GAMESTATE_NO_GAME;
  int      totalFlags = 0;
  int      saveRobotId = 0;         // RobotID whose phone shows the last player's Save button; 0 = none
  int      nRobots = 0;
  RobotView robots[MAX_ROBOTS];
  // Seat claiming (gamestate 1 only; zero otherwise): GameConfig in the payload.
  int      playerToSelect = 0;      // the seat whose turn it is to pick
  int      openPositions = 0;       // start positions nobody has claimed yet
  int      nBodies = 0;
  BodyView bodies[MAX_BODIES];
};

// One line of the Standings screen, from GET /api/results (already sorted the way the GM page's
// Results view sorts: most flags touched, then who touched their last flag first, then seat).
struct StandingRow {
  int      place = 0;
  int      id = 0;
  char     name[24] = {};
  uint32_t color = 0x808080, fg = 0xFFFFFF;
  int      flags = 0;               // flags touched in all, over every lap
  int      computer = 0;
};

struct Standings {
  bool     valid = false;           // at least one good /api/results
  bool     played = false;          // false until the first turn has run
  uint32_t version = 0;             // bumps on every change
  int      totalFlags = 0;          // flags per lap
  int      n = 0;
  StandingRow rows[MAX_ROBOTS];
};

// The current board's flags, from GET /api/board/current (the Board screen; read-only).
constexpr int MAX_FLAGS = 8;
struct FlagPos { int flag = 0, row = 0, col = 0; };   // row/col are 0-based, as on Turn History
struct BoardView {
  bool     valid = false;           // at least one good /api/board/current
  uint32_t version = 0;             // bumps on every change
  char     name[32] = {};
  int      n = 0;
  FlagPos  flags[MAX_FLAGS];
};

// Robot message timing, from GET /api/timing (the Diagnostics detail). All values are milliseconds.
constexpr int MAX_TIMING_ROWS = 6;
struct TimingStat { int count = 0, avg = 0, max = 0; };
struct TimingRow  { int id = 0; TimingStat ack, poll, move; };   // ws_cmd reply, ws_status poll, a whole command
struct Timing {
  bool       valid = false;         // at least one good /api/timing
  uint32_t   version = 0;           // bumps on every change
  char       since[24] = {};        // when the server's counters started
  TimingStat gap;                   // time in the server between robot commands
  int        n = 0;
  TimingRow  rows[MAX_TIMING_ROWS];
};

struct LinkStats {
  bool     wifiUp = false;
  int      rssi = 0;
  char     ssid[33] = {};
  char     ip[16] = {};
  bool     everOk = false;          // any good /api/state since boot
  uint32_t lastOkMs = 0;            // millis() of the last good /api/state
  uint32_t rttMs = 0;               // last /api/state request + body time
  uint32_t fails = 0;               // consecutive failed polls
  uint32_t polls = 0;               // good polls since boot
};
