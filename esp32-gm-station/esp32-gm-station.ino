/*
 * Mega Robo Rally - GM station: Waveshare ESP32-S3-Touch-AMOLED-2.06 (410x502 AMOLED, FT3168 touch).
 *
 * A handheld GM display. Joins the game WiFi, polls the game server's read-only /api/state and
 * shows the GM page's information as swipeable screens. Version M1: read-only (Home, Robots,
 * Diagnostics). See documents/GM_STATION_DESIGN.md and esp32-gm-station/README.md.
 *
 * Display, touch and power-chip bring-up follows Waveshare's own LVGL examples
 * (examples/arduino/examples/06_LVGL_Arduino_v9 and 05_LVGL_AXP2101_ADC_Data in
 * github.com/waveshareteam/ESP32-S3-Touch-AMOLED-2.06), with two changes: partial rendering
 * (their example pushes the whole 410x502 frame every loop) and a touch read that reports the
 * finger state directly instead of only on interrupt edges.
 */

#include <Arduino.h>
#include <Wire.h>
#include <lvgl.h>
#include "pin_config.h"
#include "Arduino_GFX_Library.h"
#include "Arduino_DriveBus_Library.h"
#include "XPowersLib.h"

#include "net.h"
#include "ui.h"

// ---- hardware ----------------------------------------------------------------------------------
Arduino_DataBus *bus = new Arduino_ESP32QSPI(LCD_CS, LCD_SCLK, LCD_SDIO0, LCD_SDIO1, LCD_SDIO2, LCD_SDIO3);

// CO5300 AMOLED: column offset 22 and even-aligned drawing areas are the panel's requirements
// (Waveshare's example; see rounderCb).
Arduino_CO5300 *gfx = new Arduino_CO5300(bus, LCD_RESET, 0 /* rotation */, LCD_WIDTH, LCD_HEIGHT,
                                         22 /* col_offset1 */, 0, 0, 0);

std::shared_ptr<Arduino_IIC_DriveBus> IIC_Bus = std::make_shared<Arduino_HWIIC>(IIC_SDA, IIC_SCL, &Wire);

void Arduino_IIC_Touch_Interrupt(void);
std::unique_ptr<Arduino_IIC> FT3168(new Arduino_FT3x68(IIC_Bus, FT3168_DEVICE_ADDRESS,
                                                       DRIVEBUS_DEFAULT_VALUE, TP_INT, Arduino_IIC_Touch_Interrupt));
void Arduino_IIC_Touch_Interrupt(void) { FT3168->IIC_Interrupt_Flag = true; }

XPowersPMU power;
static bool pmuOk = false;

// ---- LVGL glue ---------------------------------------------------------------------------------
static const uint32_t PARTIAL_LINES = 48;   // render buffer: 410 x 48 pixels

static uint32_t millisCb() { return millis(); }

// Partial rendering: LVGL hands over just the changed area (already even-aligned by rounderCb).
static void flushCb(lv_display_t *disp, const lv_area_t *area, uint8_t *px) {
  gfx->draw16bitRGBBitmap(area->x1, area->y1, (uint16_t *)px,
                          lv_area_get_width(area), lv_area_get_height(area));
  lv_display_flush_ready(disp);
}

// The CO5300 only accepts areas that start on an even pixel and end on an odd one.
static void rounderCb(lv_event_t *e) {
  lv_area_t *a = (lv_area_t *)lv_event_get_param(e);
  a->x1 = (a->x1 >> 1) << 1;
  a->y1 = (a->y1 >> 1) << 1;
  a->x2 = ((a->x2 >> 1) << 1) + 1;
  a->y2 = ((a->y2 >> 1) << 1) + 1;
}

// Pressed while the controller reports a finger; coordinates are read only then. Whether the raw
// coordinates match the 410x502 screen (no swap or flip) is checked on the first bench run.
static void touchReadCb(lv_indev_t *, lv_indev_data_t *data) {
  static int32_t lastX = 0, lastY = 0;
  int fingers = (int)FT3168->IIC_Read_Device_Value(FT3168->Arduino_IIC_Touch::Value_Information::TOUCH_FINGER_NUMBER);
  if (fingers > 0) {
    lastX = (int32_t)FT3168->IIC_Read_Device_Value(FT3168->Arduino_IIC_Touch::Value_Information::TOUCH_COORDINATE_X);
    lastY = (int32_t)FT3168->IIC_Read_Device_Value(FT3168->Arduino_IIC_Touch::Value_Information::TOUCH_COORDINATE_Y);
    data->state = LV_INDEV_STATE_PRESSED;
  } else {
    data->state = LV_INDEV_STATE_RELEASED;
  }
  data->point.x = lastX;
  data->point.y = lastY;
}

