#pragma once

#include <cstdint>

// Input event kinds shared with OpenRA.Platforms.Ohos (OhosInputEventKind).
struct OhosInputEvent {
    int32_t kind;
    int32_t code;
    int32_t mods;
    float x;
    float y;
};