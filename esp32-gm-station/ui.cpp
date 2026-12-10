// GM station UI (LVGL 9.3), portrait 410 x 502.
//
//   header (40 px):  screen name | game state | attention badge, link dot.  Tap = Home.
//   tile grid:       one column per screen; row 0 = summary, row 1 = detail.
//                    swipe left/right = next screen, drag up = detail, drag down = back.
//
// Version M1 (read-only): Home, Robots, Diagnostics. Game, Setup, Results and Board come later
// (documents/GM_STATION_DESIGN.md section 11).
#include "ui.h"

#include <Arduino.h>
#include <lvgl.h>

#include "model.h"
#include "net.h"

#ifndef FW_VERSION
#define FW_VERSION "0.1.0-m1"
#endif
#include "config.h"   // SERVER_HOST / SERVER_PORT / STALE_AFTER_MS

// ---- layout ------------------------------------------------------------------------------------
static const int SCREEN_W = 410, SCREEN_H = 502;
static const int HEADER_H = 40;
static const int BODY_H   = SCREEN_H - HEADER_H;
static const int ROW_H    = 58;                  // robot rows; six fit under the title
static const int PAD      = 6;

enum ScreenId { SCR_HOME, SCR_ROBOTS, SCR_DIAG, SCR_COUNT };
static const char* SCREEN_NAMES[SCR_COUNT] = {"Home", "Robots", "Diagnostics"};

static const lv_color_t COL_BG    = lv_color_hex(0x000000);
static const lv_color_t COL_TEXT  = lv_color_hex(0xFFFFFF);
static const lv_color_t COL_DIM   = lv_color_hex(0x909090);

// ---- widget state ------------------------------------------------------------------------------
static lv_obj_t *g_tv, *g_header, *g_hdrName, *g_hdrState, *g_hdrBadge, *g_hdrDot, *g_overlay, *g_overlayLbl;
static lv_obj_t *g_title, *g_homeDetail, *g_robotsDetail, *g_diagInfo, *g_diagDetail;
static int g_screen = 0;                 // the active column
static int g_devPct = -1;
static bool g_devCharging = false;

struct RobotRow {                        // one row on Home or Robots
  lv_obj_t *row = nullptr, *dot = nullptr, *chip = nullptr, *chipLbl = nullptr;
  lv_obj_t *a = nullptr, *b = nullptr, *bar = nullptr, *bLbl = nullptr;  // Home: a=fec label, b=status chip; Robots: a=location, b=battery chip
  RobotView cache;
  bool cached = false;
};
static RobotRow g_home[MAX_ROBOTS], g_robots[MAX_ROBOTS];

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

