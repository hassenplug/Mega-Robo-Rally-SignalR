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

#ifndef FW_VERSION
#define FW_VERSION "0.2.0-m2"
#endif
#include "config.h"   // SERVER_HOST / SERVER_PORT / STALE_AFTER_MS

// ---- layout ------------------------------------------------------------------------------------
static const int SCREEN_W = 410, SCREEN_H = 502;
static const int HEADER_H = 40;
static const int BODY_H   = SCREEN_H - HEADER_H;
static const int ROW_H    = 54;                  // robot rows; six fit under the title
// The glass has large rounded corners, so content stays PAD px in from the sides and PAD_BOT px up
// from the bottom (text near a corner was clipped before).
static const int PAD      = 28;
static const int PAD_TOP  = 6;
static const int PAD_BOT  = 28;
static const int INNER_W  = SCREEN_W - 2 * PAD;
static const int PANEL_PAD = 24;                 // panels (messages, robot sheet)
static const int PANEL_W   = SCREEN_W - 2 * PANEL_PAD;

enum ScreenId { SCR_HOME, SCR_ROBOTS, SCR_GAME, SCR_STANDINGS, SCR_DIAG, SCR_COUNT };
static const char* SCREEN_NAMES[SCR_COUNT] = {"Home", "Robots", "Game", "Standings", "Diagnostics"};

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
static lv_obj_t *g_title, *g_homeDetail, *g_robotsDetail, *g_diagInfo, *g_diagDetail;
static lv_obj_t *g_gmTitle, *g_gmReady, *g_gmRunning, *g_gmStopped, *g_gmNote, *g_gameDetail;
static lv_obj_t *g_btnNext, *g_btnNextLbl, *g_dd;
static lv_obj_t *g_toast, *g_toastLbl;
static lv_obj_t *g_msgPanel, *g_msgList;
static lv_obj_t *g_sheet, *g_shChip, *g_shChipLbl, *g_shConn, *g_shConnLbl, *g_shSit, *g_shSitLbl;
static lv_obj_t *g_shLevel[6];

static int  g_screen = 0;                 // the active column
static int  g_devPct = -1;
static bool g_devCharging = false;
static bool g_stale = true;               // no fresh data: actions are refused
static Snapshot g_snap;                   // latest state, also read by the event handlers
static bool g_have = false;
static GameList g_games;
static uint32_t g_gamesVersion = 0;

static uint32_t g_toastUntil = 0;
static uint32_t g_nextArmedUntil = 0;
static int      g_sheetRobot = 0;         // RobotID shown in the robot sheet; 0 = closed
static struct { int id = 0; bool on = false; uint32_t t = 0; } g_sitTap;   // last Sit Out tap
static uint32_t g_msgTapped[MAX_ROBOTS + 1];   // millis() of the last confirm per robot slot
static char g_msgKey[400];

struct RobotRow {                         // one row on Home or Robots
  lv_obj_t *row = nullptr, *dot = nullptr, *chip = nullptr, *chipLbl = nullptr;
  lv_obj_t *a = nullptr, *b = nullptr, *bar = nullptr, *bLbl = nullptr;  // Home: a=fec label, b=status chip; Robots: a=location, b=battery chip
  RobotView cache;
  bool cached = false;
};
static RobotRow g_home[MAX_ROBOTS], g_robots[MAX_ROBOTS];

struct StandRow {                         // one row on Standings
  lv_obj_t *row = nullptr, *place = nullptr, *chip = nullptr, *chipLbl = nullptr, *flags = nullptr;
};
static StandRow g_stand[MAX_ROBOTS];
static lv_obj_t *g_standSub;
static Standings g_standData;
static uint32_t g_standVersion = 0;       // 0 = nothing drawn yet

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

// A scrolling column for a detail tile: drag up to scroll; at the top, a drag down chains to the
// tileview and goes back to the summary.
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

