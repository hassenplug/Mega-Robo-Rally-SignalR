// GM station UI (LVGL 9.3), portrait 410 x 502.
//
//   header (40 px):  screen name | game state | message badge, link dot.  Tap the header = Home.
//   tile grid:       one column per screen; row 0 = summary, row 1 = detail.
//                    swipe left/right = next screen, drag up = detail, drag down = back.
//   panels:          Player messages (tap the red !n badge) and the robot sheet (tap a robot on
//                    the Robots screen) sit on top of the grid until closed.
//
// Version M2: Home, Game, Robots, Diagnostics, with the GM's actions. Setup, Results and Board
// come later (documents/GM_STATION_DESIGN.md section 11).
#include "ui.h"

#include <Arduino.h>
#include <lvgl.h>

#include "model.h"
#include "net.h"
#include <widgets/tileview/lv_tileview_private.h>   // tile->dir: which neighbours a tile lets you swipe to

#ifndef FW_VERSION
#define FW_VERSION "0.2.0-m2"
#endif
#include "config.h"   // SERVER_HOST / SERVER_PORT / STALE_AFTER_MS

// ---- layout ------------------------------------------------------------------------------------
static const int SCREEN_W = 410, SCREEN_H = 502;
static const int HEADER_H = 40;
static const int FOOTER_H = 40;                  // same size as the header; empty for now
static const int BODY_H   = SCREEN_H - HEADER_H - FOOTER_H;
static const int NAME_W   = 188;                 // name chip: "Hammerbot" is 176 px at 28 pt, so it must not wrap
static const int CHIP_H   = 62;                  // name/status chips on the list pages: six rows fit the body
static const uint32_t BAR_COLOR = 0x505050;      // thin lines under the header and over the footer
static const int ROW_H    = 54;                  // robot rows; six fit under the title
// The glass has large rounded corners, so content stays PAD px in from the sides (text near a corner
// was clipped before); the footer keeps the bottom corners clear.
static const int PAD      = 28;
static const int PAD_TOP  = 6;
static const int PAD_BOT  = 10;                  // the footer now covers the bottom corners
static const int INNER_W  = SCREEN_W - 2 * PAD;
static const int HDR_TP_X       = -98;           // header turn/phase: right edge, clear of the link dot
static const int HDR_TP_X_BADGE = -132;          // ... and clear of the message badge as well
static const int HOME_PAD  = 6;                  // the Home list runs nearly edge to edge
static const int HOME_W    = SCREEN_W - 2 * HOME_PAD;
static const int PANEL_PAD = 24;                 // panels (messages, robot sheet)
static const int PANEL_W   = SCREEN_W - 2 * PANEL_PAD;

// Swipe order. The board starts on, and a header tap returns to, SCR_HOME (the second page).
// SCR_MESSAGES only exists while a player message is waiting (layoutRows).
enum ScreenId { SCR_STANDINGS, SCR_HOME, SCR_MESSAGES, SCR_GAME, SCR_BOARD, SCR_DIAG, SCR_COUNT };

// Columns. Every screen's main tile is column TC_MAIN, so dragging up/down keeps the column. Home has a
// tile to its left (Connections) and tiles to its right (Robots, then the robot details); Game has its
// buttons, the Connect all page and, in state 1 only, Seat picking; Diagnostics has the timing table.
static const int TC_MAIN = 1;
static const int TC_CONN = 0, TC_ROBOTS = 2, TC_ROBOT_DETAIL = 3;     // Home row
static const int TC_BUTTONS = 2, TC_CONNECT = 3, TC_SEAT = 4;         // Game row
static const int TC_TIMING = 2;                                       // Diagnostics row

static const char* tileName(int screen, int col) {
  switch (screen) {
    case SCR_STANDINGS: return "Standings";
    case SCR_HOME:  return col == TC_CONN ? "Connections" : col == TC_ROBOTS ? "Robots" : col == TC_ROBOT_DETAIL ? "Robot details" : "Home";
    case SCR_GAME:  return col == TC_BUTTONS ? "Game controls" : col == TC_CONNECT ? "Connect" : col == TC_SEAT ? "Seat picking" : "Game";
    case SCR_MESSAGES: return "Messages";
    case SCR_BOARD: return "Board";
    default:        return col == TC_TIMING ? "Timing" : "Diagnostics";
  }
}

// Padding for a summary/detail tile: side and bottom margins clear of the rounded corners.
static void padTile(lv_obj_t* o) {
  lv_obj_set_style_pad_left(o, PAD, 0);
  lv_obj_set_style_pad_right(o, PAD, 0);
  lv_obj_set_style_pad_top(o, PAD_TOP, 0);
  lv_obj_set_style_pad_bottom(o, PAD_BOT, 0);
}

static const lv_color_t COL_BG    = lv_color_hex(0x000000);
static const lv_color_t COL_TEXT  = lv_color_hex(0xFFFFFF);
static const lv_color_t COL_DIM   = lv_color_hex(0x909090);

static const uint32_t HOLD_MS         = 800;    // hold-to-confirm time (set on the touch device in the sketch)
static const uint32_t ARM_MS          = 2500;   // Next State: second tap must come within this
static const uint32_t TOAST_MS        = 2500;
static const uint32_t TAP_HOLD_MS     = 3000;   // show a tapped toggle until the server catches up (as the GM page does)

// Statuses (MRR.Contracts tPlayerStatus) used to decide who the game is waiting on.
static const int ST_WAITING = 1, ST_READY_TO_PROGRAM = 2, ST_PROGRAMMING = 3;

// ---- widget state ------------------------------------------------------------------------------
static lv_obj_t *g_tv, *g_header, *g_hdrName, *g_hdrState, *g_hdrBadge, *g_hdrDot, *g_overlay, *g_overlayLbl;
static lv_obj_t *g_homeDetail, *g_diagInfo, *g_diagDetail;
static lv_obj_t *g_gmTitle, *g_gmState, *g_gmDesc, *g_gmTurn, *g_gmReady, *g_gmWait, *g_gmRunning, *g_gmStopped, *g_gmNote;
static lv_obj_t *g_btnNext, *g_btnNextLbl, *g_dd;
static char g_toastText[64];              // a toast is shown in the footer (updateFooter) until g_toastUntil
static lv_obj_t *g_msgList;               // the Messages tile itself: its children are the message buttons
static lv_obj_t *g_tile[SCR_COUNT][5];   // every tile by screen and column (null where there is none)
static lv_obj_t *g_sheet, *g_shChip, *g_shChipLbl, *g_shConn, *g_shConnLbl, *g_shSit, *g_shSitLbl;
static lv_obj_t *g_shLevel[6];
// Setup panel (state 1: players are claiming seats and robots).
static lv_obj_t *g_setupBox, *g_tileHome, *g_tileConnect, *g_setSeat, *g_setHint, *g_setCount, *g_setLevel, *g_btnSetup;
static lv_obj_t *g_setBody[MAX_BODIES], *g_setBodyLbl[MAX_BODIES];
static int g_fillCount = 0;               // computers to add (0 to the open positions)
static int g_fillMax = -1;                // open positions the count was last fitted to; -1 = not yet
static int g_fillLevel = 3;               // 1 Beginner .. 5 Expert; Normal like the GM page
static const char* FILL_LEVELS[5] = {"Beginner", "Easy", "Normal", "Hard", "Expert"};
static void updateSetup();
static void buildSetupTile(lv_obj_t* col);
static void layoutRows(bool messages);

static int  g_screen = 0;                 // the active row (screen)
static int  g_col = TC_MAIN;              // the active column within it
static int  g_devPct = -1;
static bool g_devCharging = false;
static bool g_stale = true;               // no fresh data: actions are refused
static Snapshot g_snap;                   // latest state, also read by the event handlers
static bool g_have = false;
static GameList g_games;
static uint32_t g_gamesVersion = 0;
static bool g_ddUserPicked = false;   // the GM chose a game in the picker; stop defaulting to the current one

static uint32_t g_toastUntil = 0;
static uint32_t g_nextArmedUntil = 0;
static int      g_sheetRobot = 0;         // RobotID shown in the robot sheet; 0 = closed
static struct { int id = 0; bool on = false; uint32_t t = 0; } g_sitTap;   // last Sit Out tap
static uint32_t g_msgTapped[MAX_ROBOTS + 1];   // millis() of the last confirm per robot slot
static char g_msgKey[600];
static int      g_dirPending[MAX_ROBOTS + 1];     // facing just chosen with the arrow, shown until the server catches up
static uint32_t g_dirPendingT[MAX_ROBOTS + 1];

struct RobotRow {                         // one row on Home, Connections or Robots
  lv_obj_t *row = nullptr, *dot = nullptr, *chip = nullptr, *chipLbl = nullptr;
  lv_obj_t *a = nullptr, *b = nullptr, *bar = nullptr, *bLbl = nullptr;  // Home: a=flag label, b=status chip; Robots: a=location, b=battery chip; Connections: b=CPU box
  RobotView cache;
  bool cached = false;
};
static RobotRow g_home[MAX_ROBOTS], g_robots[MAX_ROBOTS], g_conn[MAX_ROBOTS];

struct StandRow {                         // one row on Standings
  lv_obj_t *row = nullptr, *place = nullptr, *cpu = nullptr, *cpuLbl = nullptr, *chip = nullptr, *chipLbl = nullptr, *flags = nullptr;
};
static StandRow g_stand[MAX_ROBOTS];
static lv_obj_t *g_ftrLbl;                // footer text (Standings' summary line)
static char g_standSub[64] = "Loading...";
static Standings g_standData;
static uint32_t g_standVersion = 0;       // 0 = nothing drawn yet

struct TimingRowUi { lv_obj_t *row = nullptr, *chip = nullptr, *chipLbl = nullptr, *cell[3] = {nullptr, nullptr, nullptr}; };
static TimingRowUi g_tmRows[MAX_TIMING_ROWS + 1];   // [MAX_TIMING_ROWS] is the heading row
static uint32_t g_timingVersion = 0;
static bool g_diagDetailOpen = false;               // the Diagnostics detail tile is the active one

struct FlagRow { lv_obj_t *row = nullptr, *num = nullptr, *pos = nullptr; };
static FlagRow g_flagRows[MAX_FLAGS];
static lv_obj_t *g_boardSub;
static uint32_t g_boardVersion = 0;

// ---- helpers -----------------------------------------------------------------------------------

static lv_color_t rgb(uint32_t c) { return lv_color_hex(c); }

// Set text only when it changed: LVGL repaints on every set, and the data rarely changes.
static void setText(lv_obj_t* label, const char* text) {
  if (strcmp(lv_label_get_text(label), text) != 0) lv_label_set_text(label, text);
}

static lv_obj_t* mkLabel(lv_obj_t* parent, const lv_font_t* font, lv_color_t color) {
  lv_obj_t* l = lv_label_create(parent);
  lv_obj_set_style_text_font(l, font, 0);
  lv_obj_set_style_text_color(l, color, 0);
  return l;
}

// Plain container: no border, no padding, no scrolling, transparent unless given a background.
static lv_obj_t* mkBox(lv_obj_t* parent, int w, int h) {
  lv_obj_t* o = lv_obj_create(parent);
  lv_obj_set_size(o, w, h);
  lv_obj_set_style_bg_opa(o, LV_OPA_TRANSP, 0);
  lv_obj_set_style_border_width(o, 0, 0);
  lv_obj_set_style_pad_all(o, 0, 0);
  lv_obj_set_style_radius(o, 0, 0);
  lv_obj_remove_flag(o, LV_OBJ_FLAG_SCROLLABLE);
  return o;
}

// Background colour, only touched when it changes (a style set always repaints).
static void setBg(lv_obj_t* o, uint32_t color) {
  if (lv_obj_get_style_bg_opa(o, 0) == LV_OPA_COVER && lv_color_eq(lv_obj_get_style_bg_color(o, 0), rgb(color))) return;
  lv_obj_set_style_bg_color(o, rgb(color), 0);
  lv_obj_set_style_bg_opa(o, LV_OPA_COVER, 0);
}

