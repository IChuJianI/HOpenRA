#include "cursor.h"
#include "status.h"

#include <atomic>
#include <cstdio>
#include <dlfcn.h>
#include <mutex>
#include <string>

// The multimodalinput and pixelmap entry points are resolved at runtime: the
// cursor plane is only present on desktop-class devices, and a hard link would
// make the whole library fail to load where they are missing.

struct OH_PixelmapNative;
struct OH_Pixelmap_InitializationOptions;
struct Input_CustomCursor;
struct Input_CursorConfig;

namespace {
constexpr int32_t InputSuccess = 0;
constexpr int32_t PixelFormatBgra8888 = 4;
constexpr int32_t PixelmapAlphaUnpremultiplied = 3;
constexpr int32_t PointerStyleDefault = 0;
constexpr int32_t MaxCursorSize = 256;

using SetPointerVisibleFn = int32_t (*)(bool);
using SetPointerStyleFn = int32_t (*)(int32_t, int32_t);
using PointerLocationFn = int32_t (*)(int32_t*, double*, double*);
using SetCustomCursorFn = int32_t (*)(int32_t, Input_CustomCursor*, Input_CursorConfig*);
using CustomCursorCreateFn = Input_CustomCursor* (*)(OH_PixelmapNative*, int32_t, int32_t);
using CustomCursorDestroyFn = void (*)(Input_CustomCursor**);
using CursorConfigCreateFn = Input_CursorConfig* (*)(bool);
using CursorConfigDestroyFn = void (*)(Input_CursorConfig**);

using OptionsCreateFn = int32_t (*)(OH_Pixelmap_InitializationOptions**);
using OptionsSetUintFn = int32_t (*)(OH_Pixelmap_InitializationOptions*, uint32_t);
using OptionsSetIntFn = int32_t (*)(OH_Pixelmap_InitializationOptions*, int32_t);
using OptionsReleaseFn = int32_t (*)(OH_Pixelmap_InitializationOptions*);
using PixelmapCreateFn = int32_t (*)(uint8_t*, size_t, OH_Pixelmap_InitializationOptions*, OH_PixelmapNative**);
using PixelmapReleaseFn = int32_t (*)(OH_PixelmapNative*);

struct CursorImage {
    OH_PixelmapNative* pixelmap = nullptr;
    // The input service copies the image, so the custom cursor object can be
    // created once and reused instead of being rebuilt for every animation frame.
    Input_CustomCursor* customCursor = nullptr;
    int32_t hotspotX = 0;
    int32_t hotspotY = 0;
};

struct State {
    std::mutex mutex;
    bool resolved = false;
    bool available = false;
    std::atomic<int32_t> windowId { -1 };
    // Window origin on the screen, in px, so the system pointer position can be
    // translated into window coordinates.
    std::atomic<int32_t> originX { 0 };
    std::atomic<int32_t> originY { 0 };
    bool customActive = false;
    bool showFailed = false;
    bool pointerVisible = true;
    bool loggedFirstShow = false;
    int64_t lastHandle = 0;
    Input_CursorConfig* cursorConfig = nullptr;
    int32_t createdCount = 0;
    int32_t failedCount = 0;
    int32_t failureLogs = 0;
    char lastFailure[160] = {};