static void setBg(lv_obj_t* o, uint32_t color) {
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

static lv_obj_t* mkRow(lv_obj_t* parent) {
  lv_obj_t* r = mkBox(parent, SCREEN_W - 2 * PAD, ROW_H);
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
  lv_obj_set_style_pad_all(c, PAD, 0);
  lv_obj_set_style_pad_row(c, 8, 0);
  lv_obj_set_flex_flow(c, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_scrollbar_mode(c, LV_SCROLLBAR_MODE_OFF);
  return c;
}

static lv_obj_t* mkCard(lv_obj_t* parent, lv_obj_t** label) {
  lv_obj_t* card = lv_obj_create(parent);
  lv_obj_set_width(card, SCREEN_W - 2 * PAD);
  lv_obj_set_height(card, LV_SIZE_CONTENT);
  setBg(card, 0x181818);
  lv_obj_set_style_border_width(card, 0, 0);
  lv_obj_set_style_radius(card, 8, 0);
  lv_obj_set_style_pad_all(card, 8, 0);
  lv_obj_remove_flag(card, LV_OBJ_FLAG_SCROLLABLE);
  *label = mkLabel(card, &lv_font_montserrat_16, COL_TEXT);
  lv_obj_set_width(*label, SCREEN_W - 2 * PAD - 16);
  lv_label_set_long_mode(*label, LV_LABEL_LONG_MODE_WRAP);
  return card;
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

static const char* dirSymbol(int d) {
  switch (d) { case 1: return LV_SYMBOL_UP; case 2: return LV_SYMBOL_RIGHT;
               case 3: return LV_SYMBOL_DOWN; case 4: return LV_SYMBOL_LEFT; default: return "?"; }
}

static uint32_t batteryColor(int pct) {
  if (pct <= 0) return 0x303030;
  return pct >= 50 ? 0x80FF80 : pct >= 20 ? 0xFFFF80 : 0xFF8080;   // same thresholds as the GM page
}

// ---- screen builders ---------------------------------------------------------------------------

static void buildRobotRow(lv_obj_t* parent, RobotRow& r, bool homeStyle) {
  r.row = mkRow(parent);
  r.dot = mkDot(r.row, 14);
  mkChip(r.row, 124, 44, &lv_font_montserrat_18, &r.chip, &r.chipLbl);
  if (homeStyle) {
    lv_obj_t* mid = mkBox(r.row, 96, 46);
    lv_obj_set_flex_flow(mid, LV_FLEX_FLOW_COLUMN);
    lv_obj_set_flex_align(mid, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_START);
    lv_obj_set_style_pad_row(mid, 4, 0);
    r.a = mkLabel(mid, &lv_font_montserrat_18, COL_TEXT);
    r.bar = lv_bar_create(mid);
    lv_obj_set_size(r.bar, 88, 6);
    lv_bar_set_range(r.bar, 0, 100);
    lv_obj_set_style_bg_color(r.bar, rgb(0x404040), 0);
    lv_obj_set_style_bg_color(r.bar, rgb(0x8FD18F), LV_PART_INDICATOR);
    mkChip(r.row, 130, 44, &lv_font_montserrat_16, &r.b, &r.bLbl);
    lv_obj_set_style_text_color(r.bLbl, rgb(0x000000), 0);
  } else {
    r.a = mkLabel(r.row, &lv_font_montserrat_20, COL_TEXT);
    lv_obj_set_width(r.a, 130);
    mkChip(r.row, 90, 44, &lv_font_montserrat_22, &r.b, &r.bLbl);
    lv_obj_set_style_text_color(r.bLbl, rgb(0x000000), 0);
  }
}

static void buildHome(lv_obj_t* summary, lv_obj_t* detail) {
  lv_obj_set_style_pad_all(summary, PAD, 0);
  lv_obj_set_flex_flow(summary, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(summary, 4, 0);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);   // the tileview scrolls, not the tile

  g_title = mkLabel(summary, &lv_font_montserrat_22, COL_TEXT);
  lv_obj_set_width(g_title, SCREEN_W - 2 * PAD);
  lv_obj_set_height(g_title, 56);
  lv_label_set_long_mode(g_title, LV_LABEL_LONG_MODE_DOTS);
  lv_label_set_text(g_title, "Waiting for server...");
  for (int i = 0; i < MAX_ROBOTS; i++) buildRobotRow(summary, g_home[i], true);

  lv_obj_t* col = mkDetail(detail);
  mkCard(col, &g_homeDetail);
}

static void buildRobots(lv_obj_t* summary, lv_obj_t* detail) {
  lv_obj_set_style_pad_all(summary, PAD, 0);
  lv_obj_set_flex_flow(summary, LV_FLEX_FLOW_COLUMN);
  lv_obj_set_style_pad_row(summary, 4, 0);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);
  lv_obj_t* head = mkLabel(summary, &lv_font_montserrat_18, COL_DIM);
  lv_obj_set_height(head, 56);
  lv_label_set_text(head, "Location and battery");
  for (int i = 0; i < MAX_ROBOTS; i++) buildRobotRow(summary, g_robots[i], false);

  lv_obj_t* col = mkDetail(detail);
  mkCard(col, &g_robotsDetail);
}

static void buildDiag(lv_obj_t* summary, lv_obj_t* detail) {
  lv_obj_set_style_pad_all(summary, PAD + 4, 0);
  lv_obj_remove_flag(summary, LV_OBJ_FLAG_SCROLLABLE);
  g_diagInfo = mkLabel(summary, &lv_font_montserrat_18, COL_TEXT);
  lv_obj_set_width(g_diagInfo, SCREEN_W - 2 * PAD - 8);
  lv_label_set_long_mode(g_diagInfo, LV_LABEL_LONG_MODE_WRAP);
  lv_obj_set_style_text_line_space(g_diagInfo, 8, 0);

  lv_obj_t* col = mkDetail(detail);
  mkCard(col, &g_diagDetail);
  lv_label_set_text(g_diagDetail, "Robot message timing and settings arrive in a later version.");
}

// ---- header and navigation ---------------------------------------------------------------------

static void goHome() { lv_tileview_set_tile_by_index(g_tv, 0, 0, LV_ANIM_ON); }

static void onHeaderClick(lv_event_t*) { goHome(); }

static void onTileChange(lv_event_t*) {
  lv_obj_t* t = lv_tileview_get_tile_active(g_tv);
  g_screen = lv_obj_get_x(t) / SCREEN_W;
  if (g_screen < 0 || g_screen >= SCR_COUNT) g_screen = 0;
  setText(g_hdrName, SCREEN_NAMES[g_screen]);
  netWantRobotInfo(g_screen == SCR_ROBOTS);   // location/battery are fetched only while shown
}

static void buildHeader(lv_obj_t* scr) {
  g_header = mkBox(scr, SCREEN_W, HEADER_H);
  lv_obj_set_pos(g_header, 0, 0);
  setBg(g_header, 0x101010);
  lv_obj_add_flag(g_header, LV_OBJ_FLAG_CLICKABLE);
  lv_obj_add_event_cb(g_header, onHeaderClick, LV_EVENT_CLICKED, nullptr);

  g_hdrName = mkLabel(g_header, &lv_font_montserrat_20, COL_TEXT);
  lv_obj_align(g_hdrName, LV_ALIGN_LEFT_MID, 12, 0);
  lv_label_set_text(g_hdrName, SCREEN_NAMES[0]);

  g_hdrState = mkLabel(g_header, &lv_font_montserrat_16, COL_DIM);
  lv_obj_align(g_hdrState, LV_ALIGN_CENTER, 18, 0);
  lv_label_set_text(g_hdrState, "");

  g_hdrDot = mkDot(g_header, 14);
  lv_obj_align(g_hdrDot, LV_ALIGN_RIGHT_MID, -12, 0);
  setBg(g_hdrDot, 0xE04040);

  g_hdrBadge = mkLabel(g_header, &lv_font_montserrat_16, COL_TEXT);
  lv_obj_set_style_radius(g_hdrBadge, 8, 0);
  lv_obj_set_style_pad_hor(g_hdrBadge, 6, 0);
  lv_obj_set_style_bg_color(g_hdrBadge, rgb(0xC02020), 0);
  lv_obj_set_style_bg_opa(g_hdrBadge, LV_OPA_COVER, 0);
  lv_obj_align(g_hdrBadge, LV_ALIGN_RIGHT_MID, -36, 0);
  lv_obj_add_flag(g_hdrBadge, LV_OBJ_FLAG_HIDDEN);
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
    int dirs = LV_DIR_BOTTOM | (i > 0 ? LV_DIR_LEFT : 0) | (i < SCR_COUNT - 1 ? LV_DIR_RIGHT : 0);
    summary[i] = lv_tileview_add_tile(g_tv, i, 0, (lv_dir_t)dirs);
    detail[i]  = lv_tileview_add_tile(g_tv, i, 1, LV_DIR_TOP);
  }
  buildHome(summary[SCR_HOME], detail[SCR_HOME]);
  buildRobots(summary[SCR_ROBOTS], detail[SCR_ROBOTS]);
  buildDiag(summary[SCR_DIAG], detail[SCR_DIAG]);
  lv_obj_add_event_cb(g_tv, onTileChange, LV_EVENT_VALUE_CHANGED, nullptr);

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

void uiTick() {
  static Snapshot snap;
  static LinkStats link;
  static uint32_t lastVersion = 0, lastRefresh = 0;

  uint32_t now = millis();
  if (now - lastRefresh < 100) return;   // the data changes about once a second; 10 Hz is plenty
  lastRefresh = now;

  bool have = netGetSnapshot(snap);
  netGetLink(link);
  bool stale = !link.everOk || (now - link.lastOkMs > STALE_AFTER_MS);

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

  if (have && (snap.version != lastVersion)) {
    lastVersion = snap.version;
    char st[32];
    if (snap.gamestate == GAMESTATE_NO_GAME) snprintf(st, sizeof st, "%s", stateName(snap.gamestate));
    else snprintf(st, sizeof st, "S%d %s", snap.gamestate, stateName(snap.gamestate));
    setText(g_hdrState, st);

    int attention = 0;
    for (int i = 0; i < snap.nRobots; i++) if (snap.robots[i].msg[0]) attention++;
    if (attention > 0) {
      char b[8];
      snprintf(b, sizeof b, "!%d", attention);
      setText(g_hdrBadge, b);
      lv_obj_remove_flag(g_hdrBadge, LV_OBJ_FLAG_HIDDEN);
    } else {
      lv_obj_add_flag(g_hdrBadge, LV_OBJ_FLAG_HIDDEN);
    }

    setText(g_title, snap.title);
    for (int i = 0; i < MAX_ROBOTS; i++) {
      const RobotView* v = i < snap.nRobots ? &snap.robots[i] : nullptr;
      updateHomeRow(g_home[i], v, snap.totalFlags);
      updateRobotsRow(g_robots[i], v);
    }
    updateDetails(snap);
  }
  updateDiag(link, stale);   // age and memory tick every refresh, so it never goes stale on screen
}
