// LVGL screens: header + swipeable tile grid (documents/GM_STATION_DESIGN.md sections 5 and 6).
// Everything here runs on the UI task (loop()); it reads state only through net.h.
#pragma once

#include <stdint.h>

void uiBuild();   // create the screen; call once after LVGL, the display and touch are up
void uiTick();    // call every loop(): refreshes whatever changed, a few times a second at most

// Device status for the Diagnostics screen and the header (read from the PMIC by the sketch,
// which owns the I2C bus). pct < 0 = no battery reading.
void uiSetDevice(int pct, bool charging);