    SetPointerVisibleFn setPointerVisible = nullptr;
    SetPointerStyleFn setPointerStyle = nullptr;
    PointerLocationFn pointerLocation = nullptr;
    SetCustomCursorFn setCustomCursor = nullptr;
    CustomCursorCreateFn customCursorCreate = nullptr;
    CustomCursorDestroyFn customCursorDestroy = nullptr;
    CursorConfigCreateFn cursorConfigCreate = nullptr;
    CursorConfigDestroyFn cursorConfigDestroy = nullptr;
    OptionsCreateFn optionsCreate = nullptr;
    OptionsSetUintFn optionsSetWidth = nullptr;
    OptionsSetUintFn optionsSetHeight = nullptr;
    OptionsSetIntFn optionsSetFormat = nullptr;
    OptionsSetIntFn optionsSetAlpha = nullptr;
    OptionsReleaseFn optionsRelease = nullptr;
    PixelmapCreateFn pixelmapCreate = nullptr;
    PixelmapReleaseFn pixelmapRelease = nullptr;
};

State& S() {
    static State state;
    return state;
}

template <typename T>
bool ResolveSymbol(void* handle, const char* name, T& target) {
    target = reinterpret_cast<T>(dlsym(handle, name));
    return target != nullptr;
}

// Called with the state mutex held.
bool Resolve(State& s) {
    if (s.resolved) {
        return s.available;
    }
    s.resolved = true;

    void* input = dlopen("libohinput.so", RTLD_NOW);
    if (input == nullptr) {
        const char* reason = dlerror();
        StatusLine("cursor: libohinput.so unavailable (%s)", reason != nullptr ? reason : "unknown");
        return false;
    }
    void* pixelmap = dlopen("libpixelmap.so", RTLD_NOW);
    if (pixelmap == nullptr) {
        const char* reason = dlerror();
        StatusLine("cursor: libpixelmap.so unavailable (%s)", reason != nullptr ? reason : "unknown");
        return false;
    }

    const bool ok =
        ResolveSymbol(input, "OH_Input_SetPointerVisible", s.setPointerVisible) &&
        ResolveSymbol(input, "OH_Input_SetPointerStyle", s.setPointerStyle) &&
        ResolveSymbol(input, "OH_Input_SetCustomCursor", s.setCustomCursor) &&
        ResolveSymbol(input, "OH_Input_CustomCursor_Create", s.customCursorCreate) &&
        ResolveSymbol(input, "OH_Input_CustomCursor_Destroy", s.customCursorDestroy) &&
        ResolveSymbol(input, "OH_Input_CursorConfig_Create", s.cursorConfigCreate) &&
        ResolveSymbol(input, "OH_Input_CursorConfig_Destroy", s.cursorConfigDestroy) &&
        ResolveSymbol(pixelmap, "OH_PixelmapInitializationOptions_Create", s.optionsCreate) &&
        ResolveSymbol(pixelmap, "OH_PixelmapInitializationOptions_SetWidth", s.optionsSetWidth) &&
        ResolveSymbol(pixelmap, "OH_PixelmapInitializationOptions_SetHeight", s.optionsSetHeight) &&
        ResolveSymbol(pixelmap, "OH_PixelmapInitializationOptions_SetPixelFormat", s.optionsSetFormat) &&
        ResolveSymbol(pixelmap, "OH_PixelmapInitializationOptions_SetAlphaType", s.optionsSetAlpha) &&
        ResolveSymbol(pixelmap, "OH_PixelmapInitializationOptions_Release", s.optionsRelease) &&
        ResolveSymbol(pixelmap, "OH_PixelmapNative_CreatePixelmap", s.pixelmapCreate) &&
        ResolveSymbol(pixelmap, "OH_PixelmapNative_Release", s.pixelmapRelease);

    if (!ok) {
        StatusLine("cursor: multimodalinput symbols missing");
        return false;
    }

    // Optional: only used to double-check the unit of the ArkUI mouse events.
    ResolveSymbol(input, "OH_Input_GetPointerLocation", s.pointerLocation);

    s.available = true;
    StatusLine("cursor: custom cursor plane available");
    return true;
}

OH_PixelmapNative* CreatePixelmap(State& s, const uint8_t* bgra, int32_t width, int32_t height, int32_t* outRc) {
    OH_Pixelmap_InitializationOptions* options = nullptr;
    if (s.optionsCreate(&options) != InputSuccess || options == nullptr) {
        if (outRc != nullptr) {
            *outRc = -1000;
        }
        return nullptr;
    }
    s.optionsSetWidth(options, static_cast<uint32_t>(width));
    s.optionsSetHeight(options, static_cast<uint32_t>(height));
    s.optionsSetFormat(options, PixelFormatBgra8888);
    s.optionsSetAlpha(options, PixelmapAlphaUnpremultiplied);

    OH_PixelmapNative* pixelmap = nullptr;
    const size_t length = static_cast<size_t>(width) * static_cast<size_t>(height) * 4;
    const int32_t rc = s.pixelmapCreate(const_cast<uint8_t*>(bgra), length, options, &pixelmap);
    s.optionsRelease(options);
    if (outRc != nullptr) {
        *outRc = rc;
    }
    if (rc != InputSuccess || pixelmap == nullptr) {
        return nullptr;
    }
    return pixelmap;
}

// Called with the state mutex held. Individual cursor images are created in
// bulk while the mod loads, so a ring buffer of them would bury the rest of
// the status; the counters are shown live instead.
void NoteCreateFailure(State& s, const char* reason, int32_t rc, int32_t width, int32_t height,
                       int32_t hotspotX, int32_t hotspotY) {
    ++s.failedCount;
    snprintf(s.lastFailure, sizeof(s.lastFailure), "%s rc=%d %dx%d anchor=%d,%d",
             reason, rc, width, height, hotspotX, hotspotY);
    if (s.failureLogs < 3) {
        ++s.failureLogs;
        StatusLine("cursor: create failed %s", s.lastFailure);
    }
}
}

