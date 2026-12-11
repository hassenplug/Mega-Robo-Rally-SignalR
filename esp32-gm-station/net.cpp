// Network task. Runs on core 0 so a slow or dead server can never stall touch or drawing (the
// player station's polling blocked its UI for ~2.5 s when the server was down).
//
// Polling source (documents/GM_STATION_DESIGN.md section 3):
//   GET /api/state       every POLL_INTERVAL_MS -- the same JSON as /api/alldata, no broadcast
//   GET /api/robot/info  every 2 s, only while the Robots screen is showing
//   GET /api/results     every 3 s, only while the Standings screen is showing
//   GET /api/board/current  once each time the Board screen opens
//   GET /api/timing      every 5 s, only while the Diagnostics detail is showing
#include "net.h"

#include <WiFi.h>
#include <HTTPClient.h>
#include <ArduinoJson.h>
#include <freertos/FreeRTOS.h>
#include <freertos/semphr.h>
#include <freertos/queue.h>

#include "config.h"   // copy config.example.h to config.h and edit (config.h is git-ignored)

static Snapshot          g_snap;
static LinkStats         g_link;
static ActionResult      g_actionResult;
static GameList          g_games;
static Standings         g_stand;
static SemaphoreHandle_t g_mtx;
static QueueHandle_t     g_actionQueue;
static volatile bool     g_wantInfo = false;
static volatile bool     g_wantStand = false;
static volatile bool     g_standNow = false;   // the Standings screen just opened: fetch at once
static BoardView         g_board;
static volatile bool     g_wantBoard = false;
static volatile bool     g_boardNow = false;
static Timing            g_timing;
static volatile bool     g_wantTiming = false;
static volatile bool     g_timingNow = false;
static volatile bool     g_wantGames = false;
static volatile bool     g_pollSoon = false;   // an action just finished: refresh the state now

struct ActionMsg { char label[24]; char path[96]; };

// ---- small helpers -----------------------------------------------------------------------------

static void copyStr(char* dst, size_t cap, const char* src) {
  strlcpy(dst, src ? src : "", cap);
}

// "AABBCC" or "#AABBCC" -> 0xAABBCC; fallback when missing or malformed.
static uint32_t hexColor(const char* s, uint32_t fallback) {
  if (!s) return fallback;
  if (*s == '#') s++;
  if (strlen(s) < 6) return fallback;
  return (uint32_t)strtoul(s, nullptr, 16) & 0xFFFFFF;
}

static String baseUrl() { return String("http://") + SERVER_HOST + ":" + SERVER_PORT; }

// GET url into body. Returns true on HTTP 200 and sets rtt (ms, request until the body arrived).
static bool httpGet(const String& url, String& body, uint32_t& rtt) {
  HTTPClient http;
  http.setConnectTimeout(2000);
  http.setTimeout(3000);
  if (!http.begin(url)) return false;
  uint32_t t0 = millis();
  int code = http.GET();
  if (code != 200) {
    // Log the first failure of a run and then every 10th, so the serial log shows why without flooding.
    static uint32_t failures = 0;
    if (failures++ % 10 == 0) Serial.printf("[net] GET %s failed: %d (%s)\n", url.c_str(), code, HTTPClient::errorToString(code).c_str());
    http.end();
    return false;
  }
  body = http.getString();
  http.end();
  rtt = millis() - t0;
  return true;
}

// ---- /api/state --------------------------------------------------------------------------------

