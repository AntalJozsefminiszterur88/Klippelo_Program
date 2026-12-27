// Windows-only helpers shared by the win/ sources.
#pragma once

#include <string>

#include <nlohmann/json.hpp>

namespace kc::win {

std::string to_utf8(const std::wstring& text);
std::wstring to_wide(const std::string& text);

// [{id, name, width, height, refresh, primary}]
nlohmann::json list_monitors();

// Fills two arrays of {id, name, isDefault}.
void list_audio_endpoints(nlohmann::json& outputs, nlohmann::json& inputs);

}  // namespace kc::win
