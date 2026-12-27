#include "core/common.h"

#include <chrono>
#include <cstdarg>
#include <cstdio>
#include <ctime>
#include <mutex>
#include <thread>

extern "C" {
#include <libavutil/error.h>
}

namespace kc {

namespace {
std::mutex g_log_mutex;
std::function<void(LogLevel, const std::string&)> g_log_sink;

const char* level_name(LogLevel level) {
    switch (level) {
        case LogLevel::Info: return "info";
        case LogLevel::Warn: return "warn";
        default: return "error";
    }
}

std::tm to_local(std::time_t t) {
    std::tm out{};
#if defined(_WIN32)
    localtime_s(&out, &t);
#else
    localtime_r(&t, &out);
#endif
    return out;
}

std::tm to_utc(std::time_t t) {
    std::tm out{};
#if defined(_WIN32)
    gmtime_s(&out, &t);
#else
    gmtime_r(&t, &out);
#endif
    return out;
}
}  // namespace

int64_t now_us() {
    using namespace std::chrono;
    return duration_cast<microseconds>(steady_clock::now().time_since_epoch()).count();
}

void sleep_until_us(int64_t target_us) {
    for (;;) {
        const int64_t remaining = target_us - now_us();
        if (remaining <= 0) {
            return;
        }
        if (remaining > 2000) {
            std::this_thread::sleep_for(std::chrono::microseconds(remaining - 1500));
        } else {
            std::this_thread::yield();
        }
    }
}

void logf(LogLevel level, const char* fmt, ...) {
    char buffer[2048];
    va_list args;
    va_start(args, fmt);
    std::vsnprintf(buffer, sizeof(buffer), fmt, args);
    va_end(args);

    std::function<void(LogLevel, const std::string&)> sink;
    {
        std::lock_guard<std::mutex> lock(g_log_mutex);
        std::fprintf(stderr, "[klipper-capture][%s] %s\n", level_name(level), buffer);
        std::fflush(stderr);
        sink = g_log_sink;
    }
    if (sink) {
        sink(level, buffer);
    }
}

void set_log_sink(std::function<void(LogLevel, const std::string&)> sink) {
    std::lock_guard<std::mutex> lock(g_log_mutex);
    g_log_sink = std::move(sink);
}

std::string ff_error(int errnum) {
    char buffer[AV_ERROR_MAX_STRING_SIZE] = {0};
    av_strerror(errnum, buffer, sizeof(buffer));
    return buffer;
}

std::string local_timestamp_for_filename() {
    const std::tm tm = to_local(std::time(nullptr));
    char buffer[64];
    std::snprintf(buffer, sizeof(buffer), "%04d-%02d-%02d_%02d-%02d-%02d",
                  tm.tm_year + 1900, tm.tm_mon + 1, tm.tm_mday, tm.tm_hour, tm.tm_min, tm.tm_sec);
    return buffer;
}

std::string utc_iso8601_now() {
    const std::tm tm = to_utc(std::time(nullptr));
    char buffer[64];
    std::snprintf(buffer, sizeof(buffer), "%04d-%02d-%02dT%02d:%02d:%02d.000000Z",
                  tm.tm_year + 1900, tm.tm_mon + 1, tm.tm_mday, tm.tm_hour, tm.tm_min, tm.tm_sec);
    return buffer;
}

}  // namespace kc