// Keep only the fields the screens use: the payload is several KB for six robots.
static const JsonDocument& stateFilter() {
  static JsonDocument filter;
  static bool built = false;
  if (!built) {
    built = true;
    filter["titlemsg"] = true;
    filter["gamestate"] = true;
    filter["totalflags"] = true;
    filter["saverobotid"] = true;
    JsonObject r = filter["robots"][0].to<JsonObject>();
    for (const char* k : {"RobotID", "RobotName", "RobotColor", "RobotColorFG", "CurrentFlag",
                          "FlagEnergyCards", "StatusToShow", "StatusColor", "StatusID",
                          "ConnectStatusID", "ConnectStatusColor", "ConnectStatusDesc", "Hostname",
                          "PlayerMsg", "OperatorName", "PlayerSeat", "Priority", "Energy",
                          "CardCount", "Computer", "ShutDown", "PositionValid", "Dir"})
      r[k] = true;
    // Seat claiming (state 1): who picks, the open start positions (only their number is used), free bodies.
    JsonObject g = filter["GameConfig"].to<JsonObject>();
    g["PlayerToSelect"] = true;
    g["AvailableStartPositions"] = true;
    JsonObject b = g["AvailableRobots"][0].to<JsonObject>();
    for (const char* k : {"Name", "Color", "ColorFG"}) b[k] = true;
  }
  return filter;
}

static bool parseState(const String& body, Snapshot& out) {
  JsonDocument doc;
  DeserializationError err = deserializeJson(doc, body, DeserializationOption::Filter(stateFilter()));
  if (err) { Serial.printf("[net] state parse failed: %s\n", err.c_str()); return false; }

  // Zero everything, padding included, so two parses of unchanged data compare equal byte for
  // byte (pollState's memcmp). Every field the UI reads is set below.
  memset((void*)&out, 0, sizeof out);
  out.valid = true;
  copyStr(out.title, sizeof out.title, doc["titlemsg"] | "");
  out.gamestate  = doc["gamestate"]  | GAMESTATE_NO_GAME;
  out.totalFlags = doc["totalflags"] | 0;
  out.saveRobotId = doc["saverobotid"] | 0;   // from the LastPlayerSave setting; absent/0 when off

  for (JsonObject r : doc["robots"].as<JsonArray>()) {
    if (out.nRobots >= MAX_ROBOTS) break;
    RobotView& v = out.robots[out.nRobots++];
    v.id = r["RobotID"] | 0;
    copyStr(v.name, sizeof v.name, r["RobotName"] | "");
    v.color = hexColor(r["RobotColor"] | "", 0x808080);
    v.fg    = hexColor(r["RobotColorFG"] | "", 0xFFFFFF);
    v.currentFlag = r["CurrentFlag"] | 0;
    copyStr(v.fec, sizeof v.fec, r["FlagEnergyCards"] | "");
    copyStr(v.status, sizeof v.status, r["StatusToShow"] | "");
    v.statusColor = hexColor(r["StatusColor"] | "", 0xE0E0E0);
    v.statusId = r["StatusID"] | 0;
    v.connectId = r["ConnectStatusID"] | 0;
    v.connectColor = hexColor(r["ConnectStatusColor"] | "", 0x808080);
    copyStr(v.connectDesc, sizeof v.connectDesc, r["ConnectStatusDesc"] | "");
    copyStr(v.hostname, sizeof v.hostname, r["Hostname"] | "");
    const char* msg = r["PlayerMsg"] | "";
    if (strcmp(msg, "undefined") != 0) copyStr(v.msg, sizeof v.msg, msg);   // the GM page ignores the literal "undefined"
    copyStr(v.operatorName, sizeof v.operatorName, r["OperatorName"] | "");
    v.seat = r["PlayerSeat"] | 0;
    v.priority = r["Priority"] | 0;
    v.energy = r["Energy"] | 0;
    v.cards = r["CardCount"] | 0;
    v.computer = r["Computer"] | 0;
    v.shutDown = r["ShutDown"] | 0;
    v.positionValid = r["PositionValid"] | 0;
    v.facing = r["Dir"] | 0;
  }

  JsonObjectConst cfg = doc["GameConfig"];   // null outside state 1
  if (!cfg.isNull()) {
    out.playerToSelect = cfg["PlayerToSelect"] | 0;
    out.openPositions = (int)cfg["AvailableStartPositions"].as<JsonArrayConst>().size();
    for (JsonObjectConst b : cfg["AvailableRobots"].as<JsonArrayConst>()) {
      if (out.nBodies >= MAX_BODIES) break;
      BodyView& v = out.bodies[out.nBodies++];
      copyStr(v.name, sizeof v.name, b["Name"] | "");
      v.color = hexColor(b["Color"] | "", 0x808080);
      v.fg = hexColor(b["ColorFG"] | "", 0xFFFFFF);
    }
  }
  return true;
}

