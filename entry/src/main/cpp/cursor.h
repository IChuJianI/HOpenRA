#pragma once

#include <cstdint>
#include <string>

// Window id of the app's own window, published by ArkTS. Cursor images can
// only be handed to a window of the calling process.
extern "C" void OhosCursorSetWindowId(int32_t windowId);
extern "C" int32_t OhosCursorWindowId();

// Window origin on the screen, in px, published by ArkTS.
extern "C" void OhosCursorSetWindowOrigin(int32_t left, int32_t top);

// Registers a BGRA image as a system cursor of the current window and returns
// an opaque handle, or 0 when the custom cursor plane is unavailable.
extern "C" int64_t OhosCursorCreate(const uint8_t* bgra, int32_t width, int32_t height,
                                    int32_t hotspotX, int32_t hotspotY);

// Makes the window show the image behind the handle. Returns 1 on success.
extern "C" int32_t OhosCursorShow(int64_t handle);

// Restores the default system pointer.
extern "C" void OhosCursorShowDefault();

// Restores the default pointer and re-arms the fallback hide/show policy.
extern "C" void OhosCursorReset();

// Releases the image behind the handle.
extern "C" void OhosCursorDestroy(int64_t handle);

// ArkTS pointer policy. While a custom cursor is in use it already is the
// pointer, so hiding is skipped; otherwise the system pointer is toggled.
extern "C" int32_t OhosCursorSetVisible(bool visible);

// Queries the system pointer position in window px. Non-zero when unavailable.
extern "C" int32_t OhosPointerWindowLocation(double* x, double* y);

// One-line counters describing how many cursor images the platform accepted.
extern "C" std::string OhosCursorSummary();