// A coloured chip with a centred label (robot name, status, battery).
static void mkChip(lv_obj_t* parent, int w, int h, const lv_font_t* font, lv_obj_t** chip, lv_obj_t** label) {
  *chip = mkBox(parent, w, h);
  lv_obj_set_style_radius(*chip, 6, 0);
  setBg(*chip, 0x808080);
  *label = mkLabel(*chip, font, COL_TEXT);
  lv_label_set_long_mode(*label, LV_LABEL_LONG_MODE_DOTS);
  lv_obj_set_width(*label, w - 8);
  lv_obj_set_style_text_align(*label, LV_TEXT_ALIGN_CENTER, 0);
  lv_obj_center(*label);
}

// A tappable button. Events are attached by the caller (CLICKED for a tap, LONG_PRESSED for a hold).
static lv_obj_t* mkButton(lv_obj_t* parent, int w, int h, uint32_t bg, const char* text,
                          const lv_font_t* font, lv_obj_t** labelOut = nullptr, uint32_t fg = 0xFFFFFF) {
  lv_obj_t* b = lv_button_create(parent);
  lv_obj_set_size(b, w, h);
  lv_obj_set_style_bg_color(b, rgb(bg), 0);
  lv_obj_set_style_bg_opa(b, LV_OPA_COVER, 0);
  lv_obj_set_style_bg_opa(b, LV_OPA_60, LV_STATE_PRESSED);   // visible press feedback
  lv_obj_set_style_radius(b, 8, 0);
  lv_obj_set_style_shadow_width(b, 0, 0);
  lv_obj_set_style_border_width(b, 0, 0);
  lv_obj_t* l = mkLabel(b, font, rgb(fg));
  lv_label_set_long_mode(l, LV_LABEL_LONG_MODE_WRAP);
  lv_obj_set_width(l, w - 12);
  lv_obj_set_style_text_align(l, LV_TEXT_ALIGN_CENTER, 0);
  lv_label_set_text(l, text);
  lv_obj_center(l);
  if (labelOut) *labelOut = l;
  return b;
}