static bool pollState() {
  String body;
  uint32_t rtt = 0;
  bool ok = httpGet(baseUrl() + "/api/state", body, rtt);

  Snapshot tmp;
  if (ok) ok = parseState(body, tmp);

  xSemaphoreTake(g_mtx, portMAX_DELAY);
  if (ok) {
    // /api/robot/info fields are not in /api/state: carry them over from the previous snapshot.
    for (int i = 0; i < tmp.nRobots; i++)
      for (int j = 0; j < g_snap.nRobots; j++)
        if (g_snap.robots[j].id == tmp.robots[i].id && g_snap.robots[j].hasInfo) {
          tmp.robots[i].hasInfo = true;
          tmp.robots[i].battery = g_snap.robots[j].battery;
          tmp.robots[i].row = g_snap.robots[j].row;
          tmp.robots[i].col = g_snap.robots[j].col;
          tmp.robots[i].dir = g_snap.robots[j].dir;
        }
    uint32_t version = g_snap.version;
    tmp.version = version;   // so the compare below sees only real differences
    if (memcmp(&tmp, &g_snap, sizeof tmp) != 0) { g_snap = tmp; g_snap.version = version + 1; }
    g_link.everOk = true;
    g_link.lastOkMs = millis();
    g_link.rttMs = rtt;
    g_link.fails = 0;
    g_link.polls++;
  } else {
    g_link.fails++;
  }
  xSemaphoreGive(g_mtx);
  return ok;
}

// ---- /api/robot/info ---------------------------------------------------------------------------

static void pollInfo() {
  String body;
  uint32_t rtt = 0;
  if (!httpGet(baseUrl() + "/api/robot/info", body, rtt)) return;
  JsonDocument doc;
  if (deserializeJson(doc, body)) return;

  xSemaphoreTake(g_mtx, portMAX_DELAY);
  bool changed = false;
  for (JsonObject i : doc.as<JsonArray>()) {
    int id = i["robotID"] | 0;
    for (int j = 0; j < g_snap.nRobots; j++) {
      RobotView& v = g_snap.robots[j];
      if (v.id != id) continue;
      int battery = i["battery"] | 0, row = i["row"] | 0, col = i["col"] | 0, dir = i["dir"] | 0;
      if (!v.hasInfo || v.battery != battery || v.row != row || v.col != col || v.dir != dir) changed = true;
      v.hasInfo = true; v.battery = battery; v.row = row; v.col = col; v.dir = dir;
    }
  }
  if (changed) g_snap.version++;
  xSemaphoreGive(g_mtx);
}

// ---- /api/results ------------------------------------------------------------------------------

