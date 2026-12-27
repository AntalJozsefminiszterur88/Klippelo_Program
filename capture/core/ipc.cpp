#include "core/ipc.h"

#include <cstdio>
#include <mutex>

namespace kc::ipc {

namespace {
std::mutex g_out_mutex;
}

void emit(const nlohmann::json& message) {
    // error_handler_t::replace: a stray non-UTF-8 byte (device names, paths) must never
    // throw and take the channel down.
    const std::string line =
        message.dump(-1, ' ', false, nlohmann::json::error_handler_t::replace);
    std::lock_guard<std::mutex> lock(g_out_mutex);
    std::fwrite(line.data(), 1, line.size(), stdout);
    std::fputc('\n', stdout);
    std::fflush(stdout);
}

void emit_error(const std::string& message, const std::string& code, const nlohmann::json& id) {
    nlohmann::json j = {{"event", "error"}, {"message", message}};
    if (!code.empty()) {
        j["code"] = code;
    }
    if (!id.is_null()) {
        j["id"] = id;
    }
    emit(j);
}

}  // namespace kc::ipc
