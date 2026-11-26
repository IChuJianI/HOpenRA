#pragma once

#include <cstdint>

// Creates and owns the OHNativeWindow for the XComponent surface.
// The window is handed to the managed engine, which creates its own EGL surface on it.
bool RenderStart(uint64_t surfaceId);
void RenderStop();
void* RenderNativeWindow();

// Display density (px per vp) used as the engine UI scale so ArkUI input
// coordinates (vp) match the engine's effective window coordinates.
void RenderSetWindowScale(float scale);

// The scale last published by ArkTS.
extern "C" float OhosWindowScale();

// Latest XComponent surface size reported by ArkUI. The engine polls this once
// per frame so it can rebuild its EGL surface at the new size.
void RenderPushSurfaceSize(int32_t width, int32_t height);

// Input events forwarded from ArkUI into the engine (kinds match OhosInputEventKind in managed code).
void PushInputEvent(int32_t kind, int32_t code, int32_t mods, float x, float y);