// The server does the ranking (DataService.GetGameResults); robots[] arrives already in order.
static void pollStandings() {
  static JsonDocument filter;
  static bool built = false;
  if (!built) {
    built = true;
    filter["played"] = true;
    filter["totalFlags"] = true;
    JsonObject r = filter["robots"][0].to<JsonObject>();
    for (const char* k : {"place", "robotID", "name", "color", "colorFG", "flags", "computer"}) r[k] = true;
  }

  String body;
  uint32_t rtt = 0;
  if (!httpGet(baseUrl() + "/api/results", body, rtt)) return;
  JsonDocument doc;
  if (deserializeJson(doc, body, DeserializationOption::Filter(filter))) return;

  Standings tmp;
  memset((void*)&tmp, 0, sizeof tmp);   // padding too, so memcmp below sees only real changes
  tmp.valid = true;
  tmp.played = doc["played"] | false;
  tmp.totalFlags = doc["totalFlags"] | 0;
  for (JsonObject r : doc["robots"].as<JsonArray>()) {
    if (tmp.n >= MAX_ROBOTS) break;
    StandingRow& s = tmp.rows[tmp.n++];
    s.place = r["place"] | tmp.n;
    s.id = r["robotID"] | 0;
    copyStr(s.name, sizeof s.name, r["name"] | "");
    s.color = hexColor(r["color"] | "", 0x808080);
    s.fg = hexColor(r["colorFG"] | "", 0xFFFFFF);
    s.flags = r["flags"] | 0;
    s.computer = r["computer"] | 0;
  }

  xSemaphoreTake(g_mtx, portMAX_DELAY);
  uint32_t version = g_stand.version;
  tmp.version = version;
  if (memcmp(&tmp, &g_stand, sizeof tmp) != 0) { g_stand = tmp; g_stand.version = version + 1; }
  xSemaphoreGive(g_mtx);
}

// ---- /api/board/current ------------------------------------------------------------------------

// {"boardId":3,"boardName":"...","flags":[{"flag":1,"row":2,"col":4}, ...]}  (flags ordered by number)
static bool pollBoard() {
  String body;
  uint32_t rtt = 0;
  if (!httpGet(baseUrl() + "/api/board/current", body, rtt)) return false;
  JsonDocument doc;
  if (deserializeJson(doc, body)) return false;

  BoardView tmp;
  memset((void*)&tmp, 0, sizeof tmp);
  tmp.valid = true;
  copyStr(tmp.name, sizeof tmp.name, doc["boardName"] | "");
  for (JsonObject f : doc["flags"].as<JsonArray>()) {
    if (tmp.n >= MAX_FLAGS) break;
    FlagPos& p = tmp.flags[tmp.n++];
    p.flag = f["flag"] | 0;
    p.row = f["row"] | 0;
    p.col = f["col"] | 0;
  }

  xSemaphoreTake(g_mtx, portMAX_DELAY);
  uint32_t version = g_board.version;
  tmp.version = version;
  if (memcmp(&tmp, &g_board, sizeof tmp) != 0) { g_board = tmp; g_board.version = version + 1; }
  xSemaphoreGive(g_mtx);
  return true;
}

// ---- /api/timing -------------------------------------------------------------------------------

static void readStat(JsonVariantConst v, TimingStat& s) {
  s.count = v["count"] | 0;
  s.avg = v["avgMs"] | 0;
  s.max = v["maxMs"] | 0;
}

// {"since":"...","serverGap":{count,lastMs,avgMs,maxMs},"robots":[{robotID,ack{..},status{..},command{..}}]}
static void pollTiming() {
  String body;
  uint32_t rtt = 0;
  if (!httpGet(baseUrl() + "/api/timing", body, rtt)) return;
  JsonDocument doc;
  if (deserializeJson(doc, body)) return;

  Timing tmp;
  memset((void*)&tmp, 0, sizeof tmp);
  tmp.valid = true;
  copyStr(tmp.since, sizeof tmp.since, doc["since"] | "");
  readStat(doc["serverGap"], tmp.gap);
  for (JsonObject r : doc["robots"].as<JsonArray>()) {
    if (tmp.n >= MAX_TIMING_ROWS) break;
    TimingRow& t = tmp.rows[tmp.n++];
    t.id = r["robotID"] | 0;
    readStat(r["ack"], t.ack);
    readStat(r["status"], t.poll);
    readStat(r["command"], t.move);
  }

  xSemaphoreTake(g_mtx, portMAX_DELAY);
  uint32_t version = g_timing.version;
  tmp.version = version;
  if (memcmp(&tmp, &g_timing, sizeof tmp) != 0) { g_timing = tmp; g_timing.version = version + 1; }
  xSemaphoreGive(g_mtx);
}

