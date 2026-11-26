#include <napi/native_api.h>

#include "cursor.h"
#include "dotnet_host.h"
#include "egl_renderer.h"
#include "status.h"

#include <cmath>
#include <cstdlib>
#include <dlfcn.h>
#include <string>
#include <vector>

namespace {
std::string ToString(napi_env env, napi_value value) {
    size_t length = 0;
    napi_get_value_string_utf8(env, value, nullptr, 0, &length);
    std::vector<char> buffer(length + 1, '\0');
    napi_get_value_string_utf8(env, value, buffer.data(), buffer.size(), &length);
    return std::string(buffer.data(), length);
}

napi_value MakeInt32(napi_env env, int32_t value) {
    napi_value result = nullptr;
    napi_create_int32(env, value, &result);
    return result;
}

// ArkUI documents MouseEvent.x/y as vp relative to the component, while the
// engine hit-tests in window pixels divided by its UI scale. Instead of
// trusting the unit and origin of the event stream, the authoritative anchor is
// the system pointer position: it is exactly where the compositor draws the
// cursor, so a click lands under what the player sees no matter how the window
// density, UI scale or window origin are configured. The ArkUI coordinates
// remain as a fallback, and a one-shot calibration records which unit they use.
constexpr int CalibUnknown = 0;
constexpr int CalibVp = 1;
constexpr int CalibPx = 2;
int g_pointerCalib = CalibUnknown;
int g_calibAttempts = 0;
int g_mouseLogs = 0;
int g_moveCount = 0;
int g_pointerFailLogs = 0;
int g_scrollLogs = 0;
bool g_pointerSourceLogged = false;

float EventPxFactor() {
    // ArkUI documents vp; a calibration sample can override that.
    if (g_pointerCalib == CalibPx) {
        return 1.0f;
    }
    const float scale = OhosWindowScale();
    return scale > 0.1f ? scale : 1.0f;
}

void TryCalibratePointer(double x, double y, double px, double py) {
    if (g_pointerCalib != CalibUnknown || g_calibAttempts >= 6) {
        return;
    }
    // Near the window origin the ratio is too small to classify safely.
    if (std::fabs(x) < 150.0 || std::fabs(y) < 150.0) {
        return;
    }
    ++g_calibAttempts;

    const double ratio = px / x;
    const double density = static_cast<double>(OhosWindowScale());
    const char* verdict = "unclear";
    if (ratio > 0.75 && ratio < 1.35) {
        g_pointerCalib = CalibPx;
        verdict = "surface px";
    } else if (density > 0.1 && ratio > density * 0.75 && ratio < density * 1.35) {
        g_pointerCalib = CalibVp;
        verdict = "vp";
    } else if (g_calibAttempts >= 6) {
        g_pointerCalib = CalibVp;
        verdict = "vp by default";
    }
    StatusLine("input: event=(%.0f,%.0f) pointerPx=(%.0f,%.0f) ratio=%.2f density=%.2f -> %s",
               x, y, px, py, ratio, density, verdict);
}

// Queues one mouse event in window pixels and reports whether the system
// pointer provided it. The code/modifier fields carry the wheel tick counts
// for scroll events.
bool PushMousePosition(int32_t kind, int32_t button, double x, double y, double* outX, double* outY,
                       int32_t mods = 0) {
    double px = 0.0;
    double py = 0.0;
    const bool havePointer = OhosPointerWindowLocation(&px, &py) == 0;
    if (havePointer) {
        if (!g_pointerSourceLogged) {
            g_pointerSourceLogged = true;
            StatusLine("input: clicks anchored to the system pointer");
        }
        TryCalibratePointer(x, y, px, py);
    } else {
        const float factor = EventPxFactor();
        px = x * factor;
        py = y * factor;
        if (g_pointerFailLogs < 3) {
            ++g_pointerFailLogs;
            StatusLine("input: pointer position unavailable, using arkui event");
        }
    }

    PushInputEvent(kind, button, mods, static_cast<float>(px), static_cast<float>(py));
    if (outX != nullptr) {
        *outX = px;
    }
    if (outY != nullptr) {
        *outY = py;
    }
    return havePointer;
}

napi_value StartEngine(napi_env env, napi_callback_info info) {
    size_t argc = 5;
    napi_value argv[5] = {nullptr, nullptr, nullptr, nullptr, nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    if (argc < 3) {
        StatusLine("engine: startEngine needs (surfaceId, dotnetRoot, supportDir, scale, language)");
        return MakeInt32(env, -1);
    }

    const std::string surfaceId = ToString(env, argv[0]);
    const std::string dotnetRoot = ToString(env, argv[1]);
    const std::string supportDir = ToString(env, argv[2]);
    double scale = 1.0;
    if (argc >= 4) {
        napi_get_value_double(env, argv[3], &scale);
    }
    const std::string language = argc >= 5 ? ToString(env, argv[4]) : "";
    RenderSetWindowScale(static_cast<float>(scale));
    StatusLine("engine: start surface=%s scale=%.3f", surfaceId.c_str(), scale);

    int base = 10;
    if (surfaceId.size() > 2 && surfaceId[0] == '0' && (surfaceId[1] == 'x' || surfaceId[1] == 'X')) {
        base = 16;
    }
    uint64_t id = strtoull(surfaceId.c_str(), nullptr, base);
    if (id == 0) {
        StatusLine("engine: invalid surface id");
        return MakeInt32(env, -2);
    }

    if (!RenderStart(id)) {
        return MakeInt32(env, -3);
    }

    DotnetStart(dotnetRoot, supportDir, RenderNativeWindow(), language);
    return MakeInt32(env, 0);
}

napi_value StopEngine(napi_env env, napi_callback_info info) {
    (void)env;
    (void)info;
    StatusLine("engine: stop requested");
    RenderStop();
    return nullptr;
}

napi_value GetStatus(napi_env env, napi_callback_info info) {
    (void)info;
    std::string text = StatusText();
    text += OhosCursorSummary();
    text.push_back('\n');

    // The OpenAL shim keeps its own diagnostics; append them once it is loaded.
    void* audioLib = dlopen("libsoft_oal.so", RTLD_NOW | RTLD_NOLOAD);
    if (audioLib == nullptr)
        audioLib = dlopen("libsoft_oal.so", RTLD_NOW | RTLD_LOCAL);
    if (audioLib != nullptr) {
        auto audioStatus = reinterpret_cast<const char* (*)()>(
            dlsym(audioLib, "OhosAudioStatusText"));
        if (audioStatus != nullptr) {
            const char* audio = audioStatus();
            if (audio != nullptr && audio[0] != '\0') {
                text += "== audio ==\n";
                text += audio;
            }
        }
    }

    napi_value result = nullptr;
    napi_create_string_utf8(env, text.c_str(), text.size(), &result);
    return result;
}

napi_value PostKey(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value argv[4] = {nullptr, nullptr, nullptr, nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    int32_t type = 0;
    int32_t code = 0;
    int32_t mods = 0;
    int32_t text = 0;
    if (argc >= 3) {
        napi_get_value_int32(env, argv[0], &type);
        napi_get_value_int32(env, argv[1], &code);
        napi_get_value_int32(env, argv[2], &mods);
    }
    if (argc >= 4) {
        napi_get_value_int32(env, argv[3], &text);
    }

    // 1 = key down, 2 = key up (OhosInputEventKind). The character the
    // compositor produced (shift/caps/layout applied) rides in the unused
    // x field so the managed side does not have to reconstruct it.
    if (type == 1 || type == 2) {
        PushInputEvent(type, code, mods, static_cast<float>(text), 0.0f);
    }

    return nullptr;
}

napi_value PostMouse(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value argv[4] = {nullptr, nullptr, nullptr, nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    double x = 0.0;
    double y = 0.0;
    int32_t button = 0;
    int32_t action = 0;
    if (argc >= 4) {
        napi_get_value_double(env, argv[0], &x);
        napi_get_value_double(env, argv[1], &y);
        napi_get_value_int32(env, argv[2], &button);
        napi_get_value_int32(env, argv[3], &action);
    }

    // 3 = button down, 4 = button up (OhosInputEventKind).
    int32_t kind = 0;
    if (action == 1) {
        kind = 3;
    } else if (action == 2) {
        kind = 4;
    }

    if (kind != 0) {
        double sx = 0.0;
        double sy = 0.0;
        const bool fromPointer = PushMousePosition(kind, button, x, y, &sx, &sy);
        if (g_mouseLogs < 24) {
            ++g_mouseLogs;
            StatusLine("input: mouse %s b=%d ev=(%.0f,%.0f) send=(%.0f,%.0f) src=%s moves=%d",
                       kind == 3 ? "down" : "up", button, x, y, sx, sy,
                       fromPointer ? "pointer" : "arkui", g_moveCount);
        }
    }

    return nullptr;
}

napi_value PostSurfaceResize(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value argv[2] = {nullptr, nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    int32_t width = 0;
    int32_t height = 0;
    if (argc >= 2) {
        napi_get_value_int32(env, argv[0], &width);
        napi_get_value_int32(env, argv[1], &height);
    }

    RenderPushSurfaceSize(width, height);
    StatusLine("input: surface resize %dx%d", width, height);
    return nullptr;
}

napi_value PostMouseMove(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value argv[2] = {nullptr, nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    double x = 0.0;
    double y = 0.0;
    if (argc >= 2) {
        napi_get_value_double(env, argv[0], &x);
        napi_get_value_double(env, argv[1], &y);
    }

    ++g_moveCount;
    PushMousePosition(5, 0, x, y, nullptr, nullptr);
    return nullptr;
}

napi_value PostScroll(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value argv[4] = {nullptr, nullptr, nullptr, nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    double x = 0.0;
    double y = 0.0;
    double hTicks = 0.0;
    double vTicks = 0.0;
    if (argc >= 4) {
        napi_get_value_double(env, argv[0], &x);
        napi_get_value_double(env, argv[1], &y);
        napi_get_value_double(env, argv[2], &hTicks);
        napi_get_value_double(env, argv[3], &vTicks);
    }

    // One wheel detent is a single engine tick; clamp a burst so a single
    // event cannot jump the camera or a list to the end.
    int32_t dx = static_cast<int32_t>(std::lround(hTicks));
    int32_t dy = static_cast<int32_t>(std::lround(vTicks));
    if (dx > 3) dx = 3;
    if (dx < -3) dx = -3;
    if (dy > 3) dy = 3;
    if (dy < -3) dy = -3;
    if (dx == 0 && dy == 0) {
        return nullptr;
    }

    double sx = 0.0;
    double sy = 0.0;
    const bool fromPointer = PushMousePosition(6, dy, x, y, &sx, &sy, dx);
    if (g_scrollLogs < 12) {
        ++g_scrollLogs;
        StatusLine("input: scroll ticks=(%d,%d) at=(%.0f,%.0f) src=%s",
                   dx, dy, sx, sy, fromPointer ? "pointer" : "arkui");
    }
    return nullptr;
}

napi_value SetPointerVisible(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value argv[1] = {nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    bool visible = true;
    if (argc >= 1) {
        napi_get_value_bool(env, argv[0], &visible);
    }

    return MakeInt32(env, OhosCursorSetVisible(visible));
}

napi_value SetCursorWindowId(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value argv[1] = {nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    int32_t id = -1;
    if (argc >= 1) {
        napi_get_value_int32(env, argv[0], &id);
    }

    OhosCursorSetWindowId(id);
    StatusLine("cursor: window id %d", id);
    return nullptr;
}

napi_value ResetCursor(napi_env env, napi_callback_info info) {
    (void)info;
    OhosCursorReset();
    StatusLine("cursor: reset to system pointer");
    return nullptr;
}

napi_value SetWindowOrigin(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value argv[2] = {nullptr, nullptr};
    napi_get_cb_info(env, info, &argc, argv, nullptr, nullptr);
    int32_t left = 0;
    int32_t top = 0;
    if (argc >= 2) {
        napi_get_value_int32(env, argv[0], &left);
        napi_get_value_int32(env, argv[1], &top);
    }

    OhosCursorSetWindowOrigin(left, top);
    return nullptr;
}

napi_value Init(napi_env env, napi_value exports) {
    napi_property_descriptor descriptors[] = {
        {"startEngine", nullptr, StartEngine, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"stopEngine", nullptr, StopEngine, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"getStatus", nullptr, GetStatus, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"postKey", nullptr, PostKey, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"postMouse", nullptr, PostMouse, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"postMouseMove", nullptr, PostMouseMove, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"postScroll", nullptr, PostScroll, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"postSurfaceResize", nullptr, PostSurfaceResize, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"setPointerVisible", nullptr, SetPointerVisible, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"setCursorWindowId", nullptr, SetCursorWindowId, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"setWindowOrigin", nullptr, SetWindowOrigin, nullptr, nullptr, nullptr, napi_default, nullptr},
        {"resetCursor", nullptr, ResetCursor, nullptr, nullptr, nullptr, napi_default, nullptr},
    };
    napi_define_properties(env, exports, sizeof(descriptors) / sizeof(descriptors[0]), descriptors);
    return exports;
}

napi_module g_entryModule = {
    1,
    0,
    nullptr,
    Init,
    "entry",
    nullptr,
    {},
};
}

extern "C" __attribute__((constructor)) void RegisterEntryModule(void) {
    napi_module_register(&g_entryModule);
}