extern "C" void OhosCursorSetWindowId(int32_t windowId) {
    S().windowId.store(windowId);
}

extern "C" int32_t OhosCursorWindowId() {
    return S().windowId.load();
}

extern "C" void OhosCursorSetWindowOrigin(int32_t left, int32_t top) {
    State& s = S();
    if (s.originX.load() == left && s.originY.load() == top) {
        return;
    }
    s.originX.store(left);
    s.originY.store(top);
    StatusLine("input: window origin %d,%d", left, top);
}

extern "C" std::string OhosCursorSummary() {
    State& s = S();
    std::lock_guard<std::mutex> lock(s.mutex);
    char buf[256];
    if (s.lastFailure[0] != '\0') {
        snprintf(buf, sizeof(buf), "cursor: images ok=%d fail=%d last=%s", s.createdCount, s.failedCount,
                 s.lastFailure);
    } else {
        snprintf(buf, sizeof(buf), "cursor: images ok=%d fail=%d", s.createdCount, s.failedCount);
    }
    return std::string(buf);
}

extern "C" int64_t OhosCursorCreate(const uint8_t* bgra, int32_t width, int32_t height,
                                    int32_t hotspotX, int32_t hotspotY) {
    State& s = S();
    std::lock_guard<std::mutex> lock(s.mutex);
    if (!Resolve(s)) {
        NoteCreateFailure(s, "libs", 0, width, height, hotspotX, hotspotY);
        return 0;
    }
    if (s.windowId.load() < 0) {
        NoteCreateFailure(s, "no-window", 0, width, height, hotspotX, hotspotY);
        return 0;
    }
    if (bgra == nullptr || width <= 0 || height <= 0 || width > MaxCursorSize || height > MaxCursorSize) {
        NoteCreateFailure(s, "size", 0, width, height, hotspotX, hotspotY);
        return 0;
    }

    int32_t rc = 0;
    OH_PixelmapNative* pixelmap = CreatePixelmap(s, bgra, width, height, &rc);
    if (pixelmap == nullptr) {
        NoteCreateFailure(s, "pixelmap", rc, width, height, hotspotX, hotspotY);
        return 0;
    }

    auto* image = new CursorImage();
    image->pixelmap = pixelmap;
    image->hotspotX = hotspotX;
    image->hotspotY = hotspotY;
    if (++s.createdCount == 1) {
        StatusLine("cursor: image %dx%d anchor=%d,%d ok", width, height, hotspotX, hotspotY);
    }
    return reinterpret_cast<int64_t>(image);
}

extern "C" int32_t OhosCursorShow(int64_t handle) {
    State& s = S();
    std::lock_guard<std::mutex> lock(s.mutex);
    if (!Resolve(s) || s.windowId.load() < 0) {
        return 0;
    }
    auto* image = reinterpret_cast<CursorImage*>(handle);
    if (image == nullptr || image->pixelmap == nullptr) {
        return 0;
    }
    // Animated cursors call Show for every frame; re-applying the same image
    // would only repeat the input-service round trip.
    if (s.customActive && !s.showFailed && s.lastHandle == handle) {
        return 1;
    }

    if (image->customCursor == nullptr) {
        image->customCursor = s.customCursorCreate(image->pixelmap, image->hotspotX, image->hotspotY);
        if (image->customCursor == nullptr) {
            StatusLine("cursor: custom cursor create failed");
            return 0;
        }
    }
    if (s.cursorConfig == nullptr) {
        s.cursorConfig = s.cursorConfigCreate(false);
        if (s.cursorConfig == nullptr) {
            StatusLine("cursor: cursor config create failed");
            return 0;
        }
    }

    const int32_t rc = s.setCustomCursor(s.windowId.load(), image->customCursor, s.cursorConfig);

    if (rc != InputSuccess) {
        // The game skips its software cursor once an image was created, so an
        // arrow must stay on screen if the pointer plane rejects the image.
        s.showFailed = true;
        s.setPointerStyle(s.windowId.load(), PointerStyleDefault);
        StatusLine("cursor: SetCustomCursor rc=%d", rc);
        return 0;
    }

    s.customActive = true;
    s.showFailed = false;
    s.lastHandle = handle;
    // A hidden pointer would hide the custom image as well.
    if (!s.pointerVisible) {
        s.setPointerVisible(true);
        s.pointerVisible = true;
    }
    if (!s.loggedFirstShow) {
        s.loggedFirstShow = true;
        StatusLine("cursor: custom cursor active");
    }
    return 1;
}

