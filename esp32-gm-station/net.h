// Network task: joins the game WiFi and polls the game server. The state source is deliberately
// behind this small interface so a SignalR push source can replace polling later
// (documents/GM_STATION_DESIGN.md section 3a) without touching the screens.
#pragma once

#include "model.h"

void netBegin();                          // start the task (core 0); call once from setup()
bool netGetSnapshot(Snapshot& out);       // copy of the latest state; false until the first good poll
void netGetLink(LinkStats& out);          // copy of the link statistics
void netWantRobotInfo(bool on);           // poll /api/robot/info (2 s) only while the Robots screen shows