// ---- /api/gamedata -----------------------------------------------------------------------------

// {"games":[{"GameDataID":1,"Description":"..."}, ...],"current":1}
static bool pollGames() {
  String body;
  uint32_t rtt = 0;
  if (!httpGet(baseUrl() + "/api/gamedata", body, rtt)) return false;
  JsonDocument doc;
  if (deserializeJson(doc, body)) return false;

  GameList list;
  list.current = doc["current"] | 0;   // absent on a server from before this field was added
  for (JsonObject g : doc["games"].as<JsonArray>()) {
    if (list.n >= MAX_GAMES) break;
    list.g[list.n].id = g["GameDataID"] | 0;
    copyStr(list.g[list.n].desc, sizeof list.g[list.n].desc, g["Description"] | "");
    list.n++;
  }
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  list.version = g_games.version + 1;
  g_games = list;
  xSemaphoreGive(g_mtx);
  return true;
}

// ---- actions -----------------------------------------------------------------------------------

static void actionTask(void*) {
  for (;;) {
    ActionMsg m;
    if (xQueueReceive(g_actionQueue, &m, portMAX_DELAY) != pdTRUE) continue;

    HTTPClient http;
    http.setConnectTimeout(3000);
    http.setTimeout(10000);   // connecting a robot can take several seconds
    int code = -1;
    if (http.begin(baseUrl() + m.path)) code = http.GET();
    http.end();
    Serial.printf("[net] action %s %s -> %d\n", m.label, m.path, code);

    xSemaphoreTake(g_mtx, portMAX_DELAY);
    g_actionResult.seq++;
    g_actionResult.ok = code >= 200 && code < 300;
    g_actionResult.code = code;
    copyStr(g_actionResult.label, sizeof g_actionResult.label, m.label);
    xSemaphoreGive(g_mtx);
    g_pollSoon = true;
  }
}

// ---- task --------------------------------------------------------------------------------------

static void refreshWifiStats() {
  // Log WiFi coming up or going down (once per change).
  static int lastStatus = -1;
  int status = WiFi.status();
  if (status != lastStatus) {
    lastStatus = status;
    if (status == WL_CONNECTED)
      Serial.printf("[net] WiFi up: ssid=%s ip=%s rssi=%d\n", WiFi.SSID().c_str(), WiFi.localIP().toString().c_str(), WiFi.RSSI());
    else
      Serial.printf("[net] WiFi status %d (not connected)\n", status);
  }
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  g_link.wifiUp = WiFi.status() == WL_CONNECTED;
  g_link.rssi = g_link.wifiUp ? WiFi.RSSI() : 0;
  copyStr(g_link.ssid, sizeof g_link.ssid, g_link.wifiUp ? WiFi.SSID().c_str() : "");
  copyStr(g_link.ip, sizeof g_link.ip, g_link.wifiUp ? WiFi.localIP().toString().c_str() : "");
  xSemaphoreGive(g_mtx);
}

