#include "status.h"

#include <hilog/log.h>

#include <cstdarg>
#include <cstdio>
#include <mutex>

namespace {
std::mutex g_mutex;
std::string g_text;
constexpr size_t MAX_STATUS_BYTES = 8192;
}

void StatusLine(const char* fmt, ...) {
    char buf[1024];
    va_list args;
    va_start(args, fmt);
    vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);

    OH_LOG_Print(LOG_APP, LOG_INFO, 0x0F0F, "OpenRA", "%{public}s", buf);

    std::lock_guard<std::mutex> lock(g_mutex);
    g_text.append(buf);
    g_text.push_back('\n');
    if (g_text.size() > MAX_STATUS_BYTES) {
        g_text.erase(0, g_text.size() - MAX_STATUS_BYTES);
        size_t nl = g_text.find('\n');
        if (nl != std::string::npos) {
            g_text.erase(0, nl + 1);
        }
    }
}

std::string StatusText() {
    std::lock_guard<std::mutex> lock(g_mutex);
    return g_text;
}
