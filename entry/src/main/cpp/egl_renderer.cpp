#include "egl_renderer.h"

#include "ohos_input.h"
#include "status.h"

#include <native_window/external_window.h>

#include <cstring>
#include <mutex>

namespace {
std::mutex g_windowMutex;
OHNativeWindow* g_window = nullptr;
float g_windowScale = 1.0f;

// Single-producer (ArkUI thread) / single-consumer (engine main thread) ring buffer.
constexpr int kInputCapacity = 256;

std::mutex g_inputMutex;
OhosInputEvent g_inputEvents[kInputCapacity];
int g_inputHead = 0;
int g_inputCount = 0;

std::mutex g_surfaceSizeMutex;
int32_t g_surfaceWidth = 0;
int32_t g_surfaceHeight = 0;
bool g_surfaceSizePending = false;
}

bool RenderStart(uint64_t surfaceId) {
    std::lock_guard<std::mutex> lock(g_windowMutex);
    if (g_window != nullptr) {
        return true;
    }

    OHNativeWindow* window = nullptr;
    int32_t rc = OH_NativeWindow_CreateNativeWindowFromSurfaceId(surfaceId, &window);
    if (rc != 0 || window == nullptr) {
        StatusLine("egl: CreateNativeWindowFromSurfaceId failed rc=%d", rc);
        return false;
    }

    g_window = window;
    StatusLine("egl: native window ready surface=%llu", static_cast<unsigned long long>(surfaceId));
    return true;
}

void RenderStop() {
    std::lock_guard<std::mutex> lock(g_windowMutex);
    if (g_window != nullptr) {
        OH_NativeWindow_DestroyNativeWindow(g_window);
        g_window = nullptr;
        StatusLine("egl: native window destroyed");
    }
}

void* RenderNativeWindow() {
    std::lock_guard<std::mutex> lock(g_windowMutex);
    return g_window;
}

void RenderSetWindowScale(float scale) {
    std::lock_guard<std::mutex> lock(g_windowMutex);
    if (scale < 0.5f || scale > 4.0f) {
        scale = 1.0f;
    }
    g_windowScale = scale;
}

extern "C" float OhosWindowScale() {
    std::lock_guard<std::mutex> lock(g_windowMutex);
    return g_windowScale;
}

void PushInputEvent(int32_t kind, int32_t code, int32_t mods, float x, float y) {
    std::lock_guard<std::mutex> lock(g_inputMutex);
    if (g_inputCount == kInputCapacity) {
        // Drop the oldest event so the newest input is always delivered.
        g_inputHead = (g_inputHead + 1) % kInputCapacity;
        g_inputCount--;
    }

    const int index = (g_inputHead + g_inputCount) % kInputCapacity;
    g_inputEvents[index] = OhosInputEvent{kind, code, mods, x, y};
    g_inputCount++;
}

void RenderPushSurfaceSize(int32_t width, int32_t height) {
    if (width <= 0 || height <= 0) {
        return;
    }

    std::lock_guard<std::mutex> lock(g_surfaceSizeMutex);
    g_surfaceWidth = width;
    g_surfaceHeight = height;
    g_surfaceSizePending = true;
}

extern "C" int OhosTakeSurfaceResize(int32_t* width, int32_t* height) {
    std::lock_guard<std::mutex> lock(g_surfaceSizeMutex);
    if (!g_surfaceSizePending) {
        return 0;
    }

    *width = g_surfaceWidth;
    *height = g_surfaceHeight;
    g_surfaceSizePending = false;
    return 1;
}

extern "C" int OhosPollInput(OhosInputEvent* events, int32_t max) {
    std::lock_guard<std::mutex> lock(g_inputMutex);
    const int count = g_inputCount < max ? g_inputCount : max;
    for (int i = 0; i < count; i++) {
        const int index = (g_inputHead + i) % kInputCapacity;
        events[i] = g_inputEvents[index];
    }

    g_inputHead = (g_inputHead + count) % kInputCapacity;
    g_inputCount -= count;
    return count;
}