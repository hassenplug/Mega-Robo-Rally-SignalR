// Network task. Runs on core 0 so a slow or dead server can never stall touch or drawing (the
// player station's polling blocked its UI for ~2.5 s when the server was down).
//
// Polling source (documents/GM_STATION_DESIGN.md section 3):
//   GET /api/state       every POLL_INTERVAL_MS -- the same JSON as /api/alldata, no broadcast
//   GET /api/robot/info  every 2 s, only while the Robots screen is showing
#include "net.h"

#include <WiFi.h>
#include <HTTPClient.h>
#include <ArduinoJson.h>
#include <freertos/FreeRTOS.h>
#include <freertos/semphr.h>

#include "config.h"   // copy config.example.h to config.h and edit (config.h is git-ignored)

static Snapshot          g_snap;
static LinkStats         g_link;
static SemaphoreHandle_t g_mtx;
static volatile bool     g_wantInfo = false;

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
  if (code != 200) { http.end(); return false; }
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
    JsonObject r = filter["robots"][0].to<JsonObject>();
    for (const char* k : {"RobotID", "RobotName", "RobotColor", "RobotColorFG", "CurrentFlag",
                          "FlagEnergyCards", "StatusToShow", "StatusColor", "StatusID",
                          "ConnectStatusID", "ConnectStatusColor", "ConnectStatusDesc", "Hostname",
                          "PlayerMsg", "OperatorName", "PlayerSeat", "Priority", "Energy",
                          "CardCount", "Computer", "ShutDown"})
      r[k] = true;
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

// ---- task --------------------------------------------------------------------------------------

static void refreshWifiStats() {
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
  uint32_t nextPoll = 0, nextInfo = 0, nextStats = 0;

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

    vTaskDelay(pdMS_TO_TICKS(20));
  }
}

// ---- public ------------------------------------------------------------------------------------

void netBegin() {
  g_mtx = xSemaphoreCreateMutex();
  xTaskCreatePinnedToCore(netTask, "net", 16384, nullptr, 1, nullptr, 0);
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
