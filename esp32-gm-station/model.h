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
  // From /api/robot/info; only filled while the Robots screen is showing.
  bool     hasInfo = false;
  int      battery = 0, row = 0, col = 0, dir = 0;  // dir: 1 Up, 2 Right, 3 Down, 4 Left
};

struct Snapshot {
  bool     valid = false;           // at least one good /api/state
  uint32_t version = 0;             // bumps on every change, so the UI can skip redundant work
  char     title[96] = {};          // titlemsg, e.g. "Turn 12 Phase 3"
  int      gamestate = GAMESTATE_NO_GAME;
  int      totalFlags = 0;
  int      nRobots = 0;
  RobotView robots[MAX_ROBOTS];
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