extern "C" void OhosCursorShowDefault() {
    State& s = S();
    std::lock_guard<std::mutex> lock(s.mutex);
    if (!Resolve(s) || s.windowId.load() < 0) {
        return;
    }
    // The game asked for no hardware cursor: either it hides the pointer or it
    // paints its own software cursor, so the system arrow must not overlay it.
    s.customActive = false;
    s.lastHandle = 0;
    const int32_t rc = s.setPointerStyle(s.windowId.load(), PointerStyleDefault);
    if (rc != InputSuccess) {
        StatusLine("cursor: SetPointerStyle rc=%d", rc);
    }
    if (s.pointerVisible) {
        if (s.setPointerVisible(false) == InputSuccess) {
            s.pointerVisible = false;
        }
    }
}

extern "C" void OhosCursorDestroy(int64_t handle) {
    State& s = S();
    std::lock_guard<std::mutex> lock(s.mutex);
    auto* image = reinterpret_cast<CursorImage*>(handle);
    if (image == nullptr) {
        return;
    }
    if (s.lastHandle == handle) {
        s.lastHandle = 0;
    }
    if (image->customCursor != nullptr) {
        s.customCursorDestroy(&image->customCursor);
    }
    if (image->pixelmap != nullptr && s.pixelmapRelease != nullptr) {
        s.pixelmapRelease(image->pixelmap);
    }
    delete image;
}

extern "C" void OhosCursorReset() {
    State& s = S();
    std::lock_guard<std::mutex> lock(s.mutex);
    s.customActive = false;
    s.showFailed = false;
    s.lastHandle = 0;
    if (!Resolve(s) || s.windowId.load() < 0) {
        return;
    }
    const int32_t rc = s.setPointerStyle(s.windowId.load(), PointerStyleDefault);
    if (rc != InputSuccess) {
        StatusLine("cursor: reset style rc=%d", rc);
    }
}

// The system pointer in window pixels, or non-zero when unavailable. This is
// the position the compositor draws the cursor at, so it is the authoritative
// input coordinate: window origin removed, screen pixels kept.
extern "C" int32_t OhosPointerWindowLocation(double* x, double* y) {
    State& s = S();
    double px = 0.0;
    double py = 0.0;
    int32_t rc;
    {
        std::lock_guard<std::mutex> lock(s.mutex);
        if (!Resolve(s) || s.pointerLocation == nullptr) {
            return -1;
        }
        int32_t displayId = 0;
        rc = s.pointerLocation(&displayId, &px, &py);
    }
    if (rc != InputSuccess) {
        return rc;
    }
    *x = px - static_cast<double>(s.originX.load());
    *y = py - static_cast<double>(s.originY.load());
    return 0;
}

extern "C" int32_t OhosCursorSetVisible(bool visible) {
    State& s = S();
    std::lock_guard<std::mutex> lock(s.mutex);
    if (!Resolve(s)) {
        return -1;
    }
    if (!visible && (s.customActive || s.showFailed)) {
        // The game's own cursor is already on the pointer plane, or it tried to
        // be and failed — in either case the system arrow must stay visible.
        return 0;
    }
    const int32_t rc = s.setPointerVisible(visible);
    if (rc == InputSuccess) {
        s.pointerVisible = visible;
    }
    StatusLine("input: pointer %s rc=%d", visible ? "visible" : "hidden", rc);
    return rc;
}