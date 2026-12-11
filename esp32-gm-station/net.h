// Network tasks: join the game WiFi, poll the game server, and send the GM's actions. The state
// source is deliberately behind this small interface so a SignalR push source can replace polling
// later (documents/GM_STATION_DESIGN.md section 3a) without touching the screens.
#pragma once

#include "model.h"

void netBegin();                          // start the tasks (core 0); call once from setup()
bool netGetSnapshot(Snapshot& out);       // copy of the latest state; false until the first good poll
void netGetLink(LinkStats& out);          // copy of the link statistics
void netWantRobotInfo(bool on);           // poll /api/robot/info (2 s) only while the Robots screen shows

void netWantStandings(bool on);           // poll /api/results (3 s) only while the Standings screen shows
bool netGetStandings(Standings& out);     // copy of the latest standings; false until the first good poll

void netWantBoard(bool on);               // fetch /api/board/current once each time the Board screen opens
bool netGetBoard(BoardView& out);         // copy of the latest board; false until the first good poll

void netWantTiming(bool on);              // poll /api/timing (5 s) only while the Diagnostics detail shows
bool netGetTiming(Timing& out);           // copy of the latest timing; false until the first good poll

// ---- actions -----------------------------------------------------------------------------------
// Every GM action is a plain GET on the game server (the same calls the GM page makes). They run on
// their own task, so a slow one (connecting a robot can take seconds) never stalls polling.
// path example: "/api/state/nextstate". Returns false when too many are already waiting.
bool netAction(const char* label, const char* path);

struct ActionResult {
  uint32_t seq = 0;                       // bumps when an action finishes
  bool     ok = false;                    // HTTP 2xx
  int      code = 0;                      // HTTP status, or <= 0 for a transport failure
  char     label[24] = {};
};
void netGetActionResult(ActionResult& out);

// ---- game list (for starting a game) -----------------------------------------------------------
constexpr int MAX_GAMES = 12;
struct GameEntry { int id = 0; char desc[40] = {}; };
struct GameList {
  int       n = 0;
  uint32_t  version = 0;                  // bumps when the list was fetched again
  int       current = 0;                  // GameDataID the server has loaded; 0 = unknown (older server)
  GameEntry g[MAX_GAMES];
};
void netRequestGames();                   // fetch /api/gamedata (again) in the background
void netGetGames(GameList& out);
