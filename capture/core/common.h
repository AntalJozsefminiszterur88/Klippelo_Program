// Shared small utilities: monotonic clock, precise sleep, logging.
#pragma once

#include <cstdint>
#include <functional>
#include <string>

namespace kc {

// Monotonic time in microseconds. Every timestamp in the engine derives from this clock,
// which is what keeps audio and video on one timeline.
int64_t now_us();

// Sleeps until the given monotonic time. Coarse sleep first, then yields for the last
// stretch, so 120+ fps pacing does not depend on the OS timer granularity.
void sleep_until_us(int64_t target_us);

enum class LogLevel { Info, Warn, Error };

// printf-style logging. Lines go to stderr and to the optional sink (the IPC channel).
void logf(LogLevel level, const char* fmt, ...)
#if defined(__GNUC__)
    __attribute__((format(printf, 2, 3)))
#endif
    ;

void set_log_sink(std::function<void(LogLevel, const std::string&)> sink);

std::string ff_error(int errnum);

// Local time formatted as "yyyy-MM-dd_HH-mm-ss" (the format the clip merger parses).
std::string local_timestamp_for_filename();
// UTC time formatted as ISO-8601 ("2026-12-27T18:22:29.000000Z").
std::string utc_iso8601_now();

}  // namespace kc

#define KC_INFO(...) ::kc::logf(::kc::LogLevel::Info, __VA_ARGS__)
#define KC_WARN(...) ::kc::logf(::kc::LogLevel::Warn, __VA_ARGS__)
#define KC_ERROR(...) ::kc::logf(::kc::LogLevel::Error, __VA_ARGS__)
