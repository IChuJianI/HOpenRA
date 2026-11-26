#pragma once

#include <string>

void StatusLine(const char* fmt, ...) __attribute__((format(printf, 1, 2)));
std::string StatusText();