static lv_obj_t* mkRow(lv_obj_t* parent) {
  lv_obj_t* r = mkBox(parent, INNER_W, ROW_H);
  lv_obj_set_style_radius(r, 8, 0);
  setBg(r, 0x181818);
  lv_obj_set_style_pad_all(r, 4, 0);
  lv_obj_set_flex_flow(r, LV_FLEX_FLOW_ROW);
  lv_obj_set_flex_align(r, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_set_style_pad_column(r, 6, 0);
  return r;
}

static lv_obj_t* mkDot(lv_obj_t* parent, int d) {
  lv_obj_t* o = mkBox(parent, d, d);
  lv_obj_set_style_radius(o, LV_RADIUS_CIRCLE, 0);
  setBg(o, 0x808080);
  return o;
}

// A scrolling column for a detail tile: drag up/down scrolls the text; a swipe right chains to the
// tileview and goes back to the summary (the detail tile only allows that one direction).
static lv_obj_t* mkDetail(lv_obj_t* tile) {
  lv_obj_t* c = lv_obj_create(tile);
  lv_obj_set_size(c, SCREEN_W, BODY_H);
  lv_obj_set_style_bg_opa(c, LV_OPA_TRANSP, 0);
  lv_obj_set_style_border_width(c, 0, 0);
  lv_obj_set_style_radius(c, 0, 0);
  padTile(c);
  lv_obj_set_style_pad_row(c, 8, 0);
  lv_obj_set_flex_flow(c, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_scrollbar_mode(c, LV_SCROLLBAR_MODE_OFF);
  return c;
}

static lv_obj_t* mkCard(lv_obj_t* parent, lv_obj_t** label) {
  lv_obj_t* card = lv_obj_create(parent);
  lv_obj_set_width(card, INNER_W);
  lv_obj_set_height(card, LV_SIZE_CONTENT);
  setBg(card, 0x181818);
  lv_obj_set_style_border_width(card, 0, 0);
  lv_obj_set_style_radius(card, 8, 0);
  lv_obj_set_style_pad_all(card, 8, 0);
  lv_obj_remove_flag(card, LV_OBJ_FLAG_SCROLLABLE);
  *label = mkLabel(card, &lv_font_montserrat_16, COL_TEXT);
  lv_obj_set_width(*label, INNER_W - 16);
  lv_label_set_long_mode(*label, LV_LABEL_LONG_MODE_WRAP);
  return card;
}

// A panel that covers the whole body (under the header) until closed.
static lv_obj_t* mkPanel(lv_obj_t* scr) {
  lv_obj_t* p = lv_obj_create(scr);
  lv_obj_set_size(p, SCREEN_W, BODY_H);
  lv_obj_set_pos(p, 0, HEADER_H);
  setBg(p, 0x101010);
  lv_obj_set_style_border_width(p, 0, 0);
  lv_obj_set_style_radius(p, 0, 0);
  lv_obj_set_style_pad_left(p, PANEL_PAD, 0);
  lv_obj_set_style_pad_right(p, PANEL_PAD, 0);
  lv_obj_set_style_pad_top(p, 10, 0);
  lv_obj_set_style_pad_bottom(p, PAD_BOT, 0);
  lv_obj_set_style_pad_row(p, 10, 0);
  lv_obj_set_flex_flow(p, LV_FLEX_FLOW_COLUMN);
  lv_obj_remove_flag(p, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_add_flag(p, LV_OBJ_FLAG_HIDDEN);
  return p;
}

static void updateFooter();

// A short message ("Hold to confirm", an action's result): shown in the footer for TOAST_MS.
static void toast(const char* text) {
  strlcpy(g_toastText, text, sizeof g_toastText);
  g_toastUntil = millis() + TOAST_MS;
  updateFooter();
}

// Send an action to the server, unless the link is down (the screen is showing old data, so the
// GM would be acting blind).
static void doAction(const char* label, const char* path) {
  if (g_stale) { toast("No connection"); return; }
  if (!netAction(label, path)) { toast("Busy, try again"); return; }
  toast("Sending...");
}

static const RobotView* findRobot(int id) {
  for (int i = 0; i < g_snap.nRobots; i++) if (g_snap.robots[i].id == id) return &g_snap.robots[i];
  return nullptr;
}

static bool isRobotConnected(const RobotView& r) {   // the GM page counts "Connecting" as connected too
  return r.connectId == CONNECT_STATUS_CONNECTED || r.connectId == CONNECT_STATUS_CONNECTING;
}

// Short game-state name for the header (CLAUDE.md "Game State Reference").
static const char* stateName(int gs) {
  switch (gs) {
    case 0: return "Start";   case 1: return "Seats";   case 2: return "Deal";
    case 3: return "Verify";  case 4: return "Program"; case 5: return "Lock";
    case 6: return "Build";   case 7: case 8: case 9: case 10: case 11: return "Run";
    case 12: return "Next";   case 13: case 14: return "Exit";
    case 15: return "Redo";   case 16: return "Reload"; case GAMESTATE_NO_GAME: return "No game";
    default: return "?";
  }
}

static const char* stateLong(int gs) {
  switch (gs) {
    case 0: return "Starting the game";
    case 1: return "Players are choosing seats and robots";
    case 2: return "Shuffling and dealing cards";
    case 3: return "Verifying robot positions";
    case 4: return "Waiting for players to program";
    case 5: return "Locking in programs";
    case 6: return "Building the turn";
    case 7: return "Run phase, waiting";
    case 8: return "Run phase in progress";
    case 9: case 10: case 11: return "Run phase";
    case 12: return "Starting the next turn";
    case 13: case 14: return "Ending the game";
    case 15: return "Recreating programs";
    case 16: return "Reloading positions";
    case GAMESTATE_NO_GAME: return "No game running";
    default: return "";
  }
}

// titlemsg is "Turn 9", "Turn 9 Phase 3", either followed by the server's note, or "Game Setup".
// tp gets the turn/phase part (for the header), note whatever follows it.
static void splitTitle(const char* t, char* tp, size_t tpCap, char* note, size_t noteCap) {
  const char* p = t;
  if (strncmp(t, "Turn ", 5) == 0) {
    p = t + 5;
    while (*p >= '0' && *p <= '9') p++;
    if (strncmp(p, " Phase ", 7) == 0) { p += 7; while (*p >= '0' && *p <= '9') p++; }
  } else {
    p = t + strlen(t);   // "Game Setup" and anything else: all of it is the heading
  }
  size_t n = (size_t)(p - t);
  if (n >= tpCap) n = tpCap - 1;
  memcpy(tp, t, n);
  tp[n] = '\0';
  while (*p == ' ') p++;
  strlcpy(note, p, noteCap);
}

static const char* dirSymbol(int d) {
  switch (d) { case 1: return LV_SYMBOL_UP; case 2: return LV_SYMBOL_RIGHT;
               case 3: return LV_SYMBOL_DOWN; case 4: return LV_SYMBOL_LEFT; default: return "?"; }
}

static uint32_t batteryColor(int pct) {
  if (pct <= 0) return 0x303030;
  return pct >= 50 ? 0x80FF80 : pct >= 20 ? 0xFFFF80 : 0xFF8080;   // same thresholds as the GM page
}

// Waiting on a player's program: only meaningful while programming (state 4).
static bool isWaitingOnProgram(const RobotView& r) {
  return r.statusId == ST_WAITING || r.statusId == ST_READY_TO_PROGRAM || r.statusId == ST_PROGRAMMING;
}

// The footer: a toast while there is one (any page); otherwise on Standings its summary line; on the Home screens, the player whose Save button the
// game is waiting on (LastPlayerSave setting, state 4: the last human to finish, who must press Save
// before the turn locks in; the server names it in `saverobotid`); empty elsewhere.
static void updateFooter() {
  if (!g_ftrLbl) return;   // not built yet
  char t[64] = "";
  bool toasting = g_toastUntil != 0 && (int32_t)(g_toastUntil - millis()) > 0;
  lv_obj_set_style_text_color(g_ftrLbl, toasting ? COL_TEXT : COL_DIM, 0);   // a toast stands out from the usual dim text
  if (toasting) {
    strlcpy(t, g_toastText, sizeof t);
  } else if (g_screen == SCR_STANDINGS) {
    strlcpy(t, g_standSub, sizeof t);
  } else if (g_screen == SCR_HOME && g_have && g_snap.gamestate == 4 && g_snap.saveRobotId != 0) {
    const RobotView* r = findRobot(g_snap.saveRobotId);
    if (r) snprintf(t, sizeof t, "%s must press Save", r->name);
  }
  setText(g_ftrLbl, t);
}

// ---- event handlers: actions -------------------------------------------------------------------

static void onHoldHint(lv_event_t*) { toast("Hold to confirm"); }   // a short tap on a hold button

static void onNextState(lv_event_t*) {
  uint32_t now = millis();
  if (g_nextArmedUntil != 0 && (int32_t)(g_nextArmedUntil - now) > 0) {   // second tap in time: go
    g_nextArmedUntil = 0;
    doAction("Next State", "/api/state/nextstate");
  } else {
    g_nextArmedUntil = now + ARM_MS;
  }
}

static void onEndGame(lv_event_t*) { doAction("End Game", "/api/state/endgame"); }

static void onStartGame(lv_event_t*) {
  uint32_t idx = lv_dropdown_get_selected(g_dd);
  if (g_games.n == 0 || (int)idx >= g_games.n) { toast("No game selected"); return; }
  char path[48];
  snprintf(path, sizeof path, "/api/state/startgame/%d", g_games.g[idx].id);
  doAction("Start game", path);
}

static void onConnectAll(lv_event_t*)    { doAction("Connect all", "/api/robot/connect/all"); }
static void onDisconnectAll(lv_event_t*) { doAction("Disconnect all", "/api/robot/disconnect/all"); }

static void onMsgConfirm(lv_event_t* e) {
  int id = (int)(intptr_t)lv_event_get_user_data(e);
  char path[48];
  snprintf(path, sizeof path, "/api/player/3/%d/0/0", id);   // same call as the GM page's message button
  for (int i = 0; i < g_snap.nRobots; i++)
    if (g_snap.robots[i].id == id) g_msgTapped[i] = millis();   // hide it until the server clears it
  g_msgKey[0] = '\0';                                            // rebuild the list now
  doAction("Confirm", path);
}

// The purple items (as on the GM page): while a player must set the facing of their robot, the arrow cycles it
// (command 4) and Set Direction confirms it (command 5, 1); once chosen, Clear Direction takes it back
// (command 5, 0) in case the player wants to change it. Only during programming (state 4).
static bool wantsDirection(const RobotView& r) { return g_snap.gamestate == 4 && (r.positionValid == 0 || r.positionValid == 1); }

static int shownFacing(int slot) {   // the facing to show: the last tap while the server has not echoed it yet
  const RobotView& r = g_snap.robots[slot];
  if (g_dirPending[slot] != 0 && millis() - g_dirPendingT[slot] < TAP_HOLD_MS) return g_dirPending[slot];
  return r.facing >= 1 && r.facing <= 4 ? r.facing : 1;
}

static void onDirCycle(lv_event_t* e) {
  int slot = (int)(intptr_t)lv_event_get_user_data(e);
  if (slot < 0 || slot >= g_snap.nRobots) return;
  int next = shownFacing(slot) % 4 + 1;   // 1 -> 2 -> 3 -> 4 -> 1, as the GM page's arrow
  g_dirPending[slot] = next;
  g_dirPendingT[slot] = millis();
  g_msgKey[0] = '\0';                      // redraw the arrow now
  char path[56];
  snprintf(path, sizeof path, "/api/player/4/%d/%d/0", g_snap.robots[slot].id, next);
  doAction("Direction", path);
}

static void onDirConfirm(lv_event_t* e) {
  int slot = (int)(intptr_t)lv_event_get_user_data(e);
  if (slot < 0 || slot >= g_snap.nRobots) return;
  const RobotView& r = g_snap.robots[slot];
  char path[56];
  snprintf(path, sizeof path, "/api/player/5/%d/%d/0", r.id, r.positionValid == 0 ? 1 : 0);
  doAction(r.positionValid == 0 ? "Set Direction" : "Clear Direction", path);
}

static void onSheetConnect(lv_event_t*) {
  const RobotView* r = findRobot(g_sheetRobot);
  if (!r) return;
  char path[48];
  snprintf(path, sizeof path, "/api/robot/%s/%d", isRobotConnected(*r) ? "disconnect" : "connect", r->id);
  doAction(isRobotConnected(*r) ? "Disconnect" : "Connect", path);
}

static bool effectiveSitOut(const RobotView& r) {
  bool server = r.shutDown == SHUT_DOWN_SIT_OUT;
  if (g_sitTap.id == r.id && millis() - g_sitTap.t < TAP_HOLD_MS && g_sitTap.on != server) return g_sitTap.on;
  return server;
}

static void onSheetSitOut(lv_event_t*) {
  const RobotView* r = findRobot(g_sheetRobot);
  if (!r) return;
  if (g_snap.gamestate == GAMESTATE_NO_GAME) { toast("Only while a game is running"); return; }
  bool on = effectiveSitOut(*r);
  char path[48];
  snprintf(path, sizeof path, "/api/player/7/%d/0/0", r->id);
  if (!g_stale) { g_sitTap.id = r->id; g_sitTap.on = !on; g_sitTap.t = millis(); }
  doAction("Sit Out", path);
}

static void onSheetLevel(lv_event_t* e) {
  int level = (int)(intptr_t)lv_event_get_user_data(e);
  char path[56];
  snprintf(path, sizeof path, "/api/robot/computer/%d/%d", g_sheetRobot, level);
  doAction("Computer", path);
}

// Fill with Computers (state 1): the same call as the GM page. The server turns the first N unpicked
// robots into computers at the level, removes the rest of the unpicked ones and starts the game.
static void onFill(lv_event_t*) {
  const Snapshot& s = g_snap;
  int picked = s.nRobots - s.openPositions;
  if (s.gamestate != 1) { toast("Not choosing seats now"); return; }
  if (s.openPositions <= 0) { toast("Every robot is already picked"); return; }
  if (picked + g_fillCount <= 0) { toast("Nobody would be playing"); return; }   // as the GM page refuses
  char path[64];
  snprintf(path, sizeof path, "/api/state/fillcomputers/%d?count=%d", g_fillLevel, g_fillCount);
  doAction("Fill with computers", path);
}

static void onCountStep(lv_event_t* e) {
  g_fillCount = constrain(g_fillCount + (int)(intptr_t)lv_event_get_user_data(e), 0, g_snap.openPositions);
  updateSetup();
}

static void onLevelStep(lv_event_t* e) {
  g_fillLevel = constrain(g_fillLevel + (int)(intptr_t)lv_event_get_user_data(e), 1, 5);
  updateSetup();
}

// ---- event handlers: navigation and panels -----------------------------------------------------

// Tile layout: one ROW per screen, so dragging up/down changes screen. Swiping left goes to the tiles
// on the right of the main tile, swiping right comes back (and, on Home, goes on to Connections).
static void gotoTile(int screen, int col, lv_anim_enable_t anim = LV_ANIM_ON) { lv_tileview_set_tile(g_tv, g_tile[screen][col], anim); }
static void goHome() { gotoTile(SCR_HOME, TC_MAIN); }
static void onHeaderClick(lv_event_t*) { goHome(); }

// There is no wrap-around from the last screen to the first (a gesture handler for it was tried and
// removed 2026-12-11: it did not move smoothly). Home is one header tap away.

static void onTileChange(lv_event_t*) {
  lv_obj_t* t = lv_tileview_get_tile_active(g_tv);
  g_screen = (int)(intptr_t)lv_obj_get_user_data(t);   // the row's screen (its position moves with the Messages row)
  if (g_screen < 0 || g_screen >= SCR_COUNT) g_screen = 0;
  g_col = lv_obj_get_x(t) / SCREEN_W;
  setText(g_hdrName, tileName(g_screen, g_col));
  netWantRobotInfo(g_screen == SCR_HOME && g_col == TC_ROBOTS);      // location/battery only while shown
  netWantStandings(g_screen == SCR_STANDINGS);                       // ranking only while shown
  netWantBoard(g_screen == SCR_BOARD);                               // flag positions only while shown
  g_diagDetailOpen = g_screen == SCR_DIAG && g_col == TC_TIMING;
  netWantTiming(g_diagDetailOpen);                                   // timing only while that detail shows
  updateFooter();
  if (g_screen == SCR_GAME && g_snap.gamestate == GAMESTATE_NO_GAME) netRequestGames();   // refresh the picker
}

static void openSetup(lv_event_t*) { gotoTile(SCR_GAME, TC_SEAT); }   // the Seat picking tile
// The header badge goes to the Messages page (it exists only while there are messages).
static void openMessages(lv_event_t*) { if (!lv_obj_has_flag(g_tile[SCR_MESSAGES][TC_MAIN], LV_OBJ_FLAG_HIDDEN)) gotoTile(SCR_MESSAGES, TC_MAIN); }
static void closeSheet(lv_event_t*) { g_sheetRobot = 0; lv_obj_add_flag(g_sheet, LV_OBJ_FLAG_HIDDEN); }

static void onRobotRow(lv_event_t* e) {
  int idx = (int)(intptr_t)lv_event_get_user_data(e);
  if (idx < 0 || idx >= g_snap.nRobots) return;
  g_sheetRobot = g_snap.robots[idx].id;
  lv_obj_remove_flag(g_sheet, LV_OBJ_FLAG_HIDDEN);
}

// The dropdown's list is created when it opens; make it readable on the dark theme.
static void onDropdownOpen(lv_event_t*) {
  lv_obj_t* list = lv_dropdown_get_list(g_dd);
  if (!list) return;
  lv_obj_set_style_text_font(list, &lv_font_montserrat_20, 0);
  lv_obj_set_style_text_color(list, rgb(0x000000), 0);
}

// ---- screen builders ---------------------------------------------------------------------------

// A coloured box that says CPU for a computer-controlled robot and stays empty grey otherwise.
static void mkCpuBox(lv_obj_t* parent, int w, int h, const lv_font_t* font, lv_obj_t** box, lv_obj_t** label) {
  mkChip(parent, w, h, font, box, label);
  lv_label_set_text(*label, "");
  lv_obj_set_style_text_color(*label, rgb(0xFFFFFF), 0);
}

static void showCpu(lv_obj_t* box, lv_obj_t* label, bool cpu) {
  setBg(box, cpu ? 0x2060C0 : 0x202020);
  setText(label, cpu ? "CPU" : "");
}

// The three list pages (Home, Connections, Robots, and Standings) are nearly edge to edge: the corners of
// the first and last rows can be clipped by the glass (OK here).
static void padListTile(lv_obj_t* tile) {
  lv_obj_set_style_pad_left(tile, HOME_PAD, 0);
  lv_obj_set_style_pad_right(tile, HOME_PAD, 0);
  lv_obj_set_style_pad_top(tile, 4, 0);
  lv_obj_set_style_pad_bottom(tile, HOME_PAD, 0);
  lv_obj_set_flex_flow(tile, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(tile, 2, 0);               // little space between the rows
  lv_obj_remove_flag(tile, LV_OBJ_FLAG_SCROLLABLE);   // the tileview scrolls, not the tile
}

// A row of a list page: the full list width, sharing the page height with the other rows.
static lv_obj_t* mkListRow(lv_obj_t* parent) {
  lv_obj_t* row = mkRow(parent);
  lv_obj_set_width(row, HOME_W);
  lv_obj_set_flex_grow(row, 1);
  lv_obj_set_style_pad_all(row, 2, 0);
  lv_obj_set_style_pad_column(row, 4, 0);
  return row;
}

// The robot's name: the same chip (NAME_W x CHIP_H, 28 pt, wrapping) on every list page. It is only the name:
// whether the robot is a CPU is shown in a box of its own. Text is as large as the rows allow: two lines
// of 28 pt (30 px each) still fit the 64 px chip, 30 pt would overflow two lines. The widest single
// status word ("Respawn", 132 px at 28 pt) fits the status chip's label. Widths (measured from the font
// data) add up to the 394 px of a row: HOME_W minus the row's 2 px padding.
static void mkNameChip(lv_obj_t* parent, RobotRow& r) {
  mkChip(parent, NAME_W, CHIP_H, &lv_font_montserrat_28, &r.chip, &r.chipLbl);
  lv_label_set_long_mode(r.chipLbl, LV_LABEL_LONG_MODE_WRAP);
}

// Home: name, flag (F of F/E/C, with a progress bar), status.
static void buildHomeRow(lv_obj_t* parent, RobotRow& r) {
  r.row = mkListRow(parent);
  mkNameChip(r.row, r);
  lv_obj_t* mid = mkBox(r.row, 68, CHIP_H);
  lv_obj_set_flex_flow(mid, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_flex_align(mid, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_set_style_pad_row(mid, 4, 0);
  r.a = mkLabel(mid, &lv_font_montserrat_28, COL_TEXT);   // "F: 2": only the F of F/E/C, same size as the name
  r.bar = lv_bar_create(mid);
  lv_obj_set_size(r.bar, 62, 6);
  lv_bar_set_range(r.bar, 0, 100);
  lv_obj_set_style_bg_color(r.bar, rgb(0x404040), 0);
  lv_obj_set_style_bg_color(r.bar, rgb(0x8FD18F), LV_PART_INDICATOR);
  mkChip(r.row, 128, CHIP_H, &lv_font_montserrat_24, &r.b, &r.bLbl);   // 24 pt: "Respawn" is 113 px of the 120 px label
  lv_label_set_long_mode(r.bLbl, LV_LABEL_LONG_MODE_WRAP);
  lv_obj_set_style_text_color(r.bLbl, rgb(0x000000), 0);
}

// Connections: the connection light and the CPU box on the left, the name on the right.
static void buildConnRow(lv_obj_t* parent, RobotRow& r) {
  r.row = mkListRow(parent);
  lv_obj_set_flex_align(r.row, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_t* left = mkBox(r.row, 140, CHIP_H);
  lv_obj_set_flex_flow(left, LV_FLEX_FLOW_ROW);
  lv_obj_set_flex_align(left, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_set_style_pad_column(left, 8, 0);
  r.dot = mkDot(left, 40);
  mkCpuBox(left, 90, CHIP_H, &lv_font_montserrat_28, &r.b, &r.bLbl);
  mkNameChip(r.row, r);
}

// Robots: name, location, battery (no connection light: that is on Connections).
static void buildRobotsRow(lv_obj_t* parent, RobotRow& r) {
  r.row = mkListRow(parent);
  mkNameChip(r.row, r);
  r.a = mkLabel(r.row, &lv_font_montserrat_22, COL_TEXT);
  lv_obj_set_width(r.a, 106);
  lv_label_set_long_mode(r.a, LV_LABEL_LONG_MODE_WRAP);
  mkChip(r.row, 92, CHIP_H, &lv_font_montserrat_24, &r.b, &r.bLbl);
  lv_obj_set_style_text_color(r.bLbl, rgb(0x000000), 0);
}

static void buildHome(lv_obj_t* tile) {
  padListTile(tile);
  for (int i = 0; i < MAX_ROBOTS; i++) buildHomeRow(tile, g_home[i]);
}

static void buildConnections(lv_obj_t* tile) {
  padListTile(tile);
  for (int i = 0; i < MAX_ROBOTS; i++) {
    buildConnRow(tile, g_conn[i]);
    lv_obj_add_event_cb(g_conn[i].row, onRobotRow, LV_EVENT_CLICKED, (void*)(intptr_t)i);   // opens the robot sheet
  }
}

static void buildRobots(lv_obj_t* tile, lv_obj_t* detail) {
  padListTile(tile);
  for (int i = 0; i < MAX_ROBOTS; i++) {
    buildRobotsRow(tile, g_robots[i]);
    lv_obj_add_event_cb(g_robots[i].row, onRobotRow, LV_EVENT_CLICKED, (void*)(intptr_t)i);
  }
  lv_obj_t* col = mkDetail(detail);   // the tile to the right: one block of text per robot
  mkCard(col, &g_homeDetail);
}

// Game: the main tile is text only (state, turn, who is ready); the buttons are on the tile to its right.
static void buildGame(lv_obj_t* text, lv_obj_t* buttons, lv_obj_t* connect) {
  const int w = INNER_W;

  padTile(text);
  lv_obj_set_flex_flow(text, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(text, 12, 0);
  lv_obj_remove_flag(text, LV_OBJ_FLAG_SCROLLABLE);
  g_gmState = mkLabel(text, &lv_font_montserrat_28, COL_TEXT);
  lv_obj_set_width(g_gmState, w);
  lv_label_set_text(g_gmState, "");
  g_gmDesc = mkLabel(text, &lv_font_montserrat_20, COL_DIM);   // what the state means, plus the server's note
  lv_obj_set_width(g_gmDesc, w);
  lv_label_set_long_mode(g_gmDesc, LV_LABEL_LONG_MODE_WRAP);
  lv_label_set_text(g_gmDesc, "");
  g_gmTurn = mkLabel(text, &lv_font_montserrat_28, COL_TEXT);  // "Turn 9 Phase 3"
  lv_obj_set_width(g_gmTurn, w);
  lv_label_set_text(g_gmTurn, "");
  g_gmReady = mkLabel(text, &lv_font_montserrat_28, rgb(0x80FF80));   // "4 of 6 ready", while programming
  lv_obj_set_width(g_gmReady, w);
  lv_label_set_text(g_gmReady, "");
  g_gmWait = mkLabel(text, &lv_font_montserrat_20, COL_DIM);   // "Waiting on: ..."
  lv_obj_set_width(g_gmWait, w);
  lv_label_set_long_mode(g_gmWait, LV_LABEL_LONG_MODE_WRAP);
  lv_label_set_text(g_gmWait, "");

  // Buttons: a game is running: Setup (state 1 only, in place of Next State), Next State (tap, then
  // tap again) and End Game (hold). No game: pick one and start it (hold).
  padTile(buttons);
  lv_obj_set_flex_flow(buttons, LV_FLEX_FLOW_COLUMN);
  lv_obj_remove_flag(buttons, LV_OBJ_FLAG_SCROLLABLE);
  g_gmRunning = mkBox(buttons, w, 10);
  lv_obj_set_height(g_gmRunning, LV_SIZE_CONTENT);
  lv_obj_set_flex_flow(g_gmRunning, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(g_gmRunning, 14, 0);
  g_btnSetup = mkButton(g_gmRunning, w, 90, 0x004080, "Seat picking", &lv_font_montserrat_28);   // state 1 only
  lv_obj_add_event_cb(g_btnSetup, openSetup, LV_EVENT_CLICKED, nullptr);
  lv_obj_add_flag(g_btnSetup, LV_OBJ_FLAG_HIDDEN);
  g_btnNext = mkButton(g_gmRunning, w, 90, 0x2060C0, "Next State", &lv_font_montserrat_28, &g_btnNextLbl);
  lv_obj_add_event_cb(g_btnNext, onNextState, LV_EVENT_CLICKED, nullptr);
  lv_obj_t* endBtn = mkButton(g_gmRunning, w, 90, 0xB02020, "End Game (hold)", &lv_font_montserrat_28);
  lv_obj_add_event_cb(endBtn, onEndGame, LV_EVENT_LONG_PRESSED, nullptr);
  lv_obj_add_event_cb(endBtn, onHoldHint, LV_EVENT_SHORT_CLICKED, nullptr);
  g_gmNote = mkLabel(g_gmRunning, &lv_font_montserrat_16, COL_DIM);
  lv_obj_set_width(g_gmNote, w);
  lv_label_set_long_mode(g_gmNote, LV_LABEL_LONG_MODE_WRAP);
  lv_label_set_text(g_gmNote, "");

  g_gmStopped = mkBox(buttons, w, 10);
  lv_obj_set_height(g_gmStopped, LV_SIZE_CONTENT);
  lv_obj_set_flex_flow(g_gmStopped, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(g_gmStopped, 14, 0);
  g_gmTitle = mkLabel(g_gmStopped, &lv_font_montserrat_20, COL_DIM);
  lv_label_set_text(g_gmTitle, "No game running. Pick one and start it.");
  lv_obj_set_width(g_gmTitle, w);
  lv_label_set_long_mode(g_gmTitle, LV_LABEL_LONG_MODE_WRAP);
  g_dd = lv_dropdown_create(g_gmStopped);
  lv_obj_set_width(g_dd, w);
  lv_obj_set_style_text_font(g_dd, &lv_font_montserrat_22, 0);
  lv_obj_set_style_text_color(g_dd, rgb(0x000000), 0);
  lv_dropdown_set_options(g_dd, "Loading games...");
  lv_obj_add_event_cb(g_dd, [](lv_event_t*) { g_ddUserPicked = true; }, LV_EVENT_VALUE_CHANGED, nullptr);
  lv_obj_add_event_cb(g_dd, onDropdownOpen, LV_EVENT_READY, nullptr);
  lv_obj_t* startBtn = mkButton(g_gmStopped, w, 90, 0x1E8A3C, "Start (hold)", &lv_font_montserrat_28);
  lv_obj_add_event_cb(startBtn, onStartGame, LV_EVENT_LONG_PRESSED, nullptr);
  lv_obj_add_event_cb(startBtn, onHoldHint, LV_EVENT_SHORT_CLICKED, nullptr);
  lv_obj_add_flag(g_gmStopped, LV_OBJ_FLAG_HIDDEN);

  // Connect all / Disconnect all (hold), moved here from the Robots page.
  padTile(connect);
  lv_obj_set_flex_flow(connect, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(connect, 20, 0);
  lv_obj_remove_flag(connect, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_t* conn = mkButton(connect, w, 120, 0x1E8A3C, "Connect all", &lv_font_montserrat_32);
  lv_obj_add_event_cb(conn, onConnectAll, LV_EVENT_CLICKED, nullptr);
  lv_obj_t* disc = mkButton(connect, w, 120, 0xB02020, "Disconnect all (hold)", &lv_font_montserrat_28);
  lv_obj_add_event_cb(disc, onDisconnectAll, LV_EVENT_LONG_PRESSED, nullptr);
  lv_obj_add_event_cb(disc, onHoldHint, LV_EVENT_SHORT_CLICKED, nullptr);
}

// Standings: place, CPU box, robot, flags touched. No detail level (the tile has nothing to its right).
// Same list layout, name chip and font as Home.
static void buildStandings(lv_obj_t* summary) {
  padListTile(summary);

  // No heading of its own: the header says "Standings", and the footer carries the summary line.

  for (int i = 0; i < MAX_ROBOTS; i++) {
    StandRow& s = g_stand[i];
    s.row = mkListRow(summary);
    lv_obj_set_flex_align(s.row, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    s.place = mkLabel(s.row, &lv_font_montserrat_28, COL_TEXT);
    lv_obj_set_width(s.place, 30);
    mkCpuBox(s.row, 76, CHIP_H, &lv_font_montserrat_22, &s.cpu, &s.cpuLbl);
    mkChip(s.row, NAME_W, CHIP_H, &lv_font_montserrat_28, &s.chip, &s.chipLbl);   // the Home name chip
    lv_label_set_long_mode(s.chipLbl, LV_LABEL_LONG_MODE_WRAP);
    s.flags = mkLabel(s.row, &lv_font_montserrat_32, COL_TEXT);
    lv_obj_set_width(s.flags, 88);
    lv_obj_set_style_text_align(s.flags, LV_TEXT_ALIGN_RIGHT, 0);
    lv_obj_add_flag(s.row, LV_OBJ_FLAG_HIDDEN);
  }
}

static void updateStandings() {
  Standings s;
  if (!netGetStandings(s) || s.version == g_standVersion) return;
  g_standVersion = s.version;
  g_standData = s;

  const char* fin = g_snap.gamestate == GAMESTATE_NO_GAME ? "Final. " : "";
  char sub[64];
  if (!s.played) snprintf(sub, sizeof sub, "No turns played yet");
  else if (s.totalFlags > 0) snprintf(sub, sizeof sub, "%sFlags touched, %d per lap", fin, s.totalFlags);
  else snprintf(sub, sizeof sub, "%sFlags touched", fin);
  strlcpy(g_standSub, sub, sizeof g_standSub);
  updateFooter();

  for (int i = 0; i < MAX_ROBOTS; i++) {
    StandRow& r = g_stand[i];
    if (i >= s.n) { lv_obj_add_flag(r.row, LV_OBJ_FLAG_HIDDEN); continue; }
    const StandingRow& v = s.rows[i];
    lv_obj_remove_flag(r.row, LV_OBJ_FLAG_HIDDEN);
    char t[40];
    snprintf(t, sizeof t, "%d", v.place);
    setText(r.place, t);
    setBg(r.chip, v.color);
    showCpu(r.cpu, r.cpuLbl, v.computer > 0);
    setText(r.chipLbl, v.name);
    lv_obj_set_style_text_color(r.chipLbl, rgb(v.fg), 0);
    snprintf(t, sizeof t, "%d", v.flags);
    setText(r.flags, t);
  }
}

// Board: the current board's name and where its flags are (read-only; one level).
static void buildBoard(lv_obj_t* summary) {
  padTile(summary);
  lv_obj_set_flex_flow(summary, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(summary, 4, 0);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);

  g_boardSub = mkLabel(summary, &lv_font_montserrat_18, COL_DIM);
  lv_obj_set_width(g_boardSub, INNER_W);
  lv_label_set_long_mode(g_boardSub, LV_LABEL_LONG_MODE_DOTS);
  lv_label_set_text(g_boardSub, "Loading...");

  for (int i = 0; i < MAX_FLAGS; i++) {
    FlagRow& f = g_flagRows[i];
    f.row = mkBox(summary, INNER_W, 40);
    lv_obj_set_style_radius(f.row, 8, 0);
    setBg(f.row, 0x181818);
    lv_obj_set_style_pad_left(f.row, 12, 0);
    lv_obj_set_flex_flow(f.row, LV_FLEX_FLOW_ROW);
    lv_obj_set_flex_align(f.row, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_set_style_pad_column(f.row, 12, 0);
    f.num = mkLabel(f.row, &lv_font_montserrat_22, COL_TEXT);
    lv_obj_set_width(f.num, 90);
    f.pos = mkLabel(f.row, &lv_font_montserrat_22, rgb(0xC0C0C0));
    lv_obj_add_flag(f.row, LV_OBJ_FLAG_HIDDEN);
  }
}

static void updateBoard() {
  BoardView b;
  if (!netGetBoard(b) || b.version == g_boardVersion) return;
  g_boardVersion = b.version;

  setText(g_boardSub, b.name[0] ? b.name : "(unnamed board)");
  for (int i = 0; i < MAX_FLAGS; i++) {
    FlagRow& f = g_flagRows[i];
    if (i >= b.n) { lv_obj_add_flag(f.row, LV_OBJ_FLAG_HIDDEN); continue; }
    lv_obj_remove_flag(f.row, LV_OBJ_FLAG_HIDDEN);
    char t[32];
    snprintf(t, sizeof t, "Flag %d", b.flags[i].flag);
    setText(f.num, t);
    snprintf(t, sizeof t, "Row %d  Col %d", b.flags[i].row, b.flags[i].col);
    setText(f.pos, t);
  }
}

static void buildDiag(lv_obj_t* summary, lv_obj_t* detail) {
  padTile(summary);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);
  g_diagInfo = mkLabel(summary, &lv_font_montserrat_18, COL_TEXT);
  lv_obj_set_width(g_diagInfo, INNER_W);
  lv_label_set_long_mode(g_diagInfo, LV_LABEL_LONG_MODE_WRAP);
  lv_obj_set_style_text_line_space(g_diagInfo, 8, 0);

  // Detail: robot message timing (the GM page's Timing panel), average/max in ms per robot.
  lv_obj_t* col = mkDetail(detail);
  for (int i = -1; i < MAX_TIMING_ROWS; i++) {   // i = -1 is the column heading
    TimingRowUi& t = g_tmRows[i < 0 ? MAX_TIMING_ROWS : i];
    t.row = mkBox(col, INNER_W, 38);
    lv_obj_set_flex_flow(t.row, LV_FLEX_FLOW_ROW);
    lv_obj_set_flex_align(t.row, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_set_style_pad_column(t.row, 4, 0);
    if (i < 0) {
      lv_obj_t* l = mkLabel(t.row, &lv_font_montserrat_16, COL_DIM);
      lv_obj_set_width(l, 90);
      lv_label_set_text(l, "Robot");
    } else {
      mkChip(t.row, 90, 34, &lv_font_montserrat_16, &t.chip, &t.chipLbl);
    }
    static const char* heads[3] = {"Ack", "Poll", "Move"};
    for (int c = 0; c < 3; c++) {
      lv_obj_t* l = mkLabel(t.row, &lv_font_montserrat_16, i < 0 ? COL_DIM : COL_TEXT);
      lv_obj_set_width(l, 78);
      lv_obj_set_style_text_align(l, LV_TEXT_ALIGN_CENTER, 0);
      lv_label_set_text(l, i < 0 ? heads[c] : "-");
      if (i >= 0) t.cell[c] = l;
    }
    if (i >= 0) lv_obj_add_flag(t.row, LV_OBJ_FLAG_HIDDEN);
  }
  mkCard(col, &g_diagDetail);
  lv_label_set_text(g_diagDetail, "Loading timing...");
}

// Timing table: refreshed when /api/timing changed. Ack and Poll averages over 100 ms are red.
static void updateTiming() {
  Timing t;
  if (!netGetTiming(t) || t.version == g_timingVersion) return;
  g_timingVersion = t.version;

  for (int i = 0; i < MAX_TIMING_ROWS; i++) {
    TimingRowUi& u = g_tmRows[i];
    if (i >= t.n) { lv_obj_add_flag(u.row, LV_OBJ_FLAG_HIDDEN); continue; }
    lv_obj_remove_flag(u.row, LV_OBJ_FLAG_HIDDEN);
    const TimingRow& r = t.rows[i];
    const RobotView* v = findRobot(r.id);
    char name[24];
    if (v) snprintf(name, sizeof name, "%s", v->name); else snprintf(name, sizeof name, "Robot %d", r.id);
    setBg(u.chip, v ? v->color : 0x808080);
    setText(u.chipLbl, name);
    lv_obj_set_style_text_color(u.chipLbl, rgb(v ? v->fg : 0xFFFFFF), 0);
    const TimingStat* stats[3] = {&r.ack, &r.poll, &r.move};
    for (int c = 0; c < 3; c++) {
      char s[24];
      if (stats[c]->count == 0) snprintf(s, sizeof s, "-");
      else snprintf(s, sizeof s, "%d/%d", stats[c]->avg, stats[c]->max);
      setText(u.cell[c], s);
      bool slow = c < 2 && stats[c]->count > 0 && stats[c]->avg > 100;
      lv_obj_set_style_text_color(u.cell[c], rgb(slow ? 0xFF6060 : 0xFFFFFF), 0);
    }
  }

  char b[200];
  if (t.n == 0) snprintf(b, sizeof b, "No robot messages yet.\nSince %s", t.since);
  else if (t.gap.count > 0)
    snprintf(b, sizeof b, "avg/max ms. Server gap %d/%d.\nSince %s", t.gap.avg, t.gap.max, t.since);
  else
    snprintf(b, sizeof b, "avg/max ms. Server gap -.\nSince %s", t.since);
  setText(g_diagDetail, b);
}

// The footer: the same size as the header, with a thin line over it (text: see updateFooter).
static void buildFooter(lv_obj_t* scr) {
  lv_obj_t* f = mkBox(scr, SCREEN_W, FOOTER_H);
  lv_obj_set_pos(f, 0, SCREEN_H - FOOTER_H);
  setBg(f, 0x101010);
  lv_obj_set_style_border_side(f, LV_BORDER_SIDE_TOP, 0);
  lv_obj_set_style_border_width(f, 1, 0);
  lv_obj_set_style_border_color(f, rgb(BAR_COLOR), 0);
  g_ftrLbl = mkLabel(f, &lv_font_montserrat_18, COL_DIM);
  lv_obj_set_width(g_ftrLbl, 300);
  lv_label_set_long_mode(g_ftrLbl, LV_LABEL_LONG_MODE_DOTS);
  lv_obj_set_style_text_align(g_ftrLbl, LV_TEXT_ALIGN_CENTER, 0);
  lv_label_set_text(g_ftrLbl, "");
  lv_obj_align(g_ftrLbl, LV_ALIGN_CENTER, 0, -4);   // a little up: the bottom corners are rounded
}

static void buildHeader(lv_obj_t* scr) {
  g_header = mkBox(scr, SCREEN_W, HEADER_H);
  lv_obj_set_pos(g_header, 0, 0);
  setBg(g_header, 0x101010);
  lv_obj_set_style_border_side(g_header, LV_BORDER_SIDE_BOTTOM, 0);   // thin line separating it from the pages
  lv_obj_set_style_border_width(g_header, 1, 0);
  lv_obj_set_style_border_color(g_header, rgb(BAR_COLOR), 0);
  lv_obj_add_flag(g_header, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_add_event_cb(g_header, onHeaderClick, LV_EVENT_CLICKED, nullptr);

  g_hdrName = mkLabel(g_header, &lv_font_montserrat_20, COL_TEXT);
  lv_obj_align(g_hdrName, LV_ALIGN_LEFT_MID, 68, 0);   // the top corners cut off ~55 px at this height
  lv_label_set_text(g_hdrName, tileName(SCR_STANDINGS, TC_MAIN));

  g_hdrState = mkLabel(g_header, &lv_font_montserrat_16, COL_DIM);
  lv_obj_align(g_hdrState, LV_ALIGN_RIGHT_MID, HDR_TP_X, 0);   // turn/phase, right-aligned; moves left when the badge shows
  lv_label_set_text(g_hdrState, "");

  g_hdrDot = mkDot(g_header, 14);
  lv_obj_align(g_hdrDot, LV_ALIGN_RIGHT_MID, -68, 0);
  setBg(g_hdrDot, 0xE04040);

  // The message badge opens the Player messages panel; its own click, not the header's (Home).
  g_hdrBadge = mkLabel(g_header, &lv_font_montserrat_16, COL_TEXT);
  lv_obj_set_style_radius(g_hdrBadge, 8, 0);
  lv_obj_set_style_pad_hor(g_hdrBadge, 8, 0);
  lv_obj_set_style_pad_ver(g_hdrBadge, 3, 0);
  lv_obj_set_style_bg_color(g_hdrBadge, rgb(0xC02020), 0);
  lv_obj_set_style_bg_opa(g_hdrBadge, LV_OPA_COVER, 0);
  lv_obj_align(g_hdrBadge, LV_ALIGN_RIGHT_MID, -92, 0);
  lv_obj_add_flag(g_hdrBadge, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_set_ext_click_area(g_hdrBadge, 10);
  lv_obj_add_event_cb(g_hdrBadge, openMessages, LV_EVENT_CLICKED, nullptr);
  lv_obj_add_flag(g_hdrBadge, LV_OBJ_FLAG_HIDDEN);
}

// One "caption  [-]  value  [+]" line of the Setup panel.
static void mkStepper(lv_obj_t* panel, const char* caption, int valueW, lv_event_cb_t cb, lv_obj_t** value) {
  lv_obj_t* row = mkBox(panel, INNER_W, 52);
  lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
  lv_obj_set_flex_align(row, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_t* cap = mkLabel(row, &lv_font_montserrat_18, COL_TEXT);
  lv_label_set_text(cap, caption);
  lv_obj_set_width(cap, 100);
  lv_obj_t* minus = mkButton(row, 52, 48, 0x404040, "-", &lv_font_montserrat_28);
  lv_obj_add_event_cb(minus, cb, LV_EVENT_CLICKED, (void*)(intptr_t)-1);
  *value = mkLabel(row, &lv_font_montserrat_22, COL_TEXT);
  lv_obj_set_width(*value, valueW);
  lv_obj_set_style_text_align(*value, LV_TEXT_ALIGN_CENTER, 0);
  lv_obj_t* plus = mkButton(row, 52, 48, 0x404040, "+", &lv_font_montserrat_28);
  lv_obj_add_event_cb(plus, cb, LV_EVENT_CLICKED, (void*)(intptr_t)1);
}

// Seat picking (state 1): who is picking, which bodies are free, and Fill with Computers. Its own tile at
// the end of the Game row, offered only while seats are being claimed (limitNavigation); the device
// goes to it by itself when the game enters state 1, and the Game controls' button opens it too.
static void buildSetupTile(lv_obj_t* col) {
  const int w = INNER_W;
  g_setupBox = mkBox(col, w, 10);
  lv_obj_set_height(g_setupBox, LV_SIZE_CONTENT);
  lv_obj_set_flex_flow(g_setupBox, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(g_setupBox, 10, 0);

  g_setSeat = mkLabel(g_setupBox, &lv_font_montserrat_24, COL_TEXT);
  lv_label_set_text(g_setSeat, "Setup");

  g_setHint = mkLabel(g_setupBox, &lv_font_montserrat_16, COL_DIM);
  lv_obj_set_width(g_setHint, w);
  lv_label_set_long_mode(g_setHint, LV_LABEL_LONG_MODE_WRAP);

  // Robots still free to pick (view only; players pick on their own devices).
  lv_obj_t* bodies = mkBox(g_setupBox, w, 10);
  lv_obj_set_height(bodies, LV_SIZE_CONTENT);
  lv_obj_set_flex_flow(bodies, LV_FLEX_FLOW_ROW_WRAP);
  lv_obj_set_style_pad_row(bodies, 6, 0);
  lv_obj_set_style_pad_column(bodies, 6, 0);
  for (int i = 0; i < MAX_BODIES; i++) {
    lv_obj_t* chip;
    mkChip(bodies, 80, 34, &lv_font_montserrat_16, &chip, &g_setBodyLbl[i]);
    g_setBody[i] = chip;
    lv_obj_add_flag(chip, LV_OBJ_FLAG_HIDDEN);
  }

  mkStepper(g_setupBox, "Computers", 60, onCountStep, &g_setCount);
  mkStepper(g_setupBox, "Level", 100, onLevelStep, &g_setLevel);

  lv_obj_t* fill = mkButton(g_setupBox, w, 72, 0x1E8A3C, "Fill and start (hold)", &lv_font_montserrat_24);
  lv_obj_add_event_cb(fill, onFill, LV_EVENT_LONG_PRESSED, nullptr);
  lv_obj_add_event_cb(fill, onHoldHint, LV_EVENT_SHORT_CLICKED, nullptr);
}

// Messages (a page of its own, present only while a player message waits): one row per item:
// the robot's name chip and a tappable button (red message: tap confirms; purple: set/clear the facing).
static void buildMessages(lv_obj_t* tile) {
  padListTile(tile);   // the same width and spacing as the Home rows
  g_msgList = tile;
}

static void buildSheet(lv_obj_t* scr) {
  g_sheet = mkPanel(scr);
  const int w = PANEL_W;

  lv_obj_t* head = mkBox(g_sheet, w, 52);
  lv_obj_set_flex_flow(head, LV_FLEX_FLOW_ROW);
  lv_obj_set_flex_align(head, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  mkChip(head, 230, 48, &lv_font_montserrat_22, &g_shChip, &g_shChipLbl);
  lv_obj_t* close = mkButton(head, 110, 48, 0x404040, "Close", &lv_font_montserrat_20);
  lv_obj_add_event_cb(close, closeSheet, LV_EVENT_CLICKED, nullptr);

  g_shConn = mkButton(g_sheet, w, 72, 0x1E8A3C, "Connect", &lv_font_montserrat_24, &g_shConnLbl);
  lv_obj_add_event_cb(g_shConn, onSheetConnect, LV_EVENT_CLICKED, nullptr);
  g_shSit = mkButton(g_sheet, w, 72, 0x404040, "Sit Out", &lv_font_montserrat_24, &g_shSitLbl);
  lv_obj_add_event_cb(g_shSit, onSheetSitOut, LV_EVENT_CLICKED, nullptr);

  lv_obj_t* cap = mkLabel(g_sheet, &lv_font_montserrat_18, COL_DIM);
  lv_label_set_text(cap, "Computer player");
  lv_obj_t* levels = mkBox(g_sheet, w, 56);
  lv_obj_set_flex_flow(levels, LV_FLEX_FLOW_ROW);
  lv_obj_set_flex_align(levels, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  static const char* names[6] = {"None", "Beg", "Easy", "Norm", "Hard", "Exp"};   // 0 = human, 1-5 = Beginner..Expert
  for (int i = 0; i < 6; i++) {
    g_shLevel[i] = mkButton(levels, 54, 52, 0x303030, names[i], &lv_font_montserrat_16);
    lv_obj_add_event_cb(g_shLevel[i], onSheetLevel, LV_EVENT_CLICKED, (void*)(intptr_t)i);
  }
}

void uiBuild() {
  lv_obj_t* scr = lv_screen_active();
  lv_obj_set_style_bg_color(scr, COL_BG, 0);
  lv_obj_set_style_bg_opa(scr, LV_OPA_COVER, 0);
  lv_obj_remove_flag(scr, LV_OBJ_FLAG_SCROLLABLE);

  buildHeader(scr);
  buildFooter(scr);

  g_tv = lv_tileview_create(scr);
  lv_obj_set_size(g_tv, SCREEN_W, BODY_H);
  lv_obj_set_pos(g_tv, 0, HEADER_H);
  lv_obj_set_style_bg_color(g_tv, COL_BG, 0);
  lv_obj_set_scrollbar_mode(g_tv, LV_SCROLLBAR_MODE_OFF);

  // Direction flags name the neighbouring tiles you may swipe to. Up/down only from a main tile.
  auto tile = [](int col, int screen, int dirs) {
    lv_obj_t* t = lv_tileview_add_tile(g_tv, col, screen, (lv_dir_t)dirs);
    lv_obj_set_user_data(t, (void*)(intptr_t)screen);   // row positions move; the screen is what identifies a tile
    g_tile[screen][col] = t;
    return t;
  };
  auto vert = [](int row) { return (row > 0 ? LV_DIR_TOP : 0) | (row < SCR_COUNT - 1 ? LV_DIR_BOTTOM : 0); };
  lv_obj_t* standings = tile(TC_MAIN, SCR_STANDINGS, vert(SCR_STANDINGS));
  lv_obj_t* conns     = tile(TC_CONN, SCR_HOME, LV_DIR_RIGHT);
  g_tileHome          = tile(TC_MAIN, SCR_HOME, vert(SCR_HOME) | LV_DIR_LEFT | LV_DIR_RIGHT);
  lv_obj_t* robots    = tile(TC_ROBOTS, SCR_HOME, LV_DIR_LEFT | LV_DIR_RIGHT);
  lv_obj_t* robotDet  = tile(TC_ROBOT_DETAIL, SCR_HOME, LV_DIR_LEFT);
  lv_obj_t* messages  = tile(TC_MAIN, SCR_MESSAGES, vert(SCR_MESSAGES));
  lv_obj_t* gameText  = tile(TC_MAIN, SCR_GAME, vert(SCR_GAME) | LV_DIR_RIGHT);
  lv_obj_t* buttons   = tile(TC_BUTTONS, SCR_GAME, LV_DIR_LEFT | LV_DIR_RIGHT);
  g_tileConnect       = tile(TC_CONNECT, SCR_GAME, LV_DIR_LEFT);          // gets RIGHT in state 1 (Seat picking)
  lv_obj_t* seat      = tile(TC_SEAT, SCR_GAME, LV_DIR_LEFT);
  lv_obj_t* board     = tile(TC_MAIN, SCR_BOARD, vert(SCR_BOARD));
  lv_obj_t* diag      = tile(TC_MAIN, SCR_DIAG, vert(SCR_DIAG) | LV_DIR_RIGHT);
  lv_obj_t* timing    = tile(TC_TIMING, SCR_DIAG, LV_DIR_LEFT);

  buildHome(g_tileHome);
  buildConnections(conns);
  buildRobots(robots, robotDet);
  buildGame(gameText, buttons, g_tileConnect);
  buildSetupTile(mkDetail(seat));
  buildMessages(messages);
  buildStandings(standings);
  buildBoard(board);
  buildDiag(diag, timing);
  lv_obj_add_event_cb(g_tv, onTileChange, LV_EVENT_VALUE_CHANGED, nullptr);
  layoutRows(false);                                                      // no messages yet: that row is out
  gotoTile(SCR_HOME, TC_MAIN, LV_ANIM_OFF);                               // start on the default page
  onTileChange(nullptr);                                                   // header name + which polls to run

  // Dims the data and says why when the server cannot be reached. Not clickable, so a swipe or
  // header tap still works through it.
  g_overlay = lv_obj_create(scr);
  lv_obj_set_size(g_overlay, SCREEN_W, BODY_H);
  lv_obj_set_pos(g_overlay, 0, HEADER_H);
  lv_obj_set_style_bg_color(g_overlay, rgb(0x000000), 0);
  lv_obj_set_style_bg_opa(g_overlay, LV_OPA_70, 0);
  lv_obj_set_style_border_width(g_overlay, 0, 0);
  lv_obj_set_style_radius(g_overlay, 0, 0);
  lv_obj_remove_flag(g_overlay, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_remove_flag(g_overlay, LV_OBJ_FLAG_SCROLLABLE);
  g_overlayLbl = mkLabel(g_overlay, &lv_font_montserrat_24, COL_TEXT);
  lv_obj_center(g_overlayLbl);
  lv_label_set_text(g_overlayLbl, "Connecting...");

  // Panels go above the overlay: a panel left open while the link drops still shows, but every
  // action refuses ("No connection") while the data is stale.
  buildSheet(scr);


  netRequestGames();   // the picker is ready by the time the GM swipes to Game
}

// ---- refresh -----------------------------------------------------------------------------------

static void updateHomeRow(RobotRow& r, const RobotView* v, int totalFlags) {
  if (!v) { lv_obj_add_flag(r.row, LV_OBJ_FLAG_HIDDEN); r.cached = false; return; }
  lv_obj_remove_flag(r.row, LV_OBJ_FLAG_HIDDEN);
  if (r.cached && memcmp(&r.cache, v, sizeof *v) == 0) return;
  r.cache = *v; r.cached = true;

  setBg(r.chip, v->color);
  setText(r.chipLbl, v->name);
  lv_obj_set_style_text_color(r.chipLbl, rgb(v->fg), 0);
  char flag[16];
  snprintf(flag, sizeof flag, "F: %d", v->currentFlag);   // F of F/E/C (FlagEnergyCards = CurrentFlag/Energy/CardCount)
  setText(r.a, flag);
  lv_bar_set_value(r.bar, totalFlags > 0 ? constrain(100 * v->currentFlag / totalFlags, 0, 100) : 0, LV_ANIM_OFF);
  setBg(r.b, v->statusColor);
  setText(r.bLbl, v->status);
}

static void updateConnRow(RobotRow& r, const RobotView* v) {
  if (!v) { lv_obj_add_flag(r.row, LV_OBJ_FLAG_HIDDEN); r.cached = false; return; }
  lv_obj_remove_flag(r.row, LV_OBJ_FLAG_HIDDEN);
  if (r.cached && memcmp(&r.cache, v, sizeof *v) == 0) return;
  r.cache = *v; r.cached = true;

  setBg(r.dot, v->connectColor);
  showCpu(r.b, r.bLbl, v->computer > 0);
  setBg(r.chip, v->color);
  setText(r.chipLbl, v->name);
  lv_obj_set_style_text_color(r.chipLbl, rgb(v->fg), 0);
}

static void updateRobotsRow(RobotRow& r, const RobotView* v) {
  if (!v) { lv_obj_add_flag(r.row, LV_OBJ_FLAG_HIDDEN); r.cached = false; return; }
  lv_obj_remove_flag(r.row, LV_OBJ_FLAG_HIDDEN);
  if (r.cached && memcmp(&r.cache, v, sizeof *v) == 0) return;
  r.cache = *v; r.cached = true;

  setBg(r.chip, v->color);
  setText(r.chipLbl, v->name);
  lv_obj_set_style_text_color(r.chipLbl, rgb(v->fg), 0);

  char loc[24];
  if (v->hasInfo) snprintf(loc, sizeof loc, "R%d C%d %s", v->row, v->col, dirSymbol(v->dir));
  else snprintf(loc, sizeof loc, "--");
  setText(r.a, loc);

  char batt[8];
  if (v->hasInfo && v->battery > 0) snprintf(batt, sizeof batt, "%d%%", v->battery);
  else snprintf(batt, sizeof batt, "--");
  setText(r.bLbl, batt);
  setBg(r.b, v->hasInfo ? batteryColor(v->battery) : 0x303030);
}

// The robot details (right of the Robots page): one block per robot.
static void updateDetails(const Snapshot& s) {
  static char buf[MAX_ROBOTS * 200 + 64];
  int n = 0;
  for (int i = 0; i < s.nRobots; i++) {
    const RobotView& v = s.robots[i];
    char cpu[24] = "";
    if (v.computer > 0) snprintf(cpu, sizeof cpu, "   CPU level %d", v.computer);
    n += snprintf(buf + n, sizeof buf - n,
                  "%s%s\nSeat %d   priority %d   energy %d   cards %d\n%s%s%s\n%s   %s\n\n",
                  v.name, cpu, v.seat, v.priority, v.energy, v.cards,
                  v.operatorName, v.msg[0] ? "   Message: " : "", v.msg, v.connectDesc, v.hostname);
    if (n >= (int)sizeof buf) break;
  }
  setText(g_homeDetail, s.nRobots ? buf : "No robots yet.");
}

// Game screen: text on the main tile (state, turn, who is ready); the buttons that apply on the next tile.
static void updateGame(const Snapshot& s) {
  bool running = s.gamestate != GAMESTATE_NO_GAME;
  char buf[320];

  // State and meaning, plus the server's note when it has one ("- waiting for computer players").
  char tp[40], note[64];
  splitTitle(s.title, tp, sizeof tp, note, sizeof note);
  if (running) snprintf(buf, sizeof buf, "State %d: %s", s.gamestate, stateName(s.gamestate));
  else snprintf(buf, sizeof buf, "No game running");
  setText(g_gmState, buf);
  snprintf(buf, sizeof buf, "%s%s%s", running ? stateLong(s.gamestate) : "", running && note[0] ? "\n" : "", running ? note : "");
  setText(g_gmDesc, buf);

  // Turn (and phase): the header has it too.
  setText(g_gmTurn, running ? tp : "");
  if (running && tp[0]) lv_obj_remove_flag(g_gmTurn, LV_OBJ_FLAG_HIDDEN); else lv_obj_add_flag(g_gmTurn, LV_OBJ_FLAG_HIDDEN);

  // Players ready: only while players are programming.
  char waiting[200] = "";
  int waitingCount = 0;
  if (s.gamestate == 4) {
    for (int i = 0; i < s.nRobots; i++) {
      if (!isWaitingOnProgram(s.robots[i])) continue;
      size_t len = strlen(waiting);
      snprintf(waiting + len, sizeof waiting - len, "%s%s", waitingCount ? ", " : "", s.robots[i].name);
      waitingCount++;
    }
    snprintf(buf, sizeof buf, "%d of %d ready", s.nRobots - waitingCount, s.nRobots);
    setText(g_gmReady, buf);
    snprintf(buf, sizeof buf, "%s%s", waitingCount ? "Waiting on: " : "Everyone is ready.", waiting);
    setText(g_gmWait, buf);
    lv_obj_remove_flag(g_gmReady, LV_OBJ_FLAG_HIDDEN);
    lv_obj_remove_flag(g_gmWait, LV_OBJ_FLAG_HIDDEN);
  } else {
    setText(g_gmReady, "");
    setText(g_gmWait, "");
    lv_obj_add_flag(g_gmReady, LV_OBJ_FLAG_HIDDEN);   // an empty label still takes a line
    lv_obj_add_flag(g_gmWait, LV_OBJ_FLAG_HIDDEN);
  }

  // Buttons tile.
  if (running) lv_obj_remove_flag(g_gmRunning, LV_OBJ_FLAG_HIDDEN); else lv_obj_add_flag(g_gmRunning, LV_OBJ_FLAG_HIDDEN);
  if (running) lv_obj_add_flag(g_gmStopped, LV_OBJ_FLAG_HIDDEN); else lv_obj_remove_flag(g_gmStopped, LV_OBJ_FLAG_HIDDEN);

  // The GM page hides Next State while players pick robots (state 1); Seat picking takes its place.
  bool nextOk = s.gamestate != 1;
  if (nextOk) lv_obj_add_flag(g_btnSetup, LV_OBJ_FLAG_HIDDEN); else lv_obj_remove_flag(g_btnSetup, LV_OBJ_FLAG_HIDDEN);
  if (nextOk) lv_obj_remove_flag(g_btnNext, LV_OBJ_FLAG_HIDDEN); else lv_obj_add_flag(g_btnNext, LV_OBJ_FLAG_HIDDEN);
  setText(g_gmNote, nextOk ? "" : "Players are choosing robots. Next State is not offered now.");
  if (nextOk) lv_obj_add_flag(g_gmNote, LV_OBJ_FLAG_HIDDEN); else lv_obj_remove_flag(g_gmNote, LV_OBJ_FLAG_HIDDEN);
}

// The Setup panel, from the latest state: refreshed while it is open, and by each stepper tap.
static void updateSetup() {
  const Snapshot& s = g_snap;
  // The count defaults to every open position (as the GM page does) and is kept, clamped, when
  // players pick and the number of open positions drops.
  if (g_fillMax != s.openPositions) {
    g_fillCount = g_fillMax < 0 ? s.openPositions : min(g_fillCount, s.openPositions);
    g_fillMax = s.openPositions;
  }

  char b[96];
  snprintf(b, sizeof b, "Seat %d is picking", s.playerToSelect);
  setText(g_setSeat, b);
  snprintf(b, sizeof b, "%d unpicked. Unpicked robots that don't become computers are removed.", s.openPositions);
  setText(g_setHint, b);

  for (int i = 0; i < MAX_BODIES; i++) {
    if (i >= s.nBodies) { lv_obj_add_flag(g_setBody[i], LV_OBJ_FLAG_HIDDEN); continue; }
    lv_obj_remove_flag(g_setBody[i], LV_OBJ_FLAG_HIDDEN);
    setBg(g_setBody[i], s.bodies[i].color);
    setText(g_setBodyLbl[i], s.bodies[i].name);
    lv_obj_set_style_text_color(g_setBodyLbl[i], rgb(s.bodies[i].fg), 0);
  }

  snprintf(b, sizeof b, "%d", g_fillCount);
  setText(g_setCount, b);
  setText(g_setLevel, FILL_LEVELS[g_fillLevel - 1]);
}

// The robot sheet: refreshed from the latest state while it is open.
static void updateSheet() {
  if (!g_sheetRobot) return;
  const RobotView* r = findRobot(g_sheetRobot);
  if (!r) { g_sheetRobot = 0; lv_obj_add_flag(g_sheet, LV_OBJ_FLAG_HIDDEN); return; }

  setBg(g_shChip, r->color);
  setText(g_shChipLbl, r->name);
  lv_obj_set_style_text_color(g_shChipLbl, rgb(r->fg), 0);

  bool conn = isRobotConnected(*r);
  setText(g_shConnLbl, conn ? "Disconnect" : "Connect");
  setBg(g_shConn, conn ? 0xB02020 : 0x1E8A3C);

  bool running = g_snap.gamestate != GAMESTATE_NO_GAME;
  bool sit = effectiveSitOut(*r);
  setText(g_shSitLbl, !running ? "Sit Out (game running only)" : sit ? "Sit Out: ON" : "Sit Out: off");
  setBg(g_shSit, sit && running ? 0xD0B000 : 0x404040);
  lv_obj_set_style_text_color(g_shSitLbl, rgb(sit && running ? 0x000000 : 0xFFFFFF), 0);

  for (int i = 0; i < 6; i++) {
    bool current = r->computer == i;
    setBg(g_shLevel[i], current ? 0x2060C0 : 0x303030);
    lv_obj_set_style_outline_width(g_shLevel[i], current ? 3 : 0, 0);
    lv_obj_set_style_outline_color(g_shLevel[i], rgb(0xFFFFFF), 0);
  }
}

// Messages: the red ones are players' own messages (a message just confirmed stays out for TAP_HOLD_MS,
// until the server clears it); the purple ones are facings to set or clear. Run every refresh, as that
// hold expires on its own.
static int pendingMessages(const Snapshot& s) {
  int n = 0;
  uint32_t now = millis();
  for (int i = 0; i < s.nRobots; i++) {
    if (s.robots[i].msg[0] && now - g_msgTapped[i] >= TAP_HOLD_MS) n++;
    if (wantsDirection(s.robots[i])) n++;
  }
  return n;
}

static void updateMessages(const Snapshot& s) {
  static int lastPending = 0;
  int pending = pendingMessages(s);

  // The Messages row, and the header badge that leads to it.
  layoutRows(pending > 0);
  lv_obj_align(g_hdrState, LV_ALIGN_RIGHT_MID, pending > 0 ? HDR_TP_X_BADGE : HDR_TP_X, 0);
  if (pending > lastPending) {   // a new player message: wake the screen and go to the Messages page
    lv_display_trigger_activity(nullptr);
    gotoTile(SCR_MESSAGES, TC_MAIN);
  }
  lastPending = pending;
  if (pending > 0) {
    char b[8];
    snprintf(b, sizeof b, "!%d", pending);
    setText(g_hdrBadge, b);
    lv_obj_remove_flag(g_hdrBadge, LV_OBJ_FLAG_HIDDEN);
  } else {
    lv_obj_add_flag(g_hdrBadge, LV_OBJ_FLAG_HIDDEN);
  }
  if (!pending) { g_msgKey[0] = '\0'; return; }

  char key[sizeof g_msgKey] = "";
  uint32_t now = millis();
  for (int i = 0; i < s.nRobots; i++) {
    const RobotView& v = s.robots[i];
    size_t len = strlen(key);
    if (v.msg[0] && now - g_msgTapped[i] >= TAP_HOLD_MS) snprintf(key + len, sizeof key - len, "m%d:%s|", v.id, v.msg);
    len = strlen(key);
    if (wantsDirection(v)) snprintf(key + len, sizeof key - len, "d%d:%d:%d|", v.id, v.positionValid, shownFacing(i));
  }
  if (strcmp(key, g_msgKey) == 0) return;   // rebuild only when the set changed (a rebuild between press and release loses the tap)
  strlcpy(g_msgKey, key, sizeof g_msgKey);

  // A player message takes four rows (see below). A facing item is one row like the Home rows: the robot's
  // name chip (same size as everywhere else) and, beside it, the purple button at the same height.
  // Six rows fit without scrolling, so one message plus two facing items do.
  const int btnW = HOME_W - NAME_W - 4;
  auto itemRow = [&](const RobotView& v, int h) {
    lv_obj_t* row = mkBox(g_msgList, HOME_W, h);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
    lv_obj_set_style_pad_column(row, 4, 0);
    lv_obj_t *chip, *lbl;
    mkChip(row, NAME_W, CHIP_H, &lv_font_montserrat_28, &chip, &lbl);
    lv_label_set_long_mode(lbl, LV_LABEL_LONG_MODE_WRAP);
    setBg(chip, v.color);
    lv_label_set_text(lbl, v.name);
    lv_obj_set_style_text_color(lbl, rgb(v.fg), 0);
    return row;
  };
  lv_obj_clean(g_msgList);
  for (int i = 0; i < s.nRobots; i++) {
    const RobotView& v = s.robots[i];
    if (!v.msg[0] || now - g_msgTapped[i] < TAP_HOLD_MS) continue;
    // A player's message: the player button (their name, in their colour) on one row, then the message in
    // red across the full width on the next three rows. Tapping either confirms it.
    lv_obj_t* b = mkButton(g_msgList, HOME_W, CHIP_H, v.color, v.name, &lv_font_montserrat_28, nullptr, v.fg);
    lv_obj_add_event_cb(b, onMsgConfirm, LV_EVENT_CLICKED, (void*)(intptr_t)v.id);
    lv_obj_t* box = mkBox(g_msgList, HOME_W, 3 * CHIP_H + 2 * 2);
    lv_obj_set_style_radius(box, 8, 0);
    setBg(box, 0xC02020);
    lv_obj_set_style_pad_all(box, 10, 0);
    lv_obj_add_flag(box, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_event_cb(box, onMsgConfirm, LV_EVENT_CLICKED, (void*)(intptr_t)v.id);
    lv_obj_t* t = mkLabel(box, &lv_font_montserrat_28, COL_TEXT);
    lv_obj_set_width(t, HOME_W - 20);
    lv_label_set_long_mode(t, LV_LABEL_LONG_MODE_WRAP);
    lv_label_set_text(t, v.msg);
    lv_obj_set_style_text_align(t, LV_TEXT_ALIGN_CENTER, 0);   // centred across the box...
    lv_obj_center(t);                                           // ...and up and down
  }
  for (int i = 0; i < s.nRobots; i++) {
    const RobotView& v = s.robots[i];
    if (!wantsDirection(v)) continue;
    lv_obj_t* row = itemRow(v, CHIP_H);
    int w = btnW;
    if (v.positionValid == 0) {   // the arrow (cycles the facing) beside the Set Direction button
      lv_obj_t* a = mkButton(row, CHIP_H, CHIP_H, 0x800080, dirSymbol(shownFacing(i)), &lv_font_montserrat_28);
      lv_obj_add_event_cb(a, onDirCycle, LV_EVENT_CLICKED, (void*)(intptr_t)i);
      w = btnW - CHIP_H - 4;
    }
    lv_obj_t* b = mkButton(row, w, CHIP_H, 0x800080, v.positionValid == 0 ? "Set Direction" : "Clear Direction", &lv_font_montserrat_20);
    lv_obj_add_event_cb(b, onDirConfirm, LV_EVENT_CLICKED, (void*)(intptr_t)i);
  }
}

static void updateDiag(const LinkStats& l, bool stale) {
  char b[400];
  char dev[32];
  if (g_devPct >= 0) snprintf(dev, sizeof dev, "%d%%%s", g_devPct, g_devCharging ? " charging" : "");
  else snprintf(dev, sizeof dev, "no battery");
  uint32_t age = l.everOk ? (millis() - l.lastOkMs) / 1000 : 0;
  snprintf(b, sizeof b,
           "Wi-Fi   %s  %d dBm\nIP      %s\nServer  %s:%d  %s\nUpdate  %s%lu s ago   %lu ms\nDevice  %s\n"
           "Memory  %u kB heap, %u kB PSRAM\nFirmware  %s",
           l.wifiUp ? l.ssid : "not connected", l.rssi, l.ip[0] ? l.ip : "-",
           SERVER_HOST, SERVER_PORT, l.everOk ? (stale ? "STALE" : "OK") : "not reached",
           stale ? "STALE " : "", (unsigned long)age, (unsigned long)l.rttMs, dev,
           (unsigned)(ESP.getFreeHeap() / 1024), (unsigned)(ESP.getFreePsram() / 1024), FW_VERSION);
  setText(g_diagInfo, b);
}

// Called every 5 s with the battery level (-1 = no battery). A low battery warns once per threshold
// with a longer toast and wakes the screen; it re-arms when the level recovers or the charger is
// plugged in. The percentage is always on the Diagnostics page.
void uiSetDevice(int pct, bool charging) {
  g_devPct = pct;
  g_devCharging = charging;

  static int armed = 2;            // 2 = both warnings armed, 1 = the 10 % one still to come, 0 = both given
  if (pct < 0 || charging || pct > 25) { armed = 2; return; }
  const char* text = nullptr;
  if (pct <= 10 && armed > 0)      { armed = 0; text = "Battery 10%: plug in now"; }
  else if (pct <= 20 && armed > 1) { armed = 1; text = "Battery 20%: charge soon"; }
  if (!text) return;
  toast(text);
  g_toastUntil = millis() + 6000;  // longer than an action's toast
  updateFooter();
  lv_display_trigger_activity(nullptr);
}

// The Messages row sits between Home and Game while a player message waits and is out of the swipe
// order otherwise: the rows after it move up by one row and the tile is hidden. Positions are changed
// only when that flips.
static void layoutRows(bool messages) {
  static int applied = -1;
  if (applied == (int)messages) return;
  applied = messages;
  for (int sc = 0; sc < SCR_COUNT; sc++) {
    int pos = sc - (!messages && sc > SCR_MESSAGES ? 1 : 0);
    for (int c = 0; c < 5; c++) if (g_tile[sc][c]) lv_obj_set_y(g_tile[sc][c], pos * BODY_H);
  }
  lv_obj_t* m = g_tile[SCR_MESSAGES][TC_MAIN];
  if (messages) {
    lv_obj_remove_flag(m, LV_OBJ_FLAG_HIDDEN);
  } else {
    lv_obj_add_flag(m, LV_OBJ_FLAG_HIDDEN);
    lv_obj_set_y(m, 20 * BODY_H);   // well away from the others, which now sit where it was
  }
  // The new positions only take effect at the next layout pass; apply it now, or a tile scrolled to
  // straight after (the Messages page, on a new message) is still read at its old position.
  lv_obj_update_layout(g_tv);
  lv_obj_t* act = lv_tileview_get_tile_active(g_tv);
  if (!act) return;
  if (!messages && act == m) goHome();                       // the last message was confirmed
  else lv_tileview_set_tile(g_tv, act, LV_ANIM_OFF);         // re-scroll to the active tile's new position
}

// While seats are being claimed (state 1) the Standings page is not offered: Home stops letting you
// swipe up to it. Changed only when the state flips; the tile is re-set so the new limit applies at once.
static void limitNavigation(bool setup) {
  static int applied = -1;
  if (applied == (int)setup) return;
  applied = setup;
  // Home: no swipe up to Standings during setup. Connect: a tile to its right (Seat picking) only then.
  ((lv_tileview_tile_t*)g_tileHome)->dir = (lv_dir_t)(LV_DIR_LEFT | LV_DIR_RIGHT | LV_DIR_BOTTOM | (setup ? 0 : LV_DIR_TOP));
  ((lv_tileview_tile_t*)g_tileConnect)->dir = (lv_dir_t)(LV_DIR_LEFT | (setup ? LV_DIR_RIGHT : 0));
  lv_obj_t* act = lv_tileview_get_tile_active(g_tv);
  if (act == g_tileHome || act == g_tileConnect) lv_tileview_set_tile(g_tv, act, LV_ANIM_OFF);   // re-applies the scroll limits
  int row = (int)(intptr_t)lv_obj_get_user_data(act), col = lv_obj_get_x(act) / SCREEN_W;
  if (setup && row == SCR_STANDINGS) goHome();   // was on it when setup began
  if (!setup && row == SCR_GAME && col == TC_SEAT)
    gotoTile(SCR_GAME, TC_BUTTONS);   // setup is over: back to the buttons
}

// The game picker's options, when the list was fetched again.
static void syncGames() {
  GameList list;
  netGetGames(list);
  if (list.version == g_gamesVersion) return;
  g_gamesVersion = list.version;
  uint32_t selected = lv_dropdown_get_selected(g_dd);
  g_games = list;
  if (list.n == 0) { lv_dropdown_set_options(g_dd, "No games found"); return; }
  char opts[MAX_GAMES * 44];
  opts[0] = '\0';
  for (int i = 0; i < list.n; i++) {
    strlcat(opts, list.g[i].desc[0] ? list.g[i].desc : "(unnamed)", sizeof opts);
    if (i < list.n - 1) strlcat(opts, "\n", sizeof opts);
  }
  lv_dropdown_set_options(g_dd, opts);
  // Start on the game the server has loaded, unless the GM has picked another one since.
  int cur = -1;
  for (int i = 0; i < list.n; i++) if (list.current != 0 && list.g[i].id == list.current) cur = i;
  if (!g_ddUserPicked && cur >= 0) lv_dropdown_set_selected(g_dd, (uint32_t)cur);
  else if ((int)selected < list.n) lv_dropdown_set_selected(g_dd, selected);
}

void uiTick() {
  static LinkStats link;
  static uint32_t lastVersion = 0, lastRefresh = 0, lastActionSeq = 0, lastGameState = 255;
  static ActionResult result;

  uint32_t now = millis();
  if (now - lastRefresh < 100) return;   // the data changes about once a second; 10 Hz is plenty
  lastRefresh = now;

  g_have = netGetSnapshot(g_snap);
  netGetLink(link);
  bool stale = !link.everOk || (now - link.lastOkMs > STALE_AFTER_MS);
  g_stale = stale;

  // Toast: result of the last action, and expiry.
  netGetActionResult(result);
  if (result.seq != lastActionSeq) {
    lastActionSeq = result.seq;
    char t[64];
    snprintf(t, sizeof t, "%s: %s", result.label, result.ok ? "done" : "failed");
    toast(t);
  }
  updateFooter();   // also ends a toast when its time is up

  // Next State: armed for a moment after the first tap.
  bool armed = g_nextArmedUntil != 0 && (int32_t)(g_nextArmedUntil - now) > 0;
  setText(g_btnNextLbl, armed ? "Tap again to confirm" : "Next State");
  setBg(g_btnNext, armed ? 0xD0B000 : 0x2060C0);
  lv_obj_set_style_text_color(g_btnNextLbl, rgb(armed ? 0x000000 : 0xFFFFFF), 0);

  syncGames();

  // Header: link dot, state, attention badge, and the overlay when there is nothing fresh to show.
  setBg(g_hdrDot, stale ? 0xE04040 : 0x30D060);
  bool overlayHidden = lv_obj_has_flag(g_overlay, LV_OBJ_FLAG_HIDDEN);
  if (stale && overlayHidden) lv_obj_remove_flag(g_overlay, LV_OBJ_FLAG_HIDDEN);
  else if (!stale && !overlayHidden) lv_obj_add_flag(g_overlay, LV_OBJ_FLAG_HIDDEN);
  if (stale) {
    char o[48];
    if (!link.wifiUp) snprintf(o, sizeof o, "Wi-Fi...");
    else if (!link.everOk) snprintf(o, sizeof o, "Server...");
    else snprintf(o, sizeof o, "No data for %lu s", (unsigned long)((now - link.lastOkMs) / 1000));
    setText(g_overlayLbl, o);
  }

  if (g_have) {
    bool changed = g_snap.version != lastVersion;
    if (changed) {
      lastVersion = g_snap.version;
      // Header: the turn and phase while a game runs (the state itself is on the Game page).
      char tp[40], note[64];
      splitTitle(g_snap.title, tp, sizeof tp, note, sizeof note);
      setText(g_hdrState, g_snap.gamestate == GAMESTATE_NO_GAME ? "" : tp);

      for (int i = 0; i < MAX_ROBOTS; i++) {
        const RobotView* v = i < g_snap.nRobots ? &g_snap.robots[i] : nullptr;
        updateHomeRow(g_home[i], v, g_snap.totalFlags);
        updateRobotsRow(g_robots[i], v);
        updateConnRow(g_conn[i], v);
      }
      updateDetails(g_snap);
      updateGame(g_snap);
      updateFooter();

      // Seats are being claimed: open Setup once on entering state 1; close it when the state moves on.
      if (g_snap.gamestate == 1 && lastGameState != 1) {
        g_fillMax = -1;
        gotoTile(SCR_GAME, TC_SEAT);   // the Seat picking tile
        lv_display_trigger_activity(nullptr);   // wake the screen for it
      }
      if (g_snap.gamestate != 1) g_fillMax = -1;
      limitNavigation(g_snap.gamestate == 1);

      // A game just stopped: show the final standings (not on the first data after boot, when
      // lastGameState is still 255), wake the screen, and refresh the picker's list (the GM may have
      // added a game).
      if (g_snap.gamestate == GAMESTATE_NO_GAME && lastGameState != GAMESTATE_NO_GAME) {
        if (lastGameState != 255) {
          gotoTile(SCR_STANDINGS, TC_MAIN);
          onTileChange(nullptr);   // start the standings fetch now rather than at the end of the scroll
          lv_display_trigger_activity(nullptr);
        }
        g_ddUserPicked = false;   // the next picker defaults to the game just played
        netRequestGames();
      }
      lastGameState = g_snap.gamestate;
    }
    if (g_screen == SCR_GAME && g_col == TC_SEAT) updateSetup();
    updateMessages(g_snap);   // every refresh: the Messages row, the badge and the confirm-hold timer
    if (g_sheetRobot) updateSheet();   // also each refresh: a Sit Out tap is shown until the server catches up
  }
  if (g_screen == SCR_STANDINGS) updateStandings();   // cheap: only redraws when the data changed
  if (g_screen == SCR_BOARD) updateBoard();
  if (g_diagDetailOpen) updateTiming();
  updateDiag(link, stale);   // age and memory tick every refresh, so it never goes stale on screen
}