// ---- setup / loop ------------------------------------------------------------------------------
void setup() {
  Serial.begin(115200);
  Serial.println("GM station starting");

  if (!gfx->begin()) Serial.println("gfx->begin() failed");
  gfx->fillScreen(RGB565_BLACK);
  gfx->setBrightness(160);

  Wire.begin(IIC_SDA, IIC_SCL);

  // Touch: retry a few times rather than hanging the whole device on a bad init.
  bool touchOk = false;
  for (int i = 0; i < 5 && !touchOk; i++) {
    touchOk = FT3168->begin();
    if (!touchOk) { Serial.println("FT3168 init failed, retrying"); delay(500); }
  }
  if (touchOk) {
    FT3168->IIC_Write_Device_State(FT3168->Arduino_IIC_Touch::Device::TOUCH_POWER_MODE,
                                   FT3168->Arduino_IIC_Touch::Device_Mode::TOUCH_POWER_MONITOR);
  }

  // Power chip (battery %, charging). Waveshare's example omits power.begin(); the standard
  // XPowersLib call is used here. If this fails the Diagnostics screen shows "no battery".
  pmuOk = power.begin(Wire, AXP2101_SLAVE_ADDRESS, IIC_SDA, IIC_SCL);
  if (pmuOk) {
    power.enableBattDetection();
    power.enableBattVoltageMeasure();
    power.enableVbusVoltageMeasure();
  } else {
    Serial.println("AXP2101 init failed");
  }

  lv_init();
  lv_tick_set_cb(millisCb);

  size_t bufBytes = (size_t)gfx->width() * PARTIAL_LINES * 2;
  void *buf = heap_caps_malloc(bufBytes, MALLOC_CAP_INTERNAL | MALLOC_CAP_8BIT);
  if (!buf) buf = heap_caps_malloc(bufBytes, MALLOC_CAP_8BIT);
  if (!buf) { Serial.println("LVGL draw buffer allocation failed"); while (true) delay(1000); }

  lv_display_t *disp = lv_display_create(gfx->width(), gfx->height());
  lv_display_set_flush_cb(disp, flushCb);
  lv_display_set_buffers(disp, buf, nullptr, bufBytes, LV_DISPLAY_RENDER_MODE_PARTIAL);
  lv_display_add_event_cb(disp, rounderCb, LV_EVENT_INVALIDATE_AREA, nullptr);

  lv_indev_t *indev = lv_indev_create();
  lv_indev_set_type(indev, LV_INDEV_TYPE_POINTER);
  lv_indev_set_read_cb(indev, touchReadCb);
  lv_indev_set_long_press_time(indev, 800);   // "hold" buttons (End Game, Start, Disconnect all) fire after 0.8 s

  uiBuild();
  netBegin();
  Serial.println("Setup done");
}

// The unit runs from its battery, so the screen dims after a minute without a touch (never fully off:
// a game may be running) and comes back on a touch or when the UI calls lv_display_trigger_activity()
// for something that needs attention (a new player message, seat claiming starting).
static const uint8_t  BRIGHT_ACTIVE = 160, BRIGHT_DIM = 25;
static const uint32_t DIM_AFTER_MS = 60000;

void loop() {
  lv_timer_handler();
  uiTick();

  static uint8_t brightness = BRIGHT_ACTIVE;
  uint8_t want = lv_display_get_inactive_time(nullptr) > DIM_AFTER_MS ? BRIGHT_DIM : BRIGHT_ACTIVE;
  if (want != brightness) {
    brightness = want;
    gfx->setBrightness(brightness);
    Serial.printf("[power] brightness %u\n", (unsigned)brightness);
  }

  // The PMIC shares the touch controller's I2C bus, so it is read here, on the UI task, and
  // only every 5 s.
  static uint32_t lastPmu = 0;
  if (pmuOk && millis() - lastPmu > 5000) {
    lastPmu = millis();
    bool present = power.isBatteryConnect();
    uiSetDevice(present ? power.getBatteryPercent() : -1, power.isCharging());
  }

  delay(5);
}