static void netTask(void*) {
  WiFi.mode(WIFI_STA);
  WiFi.setAutoReconnect(true);
  WiFi.begin(WIFI_SSID, WIFI_PASS);
  uint32_t wifiSince = millis();
  uint32_t nextPoll = 0, nextInfo = 0, nextStats = 0, nextGames = 0, nextStand = 0, nextBoard = 0, nextTiming = 0;

  for (;;) {
    uint32_t now = millis();
    if (now >= nextStats) { refreshWifiStats(); nextStats = now + 1000; }

    if (WiFi.status() != WL_CONNECTED) {
      // Auto-reconnect handles most drops; if it has not worked for a while start over.
      if (now - wifiSince > 20000) { WiFi.disconnect(); WiFi.begin(WIFI_SSID, WIFI_PASS); wifiSince = now; }
      vTaskDelay(pdMS_TO_TICKS(250));
      continue;
    }
    wifiSince = now;

    if (g_pollSoon) { g_pollSoon = false; nextPoll = 0; }   // show the effect of an action at once
    if (now >= nextPoll) {
      bool ok = pollState();
      // Back off while the server is unreachable (1 s -> 5 s) so we do not hammer it.
      xSemaphoreTake(g_mtx, portMAX_DELAY);
      uint32_t fails = g_link.fails;
      xSemaphoreGive(g_mtx);
      uint32_t interval = ok ? POLL_INTERVAL_MS : min<uint32_t>(5000, POLL_INTERVAL_MS * (1 + fails));
      nextPoll = millis() + interval;
    }
    if (g_wantInfo && now >= nextInfo) { pollInfo(); nextInfo = millis() + 2000; }
    if (g_standNow) { g_standNow = false; nextStand = 0; }
    if (g_wantStand && now >= nextStand) { pollStandings(); nextStand = millis() + 3000; }
    if (g_timingNow) { g_timingNow = false; nextTiming = 0; }
    if (g_wantTiming && now >= nextTiming) { pollTiming(); nextTiming = millis() + 5000; }
    // The board is fetched once each time its page opens (retrying every 3 s only if that fails).
    static bool boardPending = false;
    if (g_boardNow) { g_boardNow = false; boardPending = true; nextBoard = 0; }
    if (!g_wantBoard) boardPending = false;
    if (boardPending && now >= nextBoard) {
      if (pollBoard()) boardPending = false; else nextBoard = millis() + 3000;
    }
    if (g_wantGames && now >= nextGames) {
      if (pollGames()) g_wantGames = false;
      nextGames = millis() + 3000;   // on failure, try again in 3 s
    }

    vTaskDelay(pdMS_TO_TICKS(20));
  }
}

// ---- public ------------------------------------------------------------------------------------

void netBegin() {
  g_mtx = xSemaphoreCreateMutex();
  g_actionQueue = xQueueCreate(6, sizeof(ActionMsg));
  xTaskCreatePinnedToCore(netTask, "net", 16384, nullptr, 1, nullptr, 0);
  xTaskCreatePinnedToCore(actionTask, "act", 8192, nullptr, 1, nullptr, 0);
}

bool netAction(const char* label, const char* path) {
  ActionMsg m;
  copyStr(m.label, sizeof m.label, label);
  copyStr(m.path, sizeof m.path, path);
  return xQueueSend(g_actionQueue, &m, 0) == pdTRUE;
}

void netGetActionResult(ActionResult& out) {
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  out = g_actionResult;
  xSemaphoreGive(g_mtx);
}

void netRequestGames() { g_wantGames = true; }

void netGetGames(GameList& out) {
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  out = g_games;
  xSemaphoreGive(g_mtx);
}

bool netGetSnapshot(Snapshot& out) {
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  out = g_snap;
  xSemaphoreGive(g_mtx);
  return out.valid;
}

void netGetLink(LinkStats& out) {
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  out = g_link;
  xSemaphoreGive(g_mtx);
}

void netWantRobotInfo(bool on) { g_wantInfo = on; }

void netWantStandings(bool on) {
  if (on && !g_wantStand) g_standNow = true;
  g_wantStand = on;
}

void netWantTiming(bool on) {
  if (on && !g_wantTiming) g_timingNow = true;
  g_wantTiming = on;
}

bool netGetTiming(Timing& out) {
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  out = g_timing;
  xSemaphoreGive(g_mtx);
  return out.valid;
}

void netWantBoard(bool on) {
  if (on && !g_wantBoard) g_boardNow = true;
  g_wantBoard = on;
}

bool netGetBoard(BoardView& out) {
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  out = g_board;
  xSemaphoreGive(g_mtx);
  return out.valid;
}

bool netGetStandings(Standings& out) {
  xSemaphoreTake(g_mtx, portMAX_DELAY);
  out = g_stand;
  xSemaphoreGive(g_mtx);
  return out.valid;
}
