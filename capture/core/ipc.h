// Line-delimited JSON over stdout. One JSON object per line, UTF-8.
// See capture/README.md for the protocol.
#pragma once

#include <nlohmann/json.hpp>

namespace kc::ipc {

constexpr int kProtocolVersion = 1;

// Thread-safe. Writes one line and flushes.
void emit(const nlohmann::json& message);

// Convenience for {"event":"error","message":...,"code":...,"id":...}.
void emit_error(const std::string& message, const std::string& code = "", const nlohmann::json& id = nullptr);

}  // namespace kc::ipc
