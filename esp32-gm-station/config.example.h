// Copy this file to config.h (same folder) and edit. config.h is git-ignored so the game LAN's
// WiFi password never gets committed.

#pragma once

// The game LAN (see install/NETWORK_SETUP.md). The ESP32-S3 is 2.4 GHz only.
#define WIFI_SSID "CHANGE_ME"
#define WIFI_PASS "CHANGE_ME"

// The game server (the Raspberry Pi). Use an IP address: ".local" names usually do not resolve on
// the ESP32. The port is the one in MRR/appsettings.json "Urls".
#define SERVER_HOST "192.168.2.100"   // the Pi on the Mega_Robo_Rally network (2026-12-10); check yours
#define SERVER_PORT 5000

// How often to ask the server for the current state (GET /api/state).
#define POLL_INTERVAL_MS 1000

// No good reply for this long = the data on screen is stale (greyed, link dot red).
#define STALE_AFTER_MS 5000