static void toast(const char* text) {
  setText(g_toastLbl, text);
  lv_obj_remove_flag(g_toast, LV_OBJ_FLAG_HIDDEN);
  g_toastUntil = millis() + TOAST_MS;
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

// ---- event handlers: navigation and panels -----------------------------------------------------

static void goHome() { lv_tileview_set_tile_by_index(g_tv, 0, 0, LV_ANIM_ON); }
static void onHeaderClick(lv_event_t*) { goHome(); }

// A swipe left on the last screen's summary wraps round to Home. The tileview cannot scroll that way
// (no tile to the right), so the swipe arrives as a gesture; gestures bubble up to the screen object.
static void onScreenGesture(lv_event_t*) {
  if (lv_indev_get_gesture_dir(lv_indev_active()) != LV_DIR_LEFT) return;
  if (!lv_obj_has_flag(g_msgPanel, LV_OBJ_FLAG_HIDDEN) || !lv_obj_has_flag(g_sheet, LV_OBJ_FLAG_HIDDEN)) return;
  lv_obj_t* t = lv_tileview_get_tile_active(g_tv);
  if (lv_obj_get_x(t) / SCREEN_W == SCR_COUNT - 1 && lv_obj_get_y(t) == 0) goHome();
}

static void onTileChange(lv_event_t*) {
  lv_obj_t* t = lv_tileview_get_tile_active(g_tv);
  g_screen = lv_obj_get_x(t) / SCREEN_W;
  if (g_screen < 0 || g_screen >= SCR_COUNT) g_screen = 0;
  setText(g_hdrName, SCREEN_NAMES[g_screen]);
  netWantRobotInfo(g_screen == SCR_ROBOTS);                          // location/battery only while shown
  netWantStandings(g_screen == SCR_STANDINGS);                       // ranking only while shown
  if (g_screen == SCR_GAME && g_snap.gamestate == GAMESTATE_NO_GAME) netRequestGames();   // refresh the picker
}

static void openMessages(lv_event_t*) { g_msgKey[0] = '\0'; lv_obj_remove_flag(g_msgPanel, LV_OBJ_FLAG_HIDDEN); }
static void closeMessages(lv_event_t*) { lv_obj_add_flag(g_msgPanel, LV_OBJ_FLAG_HIDDEN); }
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

static void buildRobotRow(lv_obj_t* parent, RobotRow& r, bool homeStyle) {
  r.row = mkRow(parent);
  r.dot = mkDot(r.row, 14);
  mkChip(r.row, 112, 42, &lv_font_montserrat_18, &r.chip, &r.chipLbl);
  if (homeStyle) {
    lv_obj_t* mid = mkBox(r.row, 88, 44);
    lv_obj_set_flex_flow(mid, LV_FLEX_FLOW_COLUMN);
    lv_obj_set_flex_align(mid, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_START);
    lv_obj_set_style_pad_row(mid, 4, 0);
    r.a = mkLabel(mid, &lv_font_montserrat_18, COL_TEXT);
    r.bar = lv_bar_create(mid);
    lv_obj_set_size(r.bar, 80, 6);
    lv_bar_set_range(r.bar, 0, 100);
    lv_obj_set_style_bg_color(r.bar, rgb(0x404040), 0);
    lv_obj_set_style_bg_color(r.bar, rgb(0x8FD18F), LV_PART_INDICATOR);
    mkChip(r.row, 108, 42, &lv_font_montserrat_16, &r.b, &r.bLbl);
    lv_obj_set_style_text_color(r.bLbl, rgb(0x000000), 0);
  } else {
    r.a = mkLabel(r.row, &lv_font_montserrat_20, COL_TEXT);
    lv_obj_set_width(r.a, 112);
    mkChip(r.row, 80, 42, &lv_font_montserrat_22, &r.b, &r.bLbl);
    lv_obj_set_style_text_color(r.bLbl, rgb(0x000000), 0);
  }
}

static void buildHome(lv_obj_t* summary, lv_obj_t* detail) {
  padTile(summary);
  lv_obj_set_flex_flow(summary, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(summary, 4, 0);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);   // the tileview scrolls, not the tile

  g_title = mkLabel(summary, &lv_font_montserrat_22, COL_TEXT);
  lv_obj_set_width(g_title, INNER_W);
  lv_obj_set_height(g_title, 52);
  lv_label_set_long_mode(g_title, LV_LABEL_LONG_MODE_DOTS);
  lv_label_set_text(g_title, "Waiting for server...");
  for (int i = 0; i < MAX_ROBOTS; i++) buildRobotRow(summary, g_home[i], true);

  lv_obj_t* col = mkDetail(detail);
  mkCard(col, &g_homeDetail);
}

static void buildGame(lv_obj_t* summary, lv_obj_t* detail) {
  padTile(summary);
  lv_obj_set_flex_flow(summary, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(summary, 8, 0);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);
  const int w = INNER_W;

  g_gmTitle = mkLabel(summary, &lv_font_montserrat_20, COL_DIM);
  lv_obj_set_width(g_gmTitle, w);
  lv_label_set_long_mode(g_gmTitle, LV_LABEL_LONG_MODE_DOTS);
  g_gmReady = mkLabel(summary, &lv_font_montserrat_22, rgb(0x80FF80));
  lv_label_set_text(g_gmReady, "");

  // A game is running: Next State (tap, then tap again) and End Game (hold).
  g_gmRunning = mkBox(summary, w, 230);
  lv_obj_set_flex_flow(g_gmRunning, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(g_gmRunning, 14, 0);
  g_btnNext = mkButton(g_gmRunning, w, 84, 0x2060C0, "Next State", &lv_font_montserrat_28, &g_btnNextLbl);
  lv_obj_add_event_cb(g_btnNext, onNextState, LV_EVENT_CLICKED, nullptr);
  lv_obj_t* endBtn = mkButton(g_gmRunning, w, 84, 0xB02020, "End Game (hold)", &lv_font_montserrat_28);
  lv_obj_add_event_cb(endBtn, onEndGame, LV_EVENT_LONG_PRESSED, nullptr);
  lv_obj_add_event_cb(endBtn, onHoldHint, LV_EVENT_SHORT_CLICKED, nullptr);
  g_gmNote = mkLabel(g_gmRunning, &lv_font_montserrat_16, COL_DIM);
  lv_obj_set_width(g_gmNote, w);
  lv_label_set_long_mode(g_gmNote, LV_LABEL_LONG_MODE_WRAP);
  lv_label_set_text(g_gmNote, "");

  // No game: pick one and start it (hold).
  g_gmStopped = mkBox(summary, w, 230);
  lv_obj_set_flex_flow(g_gmStopped, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(g_gmStopped, 14, 0);
  g_dd = lv_dropdown_create(g_gmStopped);
  lv_obj_set_width(g_dd, w);
  lv_obj_set_style_text_font(g_dd, &lv_font_montserrat_22, 0);
  lv_obj_set_style_text_color(g_dd, rgb(0x000000), 0);
  lv_dropdown_set_options(g_dd, "Loading games...");
  lv_obj_add_event_cb(g_dd, onDropdownOpen, LV_EVENT_READY, nullptr);
  lv_obj_t* startBtn = mkButton(g_gmStopped, w, 84, 0x1E8A3C, "Start (hold)", &lv_font_montserrat_28);
  lv_obj_add_event_cb(startBtn, onStartGame, LV_EVENT_LONG_PRESSED, nullptr);
  lv_obj_add_event_cb(startBtn, onHoldHint, LV_EVENT_SHORT_CLICKED, nullptr);
  lv_obj_add_flag(g_gmStopped, LV_OBJ_FLAG_HIDDEN);

  lv_obj_t* col = mkDetail(detail);
  mkCard(col, &g_gameDetail);
}

static void buildRobots(lv_obj_t* summary, lv_obj_t* detail) {
  padTile(summary);
  lv_obj_set_flex_flow(summary, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(summary, 4, 0);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);

  lv_obj_t* head = mkBox(summary, INNER_W, 52);
  lv_obj_set_flex_flow(head, LV_FLEX_FLOW_ROW);
  lv_obj_set_flex_align(head, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_t* conn = mkButton(head, 168, 46, 0x1E8A3C, "Connect all", &lv_font_montserrat_18);
  lv_obj_add_event_cb(conn, onConnectAll, LV_EVENT_CLICKED, nullptr);
  lv_obj_t* disc = mkButton(head, 180, 46, 0xB02020, "Disconnect all (hold)", &lv_font_montserrat_16);
  lv_obj_add_event_cb(disc, onDisconnectAll, LV_EVENT_LONG_PRESSED, nullptr);
  lv_obj_add_event_cb(disc, onHoldHint, LV_EVENT_SHORT_CLICKED, nullptr);

  for (int i = 0; i < MAX_ROBOTS; i++) {
    buildRobotRow(summary, g_robots[i], false);
    lv_obj_add_event_cb(g_robots[i].row, onRobotRow, LV_EVENT_CLICKED, (void*)(intptr_t)i);
  }

  lv_obj_t* col = mkDetail(detail);
  mkCard(col, &g_robotsDetail);
}

// Standings: place, robot, flags touched. No detail level (the tile has no tile below it).
static void buildStandings(lv_obj_t* summary) {
  padTile(summary);
  lv_obj_set_flex_flow(summary, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(summary, 4, 0);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);

  // No heading of its own: the header already says "Standings".
  g_standSub = mkLabel(summary, &lv_font_montserrat_18, COL_DIM);
  lv_obj_set_width(g_standSub, INNER_W);
  lv_label_set_long_mode(g_standSub, LV_LABEL_LONG_MODE_DOTS);
  lv_label_set_text(g_standSub, "Loading...");

  for (int i = 0; i < MAX_ROBOTS; i++) {
    StandRow& s = g_stand[i];
    s.row = mkRow(summary);
    s.place = mkLabel(s.row, &lv_font_montserrat_28, COL_TEXT);
    lv_obj_set_width(s.place, 34);
    mkChip(s.row, 170, 42, &lv_font_montserrat_20, &s.chip, &s.chipLbl);
    s.flags = mkLabel(s.row, &lv_font_montserrat_32, COL_TEXT);
    lv_obj_set_width(s.flags, 96);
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
  setText(g_standSub, sub);

  for (int i = 0; i < MAX_ROBOTS; i++) {
    StandRow& r = g_stand[i];
    if (i >= s.n) { lv_obj_add_flag(r.row, LV_OBJ_FLAG_HIDDEN); continue; }
    const StandingRow& v = s.rows[i];
    lv_obj_remove_flag(r.row, LV_OBJ_FLAG_HIDDEN);
    char t[40];
    snprintf(t, sizeof t, "%d", v.place);
    setText(r.place, t);
    setBg(r.chip, v.color);
    snprintf(t, sizeof t, v.computer > 0 ? "%s (CPU)" : "%s", v.name);
    setText(r.chipLbl, t);
    lv_obj_set_style_text_color(r.chipLbl, rgb(v.fg), 0);
    snprintf(t, sizeof t, "%d", v.flags);
    setText(r.flags, t);
  }
}

static void buildDiag(lv_obj_t* summary, lv_obj_t* detail) {
  padTile(summary);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);
  g_diagInfo = mkLabel(summary, &lv_font_montserrat_18, COL_TEXT);
  lv_obj_set_width(g_diagInfo, INNER_W);
  lv_label_set_long_mode(g_diagInfo, LV_LABEL_LONG_MODE_WRAP);
  lv_obj_set_style_text_line_space(g_diagInfo, 8, 0);

  lv_obj_t* col = mkDetail(detail);
  mkCard(col, &g_diagDetail);
  lv_label_set_text(g_diagDetail, "Robot message timing and settings arrive in a later version.");
}

static void buildHeader(lv_obj_t* scr) {
  g_header = mkBox(scr, SCREEN_W, HEADER_H);
  lv_obj_set_pos(g_header, 0, 0);
  setBg(g_header, 0x101010);
  lv_obj_add_flag(g_header, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_add_event_cb(g_header, onHeaderClick, LV_EVENT_CLICKED, nullptr);

  g_hdrName = mkLabel(g_header, &lv_font_montserrat_20, COL_TEXT);
  lv_obj_align(g_hdrName, LV_ALIGN_LEFT_MID, 68, 0);   // the top corners cut off ~55 px at this height
  lv_label_set_text(g_hdrName, SCREEN_NAMES[0]);

  g_hdrState = mkLabel(g_header, &lv_font_montserrat_16, COL_DIM);
  lv_obj_align(g_hdrState, LV_ALIGN_CENTER, 36, 0);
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

static void buildMessagesPanel(lv_obj_t* scr) {
  g_msgPanel = mkPanel(scr);
  lv_obj_t* head = mkBox(g_msgPanel, PANEL_W, 52);
  lv_obj_set_flex_flow(head, LV_FLEX_FLOW_ROW);
  lv_obj_set_flex_align(head, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
  lv_obj_t* t = mkLabel(head, &lv_font_montserrat_24, COL_TEXT);
  lv_label_set_text(t, "Player messages");
  lv_obj_t* close = mkButton(head, 110, 48, 0x404040, "Close", &lv_font_montserrat_20);
  lv_obj_add_event_cb(close, closeMessages, LV_EVENT_CLICKED, nullptr);

  g_msgList = mkBox(g_msgPanel, PANEL_W, BODY_H - 10 - PAD_BOT - 52 - 10);
  lv_obj_set_flex_flow(g_msgList, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(g_msgList, 10, 0);
  lv_obj_add_flag(g_msgList, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_set_scrollbar_mode(g_msgList, LV_SCROLLBAR_MODE_OFF);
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

  g_tv = lv_tileview_create(scr);
  lv_obj_set_size(g_tv, SCREEN_W, BODY_H);
  lv_obj_set_pos(g_tv, 0, HEADER_H);
  lv_obj_set_style_bg_color(g_tv, COL_BG, 0);
  lv_obj_set_scrollbar_mode(g_tv, LV_SCROLLBAR_MODE_OFF);

  lv_obj_t* summary[SCR_COUNT];
  lv_obj_t* detail[SCR_COUNT];
  for (int i = 0; i < SCR_COUNT; i++) {
    bool hasDetail = i != SCR_STANDINGS;   // Standings is a single level
    int dirs = (hasDetail ? LV_DIR_BOTTOM : 0) | (i > 0 ? LV_DIR_LEFT : 0) | (i < SCR_COUNT - 1 ? LV_DIR_RIGHT : 0);
    summary[i] = lv_tileview_add_tile(g_tv, i, 0, (lv_dir_t)dirs);
    detail[i]  = hasDetail ? lv_tileview_add_tile(g_tv, i, 1, LV_DIR_TOP) : nullptr;
  }
  buildHome(summary[SCR_HOME], detail[SCR_HOME]);
  buildRobots(summary[SCR_ROBOTS], detail[SCR_ROBOTS]);
  buildGame(summary[SCR_GAME], detail[SCR_GAME]);
  buildStandings(summary[SCR_STANDINGS]);
  buildDiag(summary[SCR_DIAG], detail[SCR_DIAG]);
  lv_obj_add_event_cb(g_tv, onTileChange, LV_EVENT_VALUE_CHANGED, nullptr);
  lv_obj_add_event_cb(scr, onScreenGesture, LV_EVENT_GESTURE, nullptr);   // wrap-around from the last screen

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
  buildMessagesPanel(scr);
  buildSheet(scr);

  g_toast = lv_obj_create(lv_layer_top());
  lv_obj_set_size(g_toast, 300, 46);
  lv_obj_align(g_toast, LV_ALIGN_BOTTOM_MID, 0, -24);
  setBg(g_toast, 0x383838);
  lv_obj_set_style_border_width(g_toast, 0, 0);
  lv_obj_set_style_radius(g_toast, 12, 0);
  lv_obj_set_style_pad_all(g_toast, 0, 0);
  lv_obj_remove_flag(g_toast, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_remove_flag(g_toast, LV_OBJ_FLAG_SCROLLABLE);
  g_toastLbl = mkLabel(g_toast, &lv_font_montserrat_20, COL_TEXT);
  lv_label_set_long_mode(g_toastLbl, LV_LABEL_LONG_MODE_DOTS);
  lv_obj_set_width(g_toastLbl, 320);
  lv_obj_set_style_text_align(g_toastLbl, LV_TEXT_ALIGN_CENTER, 0);
  lv_obj_center(g_toastLbl);
  lv_label_set_text(g_toastLbl, "");
  lv_obj_add_flag(g_toast, LV_OBJ_FLAG_HIDDEN);

  netRequestGames();   // the picker is ready by the time the GM swipes to Game
}

// ---- refresh -----------------------------------------------------------------------------------

static void updateHomeRow(RobotRow& r, const RobotView* v, int totalFlags) {
  if (!v) { lv_obj_add_flag(r.row, LV_OBJ_FLAG_HIDDEN); r.cached = false; return; }
  lv_obj_remove_flag(r.row, LV_OBJ_FLAG_HIDDEN);
  if (r.cached && memcmp(&r.cache, v, sizeof *v) == 0) return;
  r.cache = *v; r.cached = true;

  setBg(r.dot, v->connectColor);
  setBg(r.chip, v->color);
  char name[40];
  snprintf(name, sizeof name, v->computer > 0 ? "%s (CPU)" : "%s", v->name);
  setText(r.chipLbl, name);
  lv_obj_set_style_text_color(r.chipLbl, rgb(v->fg), 0);
  setText(r.a, v->fec);
  lv_bar_set_value(r.bar, totalFlags > 0 ? constrain(100 * v->currentFlag / totalFlags, 0, 100) : 0, LV_ANIM_OFF);
  setBg(r.b, v->statusColor);
  setText(r.bLbl, v->status);
}

static void updateRobotsRow(RobotRow& r, const RobotView* v) {
  if (!v) { lv_obj_add_flag(r.row, LV_OBJ_FLAG_HIDDEN); r.cached = false; return; }
  lv_obj_remove_flag(r.row, LV_OBJ_FLAG_HIDDEN);
  if (r.cached && memcmp(&r.cache, v, sizeof *v) == 0) return;
  r.cache = *v; r.cached = true;

  setBg(r.dot, v->connectColor);
  setBg(r.chip, v->color);
  char name[40];
  snprintf(name, sizeof name, v->computer > 0 ? "%s (CPU)" : "%s", v->name);
  setText(r.chipLbl, name);
  lv_obj_set_style_text_color(r.chipLbl, rgb(v->fg), 0);

  char loc[24];
  if (v->hasInfo) snprintf(loc, sizeof loc, "R%d C%d  %s", v->row, v->col, dirSymbol(v->dir));
  else snprintf(loc, sizeof loc, "--");
  setText(r.a, loc);

  char batt[8];
  if (v->hasInfo && v->battery > 0) snprintf(batt, sizeof batt, "%d%%", v->battery);
  else snprintf(batt, sizeof batt, "--");
  setText(r.bLbl, batt);
  setBg(r.b, v->hasInfo ? batteryColor(v->battery) : 0x303030);
}

static void updateDetails(const Snapshot& s) {
  // Home detail: one block per robot.
  static char buf[MAX_ROBOTS * 160 + 64];
  int n = 0;
  for (int i = 0; i < s.nRobots; i++) {
    const RobotView& v = s.robots[i];
    n += snprintf(buf + n, sizeof buf - n,
                  "%s%s\nSeat %d   priority %d   energy %d   cards %d\n%s%s%s\n\n",
                  v.name, v.computer > 0 ? "  (CPU)" : "", v.seat, v.priority, v.energy, v.cards,
                  v.operatorName, v.msg[0] ? "   Message: " : "", v.msg);
    if (n >= (int)sizeof buf) break;
  }
  setText(g_homeDetail, s.nRobots ? buf : "No robots yet.");

  // Robots detail: connection state and base hostname per robot.
  n = 0;
  for (int i = 0; i < s.nRobots; i++) {
    const RobotView& v = s.robots[i];
    n += snprintf(buf + n, sizeof buf - n, "%s\n%s   %s\n\n", v.name, v.connectDesc, v.hostname);
    if (n >= (int)sizeof buf) break;
  }
  setText(g_robotsDetail, s.nRobots ? buf : "No robots yet.");
}

// Game screen: the game's message, who it waits on, and which buttons apply (the state is in the header).
static void updateGame(const Snapshot& s) {
  bool running = s.gamestate != GAMESTATE_NO_GAME;
  char buf[320];

  setText(g_gmTitle, running ? s.title : "Pick a game and start it");

  // Waiting on: only while players are programming.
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
  } else {
    setText(g_gmReady, "");
  }

  if (running) lv_obj_remove_flag(g_gmRunning, LV_OBJ_FLAG_HIDDEN); else lv_obj_add_flag(g_gmRunning, LV_OBJ_FLAG_HIDDEN);
  if (running) lv_obj_add_flag(g_gmStopped, LV_OBJ_FLAG_HIDDEN); else lv_obj_remove_flag(g_gmStopped, LV_OBJ_FLAG_HIDDEN);

  // The GM page hides Next State while players pick robots (state 1).
  bool nextOk = s.gamestate != 1;
  if (nextOk) lv_obj_remove_flag(g_btnNext, LV_OBJ_FLAG_HIDDEN); else lv_obj_add_flag(g_btnNext, LV_OBJ_FLAG_HIDDEN);
  setText(g_gmNote, nextOk ? "" : "Players are choosing robots. Next State is not offered now.");

  // Detail.
  const char* what = stateLong(s.gamestate);
  if (s.gamestate == 4)
    snprintf(buf, sizeof buf, "%s\n\n%s%s", what, waitingCount ? "Waiting on: " : "Everyone is ready.", waiting);
  else if (s.gamestate == 1)
    snprintf(buf, sizeof buf, "%s\n\nSeat and robot picking is done on the players' devices.", what);
  else
    snprintf(buf, sizeof buf, "%s\n\nNot waiting on any player.", what);
  setText(g_gameDetail, buf);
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

// The Player messages panel: one tappable row per pending message; tapping confirms it.
static void updateMessages(const Snapshot& s) {
  char key[sizeof g_msgKey] = "";
  int shown = 0;
  uint32_t now = millis();
  for (int i = 0; i < s.nRobots; i++) {
    const RobotView& v = s.robots[i];
    if (!v.msg[0] || now - g_msgTapped[i] < TAP_HOLD_MS) continue;
    size_t len = strlen(key);
    snprintf(key + len, sizeof key - len, "%d:%s|", v.id, v.msg);
    shown++;
  }
  if (strcmp(key, g_msgKey) == 0) return;   // rebuild only when the set changed (a rebuild between press and release loses the tap)
  strlcpy(g_msgKey, key, sizeof g_msgKey);

  lv_obj_clean(g_msgList);
  for (int i = 0; i < s.nRobots; i++) {
    const RobotView& v = s.robots[i];
    if (!v.msg[0] || now - g_msgTapped[i] < TAP_HOLD_MS) continue;
    char text[140];
    snprintf(text, sizeof text, "%s: %s", v.name, v.msg);
    lv_obj_t* b = mkButton(g_msgList, PANEL_W, 76, 0x2060C0, text, &lv_font_montserrat_20);
    lv_obj_add_event_cb(b, onMsgConfirm, LV_EVENT_CLICKED, (void*)(intptr_t)v.id);
  }
  if (!shown) {
    lv_obj_t* none = mkLabel(g_msgList, &lv_font_montserrat_20, COL_DIM);
    lv_label_set_text(none, "No messages.");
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

void uiSetDevice(int pct, bool charging) { g_devPct = pct; g_devCharging = charging; }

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
  if ((int)selected < list.n) lv_dropdown_set_selected(g_dd, selected);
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
  if (!lv_obj_has_flag(g_toast, LV_OBJ_FLAG_HIDDEN) && (int32_t)(now - g_toastUntil) > 0) lv_obj_add_flag(g_toast, LV_OBJ_FLAG_HIDDEN);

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
      char st[32];
      if (g_snap.gamestate == GAMESTATE_NO_GAME) snprintf(st, sizeof st, "%s", stateName(g_snap.gamestate));
      else snprintf(st, sizeof st, "S%d %s", g_snap.gamestate, stateName(g_snap.gamestate));
      setText(g_hdrState, st);

      int attention = 0;
      for (int i = 0; i < g_snap.nRobots; i++) if (g_snap.robots[i].msg[0]) attention++;
      if (attention > 0) {
        char b[8];
        snprintf(b, sizeof b, "!%d", attention);
        setText(g_hdrBadge, b);
        lv_obj_remove_flag(g_hdrBadge, LV_OBJ_FLAG_HIDDEN);
      } else {
        lv_obj_add_flag(g_hdrBadge, LV_OBJ_FLAG_HIDDEN);
        if (!lv_obj_has_flag(g_msgPanel, LV_OBJ_FLAG_HIDDEN)) lv_obj_add_flag(g_msgPanel, LV_OBJ_FLAG_HIDDEN);   // nothing left to confirm
      }

      setText(g_title, g_snap.title);
      for (int i = 0; i < MAX_ROBOTS; i++) {
        const RobotView* v = i < g_snap.nRobots ? &g_snap.robots[i] : nullptr;
        updateHomeRow(g_home[i], v, g_snap.totalFlags);
        updateRobotsRow(g_robots[i], v);
      }
      updateDetails(g_snap);
      updateGame(g_snap);

      // A game just stopped: the picker needs a fresh list (the GM may have added one).
      if (g_snap.gamestate == GAMESTATE_NO_GAME && lastGameState != GAMESTATE_NO_GAME) netRequestGames();
      lastGameState = g_snap.gamestate;
    }
    if (!lv_obj_has_flag(g_msgPanel, LV_OBJ_FLAG_HIDDEN)) updateMessages(g_snap);
    if (g_sheetRobot) updateSheet();   // also each refresh: a Sit Out tap is shown until the server catches up
  }
  if (g_screen == SCR_STANDINGS) updateStandings();   // cheap: only redraws when the data changed
  updateDiag(link, stale);   // age and memory tick every refresh, so it never goes stale on screen
}
